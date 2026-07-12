# SQLite Knowledge Base — Concurrent Rebuild Fix

**Date:** 2026-05-13  
**Issue:** `UNIQUE constraint failed: kb_documents.source_path` when `index_fastreport_docs` (forceRebuild=true) was called in parallel with `search_fastreport_docs` / `list_fastreport_docs`.

## Root Cause

`SqliteKnowledgeBaseService.IndexCoreAsync` originally handled rebuilds by **deleting the SQLite database file** (`File.Delete`) and recreating it from scratch. Because `InitializeSchemaAsync` enables WAL mode (`PRAGMA journal_mode = WAL`), every indexing run creates companion files:

- `fastreport-docs.db-wal` (Write-Ahead Log)
- `fastreport-docs.db-shm` (Shared Memory)

When `File.Delete` only removed the `.db` file, stale WAL/SHM files persisted. When a new database was created at the same path, SQLite would discover the old WAL file and attempt to checkpoint it into the fresh database. The old WAL contained `INSERT` records from the previous indexing run, which conflicted with the new inserts — producing the `UNIQUE` constraint violation.

Even after adding companion-file cleanup (`TryDeleteCompanionFile`), the error persisted under parallel load because:

1. Concurrent readers (search/list) hold open connections to the database.
2. On macOS Docker Desktop's file sharing (virtiofs / gRPC FUSE), deleting files that are still open by another process can behave unpredictably.
3. The fundamental design of *delete-and-recreate* is inherently racy when readers coexist with writers.

## Fix

Replaced the **file-level delete-and-recreate** approach with **transactional table clearing** inside the same writer transaction:

### Before (broken)
```csharp
if (File.Exists(databasePath))
{
    File.Delete(databasePath);           // ❌ File-level race
    TryDeleteCompanionFile(databasePath + "-wal");   // ❌ May fail silently
    TryDeleteCompanionFile(databasePath + "-shm");
}
// ... create new DB, insert everything
```

### After (fixed)
```csharp
var isRebuild = File.Exists(databasePath);

await using var connection = CreateConnection(databasePath);
await connection.OpenAsync(cancellationToken);
await InitializeSchemaAsync(connection, cancellationToken);  // ✅ IF NOT EXISTS

await using var transaction = await connection.BeginTransactionAsync(cancellationToken);

if (isRebuild)
{
    await ClearAllTablesAsync(connection, transaction, cancellationToken);
    // ✅ DELETE FROM kb_chunks_fts / kb_chunks / kb_documents / kb_metadata
    // ✅ All inside the same transaction — atomic from the reader's perspective
}

// ... insert documents, chunks, FTS entries
await transaction.CommitAsync(cancellationToken);
```

### Supporting changes

| Change | Reason |
|--------|--------|
| `InitializeSchemaAsync` uses `IF NOT EXISTS` | Safe to call on an existing database (first run or rebuild) |
| Added `ClearAllTablesAsync` | Deletes all rows from all four tables within the transaction boundary |
| Removed `TryDeleteCompanionFile` | No longer needed — we never delete the database file |

### Why this works

SQLite WAL mode allows **one writer and many concurrent readers**. Readers see a consistent snapshot of the database as of the last committed transaction. When the writer clears tables and re-inserts data inside a single transaction, readers continue to see the old data until the transaction commits. Once committed, new readers immediately see the fresh data. There is no window where the database file disappears or contains partial data.

## Verification

Tested with the exact parallel call pattern that triggered the original failure:

```
Call 1 — search_fastreport_docs  (export to Excel XLSX OoXML Excel2007Export)
Call 2 — search_fastreport_docs  (Excel export FastReport.Core.Skia supported formats)
Call 3 — list_fastreport_docs
Call 4 — index_fastreport_docs   (forceRebuild: true)
```

All four calls completed successfully. The force-rebuild indexed 5 documents with 1,597 chunks without errors.
