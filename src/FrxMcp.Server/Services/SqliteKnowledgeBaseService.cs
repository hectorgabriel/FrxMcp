using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using FrxMcp.Server.Contracts;
using FrxMcp.Server.Options;
using System.Data.Common;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using UglyToad.PdfPig;

namespace FrxMcp.Server.Services;

public sealed class SqliteKnowledgeBaseService : IKnowledgeBaseService
{
    private const string MarkdownSourceKind = "markdown";
    private const string PdfSourceKind = "pdf";
    private const string MarkdownContentType = "text/markdown";
    private const string PdfContentType = "application/pdf";

    private static readonly HashSet<string> SupportedExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".md",
        ".markdown",
        ".pdf"
    };

    private static readonly Regex MarkdownHeadingRegex = new(@"^(#{1,6})\s+(?<heading>.+?)\s*$", RegexOptions.Compiled);
    private static readonly Regex QueryTokenRegex = new(@"[\p{L}\p{N}_]+", RegexOptions.Compiled);
    private readonly SemaphoreSlim _indexLock = new(1, 1);

    /// <summary>
    /// Result of the last corpus scan. Written under <see cref="_indexLock"/> and read without it:
    /// the reference swap is atomic, and the worst outcome of a stale read is one redundant scan.
    /// </summary>
    private volatile IndexSnapshot? _snapshot;

    private readonly IWorkspacePathResolver _workspacePathResolver;
    private readonly KnowledgeBaseOptions _options;
    private readonly ILogger<SqliteKnowledgeBaseService> _logger;

    public SqliteKnowledgeBaseService(
        IWorkspacePathResolver workspacePathResolver,
        IOptions<KnowledgeBaseOptions> options,
        ILogger<SqliteKnowledgeBaseService> logger)
    {
        _workspacePathResolver = workspacePathResolver;
        _options = options.Value;
        _logger = logger;

        if (_options.ChunkSize < 200)
        {
            throw new InvalidOperationException("KnowledgeBase:ChunkSize must be at least 200 characters.");
        }

        if (_options.ChunkOverlap < 0 || _options.ChunkOverlap >= _options.ChunkSize)
        {
            throw new InvalidOperationException("KnowledgeBase:ChunkOverlap must be zero or greater and smaller than ChunkSize.");
        }

        if (_options.DefaultSearchResults <= 0)
        {
            throw new InvalidOperationException("KnowledgeBase:DefaultSearchResults must be greater than zero.");
        }
    }

    public async Task<IndexKnowledgeBaseResult> IndexAsync(bool forceRebuild = false, CancellationToken cancellationToken = default)
    {
        await _indexLock.WaitAsync(cancellationToken);

        try
        {
            var result = await IndexCoreAsync(forceRebuild, cancellationToken);

            if (result.Success)
            {
                _snapshot = new IndexSnapshot(DateTimeOffset.UtcNow, result);
            }

            return result;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or SqliteException)
        {
            _logger.LogError(ex, "Failed to index the FastReport documentation knowledge base.");
            return new IndexKnowledgeBaseResult(
                false,
                false,
                _options.DatabasePath,
                0,
                0,
                new[] { ex.Message },
                Array.Empty<string>());
        }
        finally
        {
            _indexLock.Release();
        }
    }

    /// <summary>
    /// Freshness check for read operations. A full scan enumerates the docs tree and stats every
    /// file, so within <c>AutoIndexIntervalSeconds</c> the previous result is reused instead.
    /// </summary>
    private Task<IndexKnowledgeBaseResult> EnsureIndexedAsync(CancellationToken cancellationToken)
    {
        var interval = _options.AutoIndexIntervalSeconds;

        if (interval > 0 &&
            _snapshot is { } snapshot &&
            DateTimeOffset.UtcNow - snapshot.ScannedAtUtc < TimeSpan.FromSeconds(interval))
        {
            return Task.FromResult(snapshot.Result);
        }

        return IndexAsync(false, cancellationToken);
    }

    public async Task<KnowledgeBaseStatus> GetStatusAsync(CancellationToken cancellationToken = default)
    {
        // Deliberately does not index: a health probe must not walk the corpus or trigger a rebuild.
        try
        {
            var databasePath = ResolveDatabasePath();

            if (!File.Exists(databasePath))
            {
                return new KnowledgeBaseStatus(false, 0, 0, $"No index has been built at '{ToWorkspaceRelativePath(databasePath)}' yet.");
            }

            await using var connection = CreateConnection(databasePath);
            await connection.OpenAsync(cancellationToken);

            var command = connection.CreateCommand();
            command.CommandText = "SELECT (SELECT COUNT(*) FROM kb_documents), (SELECT COUNT(*) FROM kb_chunks);";

            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            if (!await reader.ReadAsync(cancellationToken))
            {
                return new KnowledgeBaseStatus(false, 0, 0, "The knowledge base index could not be queried.");
            }

            return new KnowledgeBaseStatus(true, reader.GetInt32(0), reader.GetInt32(1), null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or SqliteException)
        {
            return new KnowledgeBaseStatus(false, 0, 0, ex.Message);
        }
    }

    public async Task<ListKnowledgeDocumentsResult> ListDocumentsAsync(CancellationToken cancellationToken = default)
    {
        var indexResult = await EnsureIndexedAsync(cancellationToken);
        if (!indexResult.Success)
        {
            return new ListKnowledgeDocumentsResult(false, indexResult.DatabasePath, Array.Empty<KnowledgeDocumentInfo>(), indexResult.Errors, indexResult.Warnings);
        }

        var databasePath = ResolveDatabasePath();

        try
        {
            await using var connection = CreateConnection(databasePath);
            await connection.OpenAsync(cancellationToken);

            var command = connection.CreateCommand();
            command.CommandText = """
SELECT source_path, title, source_kind, chunk_count
FROM kb_documents
ORDER BY source_path;
""";

            var documents = new List<KnowledgeDocumentInfo>();
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                documents.Add(new KnowledgeDocumentInfo(
                    reader.GetString(0),
                    reader.GetString(1),
                    reader.GetString(2),
                    reader.GetInt32(3)));
            }

            return new ListKnowledgeDocumentsResult(true, indexResult.DatabasePath, documents, Array.Empty<string>(), indexResult.Warnings);
        }
        catch (Exception ex) when (ex is IOException or SqliteException)
        {
            _logger.LogError(ex, "Failed to list FastReport knowledge base documents.");
            return new ListKnowledgeDocumentsResult(false, indexResult.DatabasePath, Array.Empty<KnowledgeDocumentInfo>(), new[] { ex.Message }, indexResult.Warnings);
        }
    }

    public async Task<SearchKnowledgeBaseResult> SearchAsync(string query, int? maxResults = null, string? sourceKind = null, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(query))
        {
            return new SearchKnowledgeBaseResult(false, query ?? string.Empty, Array.Empty<KnowledgeSearchHit>(), new[] { "A search query is required." }, Array.Empty<string>());
        }

        string? normalizedSourceKind;

        try
        {
            normalizedSourceKind = NormalizeSourceKind(sourceKind);
        }
        catch (InvalidOperationException ex)
        {
            return new SearchKnowledgeBaseResult(false, query, Array.Empty<KnowledgeSearchHit>(), new[] { ex.Message }, Array.Empty<string>());
        }

        var indexResult = await EnsureIndexedAsync(cancellationToken);
        if (!indexResult.Success)
        {
            return new SearchKnowledgeBaseResult(false, query, Array.Empty<KnowledgeSearchHit>(), indexResult.Errors, indexResult.Warnings);
        }

        var databasePath = ResolveDatabasePath();
        var limitWarnings = new List<string>();
        var limit = maxResults.GetValueOrDefault(_options.DefaultSearchResults);
        if (limit <= 0)
        {
            limit = _options.DefaultSearchResults;
        }

        if (_options.MaxSearchResults > 0 && limit > _options.MaxSearchResults)
        {
            limitWarnings.Add($"'maxResults' was reduced from {limit} to the configured maximum of {_options.MaxSearchResults}.");
            limit = _options.MaxSearchResults;
        }

        try
        {
            await using var connection = CreateConnection(databasePath);
            await connection.OpenAsync(cancellationToken);

            var warnings = indexResult.Warnings.Concat(limitWarnings).ToList();
            var searchPlans = BuildFtsQueries(query);
            List<KnowledgeSearchHit> hits = new();

            for (var planIndex = 0; planIndex < searchPlans.Count; planIndex++)
            {
                hits = await ExecuteSearchAsync(connection, searchPlans[planIndex], normalizedSourceKind, limit, cancellationToken);
                if (hits.Count == 0)
                {
                    continue;
                }

                if (planIndex > 0)
                {
                    warnings.Add("No chunk matched all search terms, so partial matches were returned instead.");
                }

                break;
            }

            return new SearchKnowledgeBaseResult(true, query, hits, Array.Empty<string>(), warnings);
        }
        catch (Exception ex) when (ex is IOException or SqliteException)
        {
            _logger.LogError(ex, "Failed to search the FastReport knowledge base.");
            return new SearchKnowledgeBaseResult(false, query, Array.Empty<KnowledgeSearchHit>(), new[] { ex.Message }, indexResult.Warnings);
        }
    }

    public async Task<ReadKnowledgeChunkResult> ReadChunkAsync(long chunkId, CancellationToken cancellationToken = default)
    {
        if (chunkId <= 0)
        {
            return new ReadKnowledgeChunkResult(false, chunkId, string.Empty, string.Empty, string.Empty, null, null, 0, string.Empty, new[] { "ChunkId must be greater than zero." }, Array.Empty<string>());
        }

        var indexResult = await EnsureIndexedAsync(cancellationToken);
        if (!indexResult.Success)
        {
            return new ReadKnowledgeChunkResult(false, chunkId, string.Empty, string.Empty, string.Empty, null, null, 0, string.Empty, indexResult.Errors, indexResult.Warnings);
        }

        var databasePath = ResolveDatabasePath();

        try
        {
            await using var connection = CreateConnection(databasePath);
            await connection.OpenAsync(cancellationToken);

            var command = connection.CreateCommand();
            command.CommandText = """
SELECT
    c.id,
    d.source_path,
    d.title,
    d.source_kind,
    c.section_title,
    c.heading_path,
    c.chunk_index,
    c.content
FROM kb_chunks c
JOIN kb_documents d ON d.id = c.document_id
WHERE c.id = $chunkId;
""";
            command.Parameters.AddWithValue("$chunkId", chunkId);

            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            if (!await reader.ReadAsync(cancellationToken))
            {
                return new ReadKnowledgeChunkResult(false, chunkId, string.Empty, string.Empty, string.Empty, null, null, 0, string.Empty, new[] { $"Chunk '{chunkId}' was not found in the FastReport knowledge base." }, indexResult.Warnings);
            }

            return new ReadKnowledgeChunkResult(
                true,
                reader.GetInt64(0),
                reader.GetString(1),
                reader.GetString(2),
                reader.GetString(3),
                reader.IsDBNull(4) ? null : reader.GetString(4),
                reader.IsDBNull(5) ? null : reader.GetString(5),
                reader.GetInt32(6),
                reader.GetString(7),
                Array.Empty<string>(),
                indexResult.Warnings);
        }
        catch (Exception ex) when (ex is IOException or SqliteException)
        {
            _logger.LogError(ex, "Failed to read knowledge base chunk {ChunkId}.", chunkId);
            return new ReadKnowledgeChunkResult(false, chunkId, string.Empty, string.Empty, string.Empty, null, null, 0, string.Empty, new[] { ex.Message }, indexResult.Warnings);
        }
    }

    private async Task<IndexKnowledgeBaseResult> IndexCoreAsync(bool forceRebuild, CancellationToken cancellationToken)
    {
        var docsRoot = ResolveDocsRoot();
        var databasePath = ResolveDatabasePath();
        var relativeDatabasePath = ToWorkspaceRelativePath(databasePath);
        var sourceDocuments = GetSourceDocuments(docsRoot);

        if (sourceDocuments.Count == 0)
        {
            return new IndexKnowledgeBaseResult(true, forceRebuild, relativeDatabasePath, 0, 0, Array.Empty<string>(), new[] { $"No supported documentation files were found under '{ToWorkspaceRelativePath(docsRoot)}'." });
        }

        var corpusSignature = ComputeCorpusSignature(sourceDocuments);

        if (!forceRebuild && await IsIndexCurrentAsync(databasePath, corpusSignature, cancellationToken))
        {
            return await SummarizeIndexAsync(databasePath, rebuilt: false, Array.Empty<string>(), cancellationToken);
        }

        var isRebuild = File.Exists(databasePath);

        await using var connection = CreateConnection(databasePath);
        await connection.OpenAsync(cancellationToken);
        await InitializeSchemaAsync(connection, cancellationToken);

        var indexedAtUtc = DateTimeOffset.UtcNow.ToString("O");
        var warnings = new List<string>();
        var documentCount = 0;
        var chunkCount = 0;

        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);

        try
        {
            if (isRebuild)
            {
                // Clear existing data inside the transaction rather than
                // deleting the database file.  This avoids file-level races
                // with concurrent readers (search / list) that hold open
                // connections to the same database.
                await ClearAllTablesAsync(connection, transaction, cancellationToken);
            }
            foreach (var sourceDocument in sourceDocuments)
            {
                ExtractedDocument extractedDocument;

                try
                {
                    extractedDocument = ExtractDocument(sourceDocument, warnings);
                }
                catch (Exception ex) when (ex is IOException or InvalidOperationException)
                {
                    _logger.LogWarning(ex, "Skipping knowledge document {SourcePath} because it could not be indexed.", sourceDocument.RelativePath);
                    warnings.Add($"Skipped '{sourceDocument.RelativePath}': {ex.Message}");
                    continue;
                }

                var documentId = await InsertDocumentAsync(
                    connection,
                    transaction,
                    new DocumentRow(
                        sourceDocument.RelativePath,
                        extractedDocument.Title,
                        sourceDocument.SourceKind,
                        sourceDocument.ContentType,
                        extractedDocument.Chunks.Count,
                        indexedAtUtc),
                    cancellationToken);

                documentCount++;

                for (var chunkIndex = 0; chunkIndex < extractedDocument.Chunks.Count; chunkIndex++)
                {
                    var chunk = extractedDocument.Chunks[chunkIndex];
                    var chunkId = await InsertChunkAsync(
                        connection,
                        transaction,
                        new ChunkRow(
                            documentId,
                            chunkIndex,
                            chunk.SectionTitle,
                            chunk.HeadingPath,
                            chunk.PageNumber,
                            chunk.Content),
                        cancellationToken);

                    await InsertChunkFtsAsync(
                        connection,
                        transaction,
                        new ChunkSearchRow(
                            chunkId,
                            extractedDocument.Title,
                            sourceDocument.RelativePath,
                            sourceDocument.SourceKind,
                            chunk.SectionTitle,
                            chunk.HeadingPath,
                            chunk.Content),
                        cancellationToken);

                    chunkCount++;
                }
            }

            await UpsertMetadataAsync(connection, transaction, "corpus_signature", corpusSignature, cancellationToken);
            await UpsertMetadataAsync(connection, transaction, "indexed_at_utc", indexedAtUtc, cancellationToken);

            await transaction.CommitAsync(cancellationToken);
        }
        catch
        {
            await transaction.RollbackAsync(cancellationToken);
            throw;
        }

        await CheckpointWriteAheadLogAsync(connection, cancellationToken);

        _logger.LogInformation("Indexed {DocumentCount} documentation files into {DatabasePath} with {ChunkCount} chunks.", documentCount, relativeDatabasePath, chunkCount);

        return new IndexKnowledgeBaseResult(true, true, relativeDatabasePath, documentCount, chunkCount, Array.Empty<string>(), warnings);
    }

    private string ResolveDocsRoot()
    {
        var docsRoot = _workspacePathResolver.ResolveWorkspacePath(_options.DocsPath);
        if (!Directory.Exists(docsRoot))
        {
            throw new InvalidOperationException($"The documentation directory '{docsRoot}' does not exist.");
        }

        return docsRoot;
    }

    private string ResolveDatabasePath()
    {
        var databasePath = _workspacePathResolver.ResolveWorkspacePath(_options.DatabasePath);
        var databaseDirectory = Path.GetDirectoryName(databasePath);
        if (string.IsNullOrWhiteSpace(databaseDirectory))
        {
            throw new InvalidOperationException($"The knowledge base database path '{databasePath}' must include a directory.");
        }

        Directory.CreateDirectory(databaseDirectory);
        return databasePath;
    }

    private IReadOnlyList<SourceDocument> GetSourceDocuments(string docsRoot)
    {
        return Directory
            .EnumerateFiles(docsRoot, "*", SearchOption.AllDirectories)
            .Where(path => SupportedExtensions.Contains(Path.GetExtension(path)))
            .Select(path => new SourceDocument(
                path,
                ToWorkspaceRelativePath(path),
                GetSourceKind(path),
                GetContentType(path)))
            .OrderBy(document => document.RelativePath, StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    private static string GetSourceKind(string path)
    {
        return string.Equals(Path.GetExtension(path), ".pdf", StringComparison.OrdinalIgnoreCase)
            ? PdfSourceKind
            : MarkdownSourceKind;
    }

    private static string GetContentType(string path)
    {
        return string.Equals(Path.GetExtension(path), ".pdf", StringComparison.OrdinalIgnoreCase)
            ? PdfContentType
            : MarkdownContentType;
    }

    private string ToWorkspaceRelativePath(string absolutePath)
    {
        return Path.GetRelativePath(_workspacePathResolver.WorkspaceRoot, absolutePath)
            .Replace(Path.DirectorySeparatorChar, '/');
    }

    private static SqliteConnection CreateConnection(string databasePath)
    {
        return new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = databasePath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Cache = SqliteCacheMode.Default
        }.ToString());
    }

    private static async Task InitializeSchemaAsync(SqliteConnection connection, CancellationToken cancellationToken)
    {
        var command = connection.CreateCommand();
        command.CommandText = """
PRAGMA foreign_keys = ON;
PRAGMA journal_mode = WAL;

CREATE TABLE IF NOT EXISTS kb_metadata (
    key TEXT PRIMARY KEY,
    value TEXT NOT NULL
);

CREATE TABLE IF NOT EXISTS kb_documents (
    id INTEGER PRIMARY KEY AUTOINCREMENT,
    source_path TEXT NOT NULL UNIQUE,
    title TEXT NOT NULL,
    source_kind TEXT NOT NULL,
    content_type TEXT NOT NULL,
    chunk_count INTEGER NOT NULL,
    indexed_at_utc TEXT NOT NULL
);

CREATE TABLE IF NOT EXISTS kb_chunks (
    id INTEGER PRIMARY KEY AUTOINCREMENT,
    document_id INTEGER NOT NULL,
    chunk_index INTEGER NOT NULL,
    section_title TEXT NULL,
    heading_path TEXT NULL,
    page_number INTEGER NULL,
    content TEXT NOT NULL,
    FOREIGN KEY (document_id) REFERENCES kb_documents(id) ON DELETE CASCADE,
    UNIQUE(document_id, chunk_index)
);

CREATE VIRTUAL TABLE IF NOT EXISTS kb_chunks_fts USING fts5(
    title,
    source_path,
    source_kind,
    section_title,
    heading_path,
    content,
    tokenize = 'unicode61'
);
""";

        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    /// <summary>
    /// Folds the write-ahead log back into the database file and truncates it.
    /// </summary>
    /// <remarks>
    /// SQLite checkpoints automatically when the last connection to a database closes, but
    /// Microsoft.Data.Sqlite pools connections, so that rarely happens in a long-running server.
    /// Left alone the <c>-wal</c> companion grows without bound — after a few reindexes it was
    /// several hundred times the size of the <c>.db</c> itself, and a copy of the database file
    /// alone would have contained no data.
    /// </remarks>
    private static async Task CheckpointWriteAheadLogAsync(SqliteConnection connection, CancellationToken cancellationToken)
    {
        var command = connection.CreateCommand();
        command.CommandText = "PRAGMA wal_checkpoint(TRUNCATE);";

        // Returns a busy indicator rather than throwing if a reader still holds the log open;
        // the next index run will checkpoint instead.
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private static async Task ClearAllTablesAsync(
        SqliteConnection connection,
        DbTransaction transaction,
        CancellationToken cancellationToken)
    {
        var sqliteTransaction = (SqliteTransaction)transaction;
        var command = connection.CreateCommand();
        command.Transaction = sqliteTransaction;
        command.CommandText = """
DELETE FROM kb_chunks_fts;
DELETE FROM kb_chunks;
DELETE FROM kb_documents;
DELETE FROM kb_metadata;
""";

        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private static async Task<List<KnowledgeSearchHit>> ExecuteSearchAsync(
        SqliteConnection connection,
        string searchQuery,
        string? normalizedSourceKind,
        int limit,
        CancellationToken cancellationToken)
    {
        var command = connection.CreateCommand();
        command.CommandText = """
SELECT
    c.id,
    d.source_path,
    d.title,
    d.source_kind,
    c.section_title,
    COALESCE(NULLIF(snippet(kb_chunks_fts, 5, '[', ']', '...', 20), ''), substr(c.content, 1, 280)) AS excerpt,
    bm25(kb_chunks_fts) AS rank
FROM kb_chunks_fts
JOIN kb_chunks c ON c.id = kb_chunks_fts.rowid
JOIN kb_documents d ON d.id = c.document_id
WHERE kb_chunks_fts MATCH $query
  AND ($sourceKind IS NULL OR d.source_kind = $sourceKind)
ORDER BY rank
LIMIT $limit;
""";
        command.Parameters.AddWithValue("$query", searchQuery);
        command.Parameters.AddWithValue("$limit", limit);
        command.Parameters.AddWithValue("$sourceKind", normalizedSourceKind is null ? DBNull.Value : normalizedSourceKind);

        var hits = new List<KnowledgeSearchHit>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            hits.Add(new KnowledgeSearchHit(
                reader.GetInt64(0),
                reader.GetString(1),
                reader.GetString(2),
                reader.GetString(3),
                reader.IsDBNull(4) ? null : reader.GetString(4),
                reader.GetString(5),
                reader.GetDouble(6)));
        }

        return hits;
    }

    private static string ComputeCorpusSignature(IReadOnlyList<SourceDocument> sourceDocuments)
    {
        var builder = new StringBuilder();

        foreach (var document in sourceDocuments)
        {
            var fileInfo = new FileInfo(document.AbsolutePath);
            builder
                .Append(document.RelativePath)
                .Append('|')
                .Append(fileInfo.Length)
                .Append('|')
                .Append(fileInfo.LastWriteTimeUtc.Ticks)
                .Append('\n');
        }

        var signatureBytes = SHA256.HashData(Encoding.UTF8.GetBytes(builder.ToString()));
        return Convert.ToHexString(signatureBytes);
    }

    private static async Task<bool> IsIndexCurrentAsync(string databasePath, string expectedSignature, CancellationToken cancellationToken)
    {
        if (!File.Exists(databasePath))
        {
            return false;
        }

        try
        {
            await using var connection = CreateConnection(databasePath);
            await connection.OpenAsync(cancellationToken);

            var command = connection.CreateCommand();
            command.CommandText = "SELECT value FROM kb_metadata WHERE key = $key LIMIT 1;";
            command.Parameters.AddWithValue("$key", "corpus_signature");

            var currentSignature = await command.ExecuteScalarAsync(cancellationToken) as string;
            return string.Equals(currentSignature, expectedSignature, StringComparison.Ordinal);
        }
        catch (SqliteException)
        {
            return false;
        }
    }

    private async Task<IndexKnowledgeBaseResult> SummarizeIndexAsync(string databasePath, bool rebuilt, IReadOnlyList<string> warnings, CancellationToken cancellationToken)
    {
        await using var connection = CreateConnection(databasePath);
        await connection.OpenAsync(cancellationToken);

        var command = connection.CreateCommand();
        command.CommandText = """
SELECT
    (SELECT COUNT(*) FROM kb_documents),
    (SELECT COUNT(*) FROM kb_chunks);
""";

        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        await reader.ReadAsync(cancellationToken);

        return new IndexKnowledgeBaseResult(
            true,
            rebuilt,
            ToWorkspaceRelativePath(databasePath),
            reader.GetInt32(0),
            reader.GetInt32(1),
            Array.Empty<string>(),
            warnings);
    }

    private ExtractedDocument ExtractDocument(SourceDocument sourceDocument, List<string> warnings)
    {
        return sourceDocument.SourceKind == PdfSourceKind
            ? ExtractPdfDocument(sourceDocument, warnings)
            : ExtractMarkdownDocument(sourceDocument);
    }

    private ExtractedDocument ExtractMarkdownDocument(SourceDocument sourceDocument)
    {
        var rawContent = File.ReadAllText(sourceDocument.AbsolutePath);
        var lines = NormalizeLineEndings(rawContent).Split('\n');
        var sections = new List<ExtractedChunk>();
        var headingStack = new List<(int Level, string Text)>();
        var currentContent = new StringBuilder();
        var title = Path.GetFileNameWithoutExtension(sourceDocument.AbsolutePath);
        string? sectionTitle = null;
        string? headingPath = null;

        void FlushSection()
        {
            var normalizedContent = NormalizeContent(currentContent.ToString());
            currentContent.Clear();

            if (string.IsNullOrWhiteSpace(normalizedContent))
            {
                return;
            }

            foreach (var chunk in SplitIntoChunks(normalizedContent))
            {
                sections.Add(new ExtractedChunk(sectionTitle, headingPath, null, chunk));
            }
        }

        foreach (var line in lines)
        {
            if (TryParseMarkdownHeading(line, out var level, out var headingText))
            {
                FlushSection();

                StartMarkdownSection(sourceDocument, headingStack, level, headingText, ref title, out sectionTitle, out headingPath);

                continue;
            }

            currentContent.AppendLine(line);
        }

        FlushSection();

        if (sections.Count == 0)
        {
            var normalizedContent = NormalizeContent(rawContent);
            foreach (var chunk in SplitIntoChunks(normalizedContent))
            {
                sections.Add(new ExtractedChunk(title, title, null, chunk));
            }
        }

        return new ExtractedDocument(title, sections);
    }

    private ExtractedDocument ExtractPdfDocument(SourceDocument sourceDocument, List<string> warnings)
    {
        using var document = PdfDocument.Open(sourceDocument.AbsolutePath);

        var title = Path.GetFileNameWithoutExtension(sourceDocument.AbsolutePath);
        var chunks = new List<ExtractedChunk>();

        foreach (var page in document.GetPages())
        {
            var pageText = NormalizeContent(page.Text);
            if (string.IsNullOrWhiteSpace(pageText))
            {
                continue;
            }

            if (string.Equals(title, Path.GetFileNameWithoutExtension(sourceDocument.AbsolutePath), StringComparison.Ordinal))
            {
                var firstLine = pageText.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault();
                if (!string.IsNullOrWhiteSpace(firstLine))
                {
                    title = firstLine;
                }
            }

            var pageTitle = $"Page {page.Number}";
            foreach (var chunk in SplitIntoChunks(pageText))
            {
                chunks.Add(new ExtractedChunk(pageTitle, pageTitle, page.Number, chunk));
            }
        }

        if (chunks.Count == 0)
        {
            warnings.Add($"No searchable text was extracted from '{sourceDocument.RelativePath}'.");
        }

        return new ExtractedDocument(title, chunks);
    }

    private static bool TryParseMarkdownHeading(string line, out int level, out string headingText)
    {
        var match = MarkdownHeadingRegex.Match(line);
        if (!match.Success)
        {
            level = 0;
            headingText = string.Empty;
            return false;
        }

        level = match.Groups[1].Value.Length;
        headingText = match.Groups["heading"].Value.Trim();
        return !string.IsNullOrWhiteSpace(headingText);
    }

    private static void StartMarkdownSection(
        SourceDocument sourceDocument,
        List<(int Level, string Text)> headingStack,
        int level,
        string headingText,
        ref string title,
        out string? sectionTitle,
        out string? headingPath)
    {
        while (headingStack.Count >= level)
        {
            headingStack.RemoveAt(headingStack.Count - 1);
        }

        headingStack.Add((level, headingText));
        sectionTitle = headingText;
        headingPath = string.Join(" > ", headingStack.Select(item => item.Text));

        if (string.Equals(title, Path.GetFileNameWithoutExtension(sourceDocument.AbsolutePath), StringComparison.Ordinal))
        {
            title = headingStack[0].Text;
        }
    }

    private static string NormalizeContent(string content)
    {
        var normalized = NormalizeLineEndings(content);
        normalized = Regex.Replace(normalized, @"[ \t]+\n", "\n");
        normalized = Regex.Replace(normalized, @"\n{3,}", "\n\n");
        return normalized.Trim();
    }

    private static string NormalizeLineEndings(string content)
    {
        return content.Replace("\r\n", "\n").Replace('\r', '\n');
    }

    private IReadOnlyList<string> SplitIntoChunks(string content)
    {
        if (string.IsNullOrWhiteSpace(content))
        {
            return Array.Empty<string>();
        }

        var chunks = new List<string>();
        var start = 0;

        while (start < content.Length)
        {
            var requestedEnd = Math.Min(start + _options.ChunkSize, content.Length);
            var end = requestedEnd;

            if (requestedEnd < content.Length)
            {
                var breakIndex = content.LastIndexOfAny(new[] { '\n', '.', '!', '?', ';' }, requestedEnd - 1, requestedEnd - start);
                if (breakIndex > start + (_options.ChunkSize / 3))
                {
                    end = breakIndex + 1;
                }
            }

            var chunk = content[start..end].Trim();
            if (!string.IsNullOrWhiteSpace(chunk))
            {
                chunks.Add(chunk);
            }

            if (end >= content.Length)
            {
                break;
            }

            var nextStart = Math.Max(end - _options.ChunkOverlap, start + 1);
            while (nextStart < content.Length && char.IsWhiteSpace(content[nextStart]))
            {
                nextStart++;
            }

            start = nextStart;
        }

        return chunks;
    }

    private static async Task<long> InsertDocumentAsync(
        SqliteConnection connection,
        DbTransaction transaction,
        DocumentRow document,
        CancellationToken cancellationToken)
    {
        var sqliteTransaction = (SqliteTransaction)transaction;
        var command = connection.CreateCommand();
        command.Transaction = sqliteTransaction;
        command.CommandText = """
INSERT INTO kb_documents (source_path, title, source_kind, content_type, chunk_count, indexed_at_utc)
VALUES ($sourcePath, $title, $sourceKind, $contentType, $chunkCount, $indexedAtUtc);
SELECT last_insert_rowid();
""";
    command.Parameters.AddWithValue("$sourcePath", document.SourcePath);
    command.Parameters.AddWithValue("$title", document.Title);
    command.Parameters.AddWithValue("$sourceKind", document.SourceKind);
    command.Parameters.AddWithValue("$contentType", document.ContentType);
    command.Parameters.AddWithValue("$chunkCount", document.ChunkCount);
    command.Parameters.AddWithValue("$indexedAtUtc", document.IndexedAtUtc);

        var result = await command.ExecuteScalarAsync(cancellationToken);
        return Convert.ToInt64(result, System.Globalization.CultureInfo.InvariantCulture);
    }

    private static async Task<long> InsertChunkAsync(
        SqliteConnection connection,
        DbTransaction transaction,
        ChunkRow chunk,
        CancellationToken cancellationToken)
    {
        var sqliteTransaction = (SqliteTransaction)transaction;
        var command = connection.CreateCommand();
        command.Transaction = sqliteTransaction;
        command.CommandText = """
INSERT INTO kb_chunks (document_id, chunk_index, section_title, heading_path, page_number, content)
VALUES ($documentId, $chunkIndex, $sectionTitle, $headingPath, $pageNumber, $content);
SELECT last_insert_rowid();
""";
    command.Parameters.AddWithValue("$documentId", chunk.DocumentId);
    command.Parameters.AddWithValue("$chunkIndex", chunk.ChunkIndex);
    command.Parameters.AddWithValue("$sectionTitle", chunk.SectionTitle is null ? DBNull.Value : chunk.SectionTitle);
    command.Parameters.AddWithValue("$headingPath", chunk.HeadingPath is null ? DBNull.Value : chunk.HeadingPath);
    command.Parameters.AddWithValue("$pageNumber", chunk.PageNumber.HasValue ? chunk.PageNumber.Value : DBNull.Value);
    command.Parameters.AddWithValue("$content", chunk.Content);

        var result = await command.ExecuteScalarAsync(cancellationToken);
        return Convert.ToInt64(result, System.Globalization.CultureInfo.InvariantCulture);
    }

    private static async Task InsertChunkFtsAsync(
        SqliteConnection connection,
        DbTransaction transaction,
        ChunkSearchRow searchRow,
        CancellationToken cancellationToken)
    {
        var sqliteTransaction = (SqliteTransaction)transaction;
        var command = connection.CreateCommand();
        command.Transaction = sqliteTransaction;
        command.CommandText = """
INSERT INTO kb_chunks_fts (rowid, title, source_path, source_kind, section_title, heading_path, content)
VALUES ($rowId, $title, $sourcePath, $sourceKind, $sectionTitle, $headingPath, $content);
""";
    command.Parameters.AddWithValue("$rowId", searchRow.ChunkId);
    command.Parameters.AddWithValue("$title", searchRow.Title);
    command.Parameters.AddWithValue("$sourcePath", searchRow.SourcePath);
    command.Parameters.AddWithValue("$sourceKind", searchRow.SourceKind);
    command.Parameters.AddWithValue("$sectionTitle", searchRow.SectionTitle is null ? DBNull.Value : searchRow.SectionTitle);
    command.Parameters.AddWithValue("$headingPath", searchRow.HeadingPath is null ? DBNull.Value : searchRow.HeadingPath);
    command.Parameters.AddWithValue("$content", searchRow.Content);

        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private static async Task UpsertMetadataAsync(SqliteConnection connection, DbTransaction transaction, string key, string value, CancellationToken cancellationToken)
    {
        var sqliteTransaction = (SqliteTransaction)transaction;
        var command = connection.CreateCommand();
        command.Transaction = sqliteTransaction;
        command.CommandText = """
INSERT INTO kb_metadata (key, value)
VALUES ($key, $value)
ON CONFLICT(key) DO UPDATE SET value = excluded.value;
""";
        command.Parameters.AddWithValue("$key", key);
        command.Parameters.AddWithValue("$value", value);

        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private static IReadOnlyList<string> BuildFtsQueries(string query)
    {
        var terms = QueryTokenRegex
            .Matches(query)
            .Select(match => match.Value)
            .Where(term => term.Length > 1)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

        if (terms.Length == 0)
        {
            // The query has no word/number tokens (only punctuation/symbols). Passing it
            // straight to FTS5 MATCH would raise a syntax error, so wrap it as an escaped
            // phrase string, which is always syntactically valid.
            var sanitized = query.Trim().Replace("\"", "\"\"");
            return new[] { $"\"{sanitized}\"" };
        }

        // Quote every term as a phrase. A bare term that happens to be an FTS5 operator — AND, OR,
        // NOT, NEAR — is parsed as syntax and raises "fts5: syntax error", so a query like
        // "fonts AND images" used to fail outright. "term"* is a valid prefix query on a phrase.
        var expandedTerms = terms.Select(term => $"\"{term.Replace("\"", "\"\"")}\"*").ToArray();
        if (expandedTerms.Length == 1)
        {
            return new[] { expandedTerms[0] };
        }

        return new[]
        {
            string.Join(" AND ", expandedTerms),
            string.Join(" OR ", expandedTerms)
        };
    }

    private static string? NormalizeSourceKind(string? sourceKind)
    {
        if (string.IsNullOrWhiteSpace(sourceKind))
        {
            return null;
        }

        return sourceKind.Trim().ToLowerInvariant() switch
        {
            "md" => MarkdownSourceKind,
            "markdown" => MarkdownSourceKind,
            "pdf" => PdfSourceKind,
            _ => throw new InvalidOperationException("sourceKind must be either 'markdown' or 'pdf'.")
        };
    }

    private sealed record IndexSnapshot(DateTimeOffset ScannedAtUtc, IndexKnowledgeBaseResult Result);

    private sealed record SourceDocument(string AbsolutePath, string RelativePath, string SourceKind, string ContentType);

    private sealed record DocumentRow(string SourcePath, string Title, string SourceKind, string ContentType, int ChunkCount, string IndexedAtUtc);

    private sealed record ChunkRow(long DocumentId, int ChunkIndex, string? SectionTitle, string? HeadingPath, int? PageNumber, string Content);

    private sealed record ChunkSearchRow(long ChunkId, string Title, string SourcePath, string SourceKind, string? SectionTitle, string? HeadingPath, string Content);

    private sealed record ExtractedDocument(string Title, IReadOnlyList<ExtractedChunk> Chunks);

    private sealed record ExtractedChunk(string? SectionTitle, string? HeadingPath, int? PageNumber, string Content);
}