# CLAUDE.md

This file provides guidance to Claude Code (claude.ai/code) when working with code in this repository.

## Project Overview

A .NET 10 MCP (Model Context Protocol) server that exposes FastReport OpenSource template operations (inspect, validate, render to PDF, export) and a SQLite-backed FastReport documentation knowledge base. The server runs as a persistent HTTP service, not stdio — clients connect to `http://127.0.0.1:3001/mcp`.

**This is the OpenSource fork** — it uses `FastReport.OpenSource` and `FastReport.OpenSource.Export.PdfSimple` from NuGet.org (public, no license required). The original commercial project at `../Acme.FastReport.McpServer` uses `FastReport.Core.Skia` from a private feed.

`global.json` pins SDK 10.0.100 (rollForward: latestFeature). Both projects target `net10.0`.

## Common Commands

Build / restore:
```bash
dotnet build FrxMcp.sln
```

Run the server locally (HTTP transport on port 3001):
```bash
dotnet run --project src/FrxMcp.Server
```

Run all tests:
```bash
dotnet test
```

Tests that construct a FastReport `Report` need the native System.Drawing backend (libgdiplus) and
**skip themselves** on hosts without it — that is every macOS and most Windows machines, so a local
`dotnet test` there reports passes plus skips, not failures. To actually exercise rendering, run the
suite in the Linux harness:
```bash
docker build -f Dockerfile.test -t frx-mcp-test:dev .
docker run --rm -v "$PWD":/src -w /src frx-mcp-test:dev dotnet test
```

Run a single test class / method:
```bash
dotnet test --filter "FullyQualifiedName~FastReportExecutionServiceTests"
dotnet test --filter "FullyQualifiedName~FastReportExecutionServiceTests.SomeMethod"
```

Docker build (no secrets needed — FastReport.OpenSource is on NuGet.org):
```bash
docker build -t frx-mcp:dev .
docker run -d --rm --name frx-mcp -p 127.0.0.1:3001:3001 -v "$PWD:/workspace" frx-mcp:dev
```

## Architecture

### Transport and hosting

`Program.cs` builds an ASP.NET Core `WebApplication` and registers the MCP server via `AddMcpServer().WithHttpTransport(Stateless = true).WithTools<ReportTools>().WithTools<KnowledgeBaseTools>()`, then maps the endpoint at `/mcp`. Logging is routed to stderr because stdio-style MCP clients historically required stdout to remain protocol-pure; the redirect is kept even though transport is HTTP.

### Workspace sandbox

`WorkspacePathResolver` is the security boundary. Every tool input path must pass through `IWorkspacePathResolver` so it's resolved against `IHostEnvironment.ContentRootPath` and rejected if it escapes the root. In Docker, `ContentRootPath` is `/workspace` (the mounted repo). Relative tool inputs like `artifacts/foo.frx` are intended; absolute paths only work if they stay inside the workspace.

### Tool surface

Two `[McpServerToolType]` classes:

- `ReportTools` — `inspect_template`, `validate_template`, `render_preview`, `export_report`. Delegates to `IFrxTemplateInspector` (XML metadata extraction from `.frx`) and `IReportExecutionService`. **PDF export uses `PDFSimpleExport`** from `FastReport.OpenSource.Export.PdfSimple` — this has a simpler API than the commercial `PDFExport` (only `JpegQuality` and `ImageDpi` options).
- `KnowledgeBaseTools` — `index_fastreport_docs`, `list_fastreport_docs`, `search_fastreport_docs`, `read_fastreport_doc_chunk`. Backed by `SqliteKnowledgeBaseService`.

### Knowledge base

`SqliteKnowledgeBaseService` ingests Markdown (split by headings) and PDFs (via `UglyToad.PdfPig`, page-by-page) from the configured `docs/` folder into `artifacts/knowledge/fastreport-docs.db`. `KnowledgeBaseWarmupHostedService` builds the index at startup when `KnowledgeBase:WarmupOnStartup` is true. Search does an AND match across significant terms first, then falls back to partial matches and returns a warning so the client can refine. Settings live in `appsettings.json` under `KnowledgeBase` and bind to `KnowledgeBaseOptions`. The index rebuilds automatically when the corpus changes; clients can also force it via `index_fastreport_docs`.

### FastReport OpenSource runtime notes

- Uses `FastReport.OpenSource` (2026.2.3) + `FastReport.OpenSource.Export.PdfSimple` (2026.2.3) — both public on NuGet.org.
- Rendering uses System.Drawing (libgdiplus on Linux), not SkiaSharp.
- `PDFSimpleExport` only supports `JpegQuality` (10-100) and `ImageDpi` (96-1200). Commercial options like `EmbeddingFonts`, `Background`, `ImagesOriginalResolution`, and `JpegCompression` are not available. The server warns when unsupported options are requested.
- The Dockerfile uses **Ubuntu Noble (24.04)**-based `aspnet:10.0`. `libgdiplus` is installed for System.Drawing support.
- **Fonts installed**: `fonts-dejavu-core`, `fonts-liberation2`, `fonts-crosextra-caladea` (Cambria-compatible), `fonts-crosextra-carlito` (Calibri-compatible), `ttf-mscorefonts-installer` (Arial, Times New Roman, Courier New, Verdana, Georgia, Trebuchet MS, Comic Sans MS — from multiverse, requires EULA pre-acceptance via `debconf-set-selections`). Also `libgdiplus`, `libicu74`, `libharfbuzz0b`.
- **BusinessObjectDataSource gap**: `report.RegisterData(DataTable, name)` creates a separate system data source; DataBands and C# expressions bound to `BusinessObjectDataSource` definitions never resolve it. `bo.LoadData(ArrayList)` silently rejects dynamic types.
- **Zero-byte PDF diagnostic**: When `report.Prepare()` returns true but output is empty, check `report.PreparedPages.Count`. If 0 while `report.Pages.Count > 0`, all page `VisibleExpression` conditions evaluate to false. **Workaround**: strip `VisibleExpression="..."` from `.frx` page elements.
- **`DatosGeneralesConceptos.ServicioAutorizado`** and similar fields may be `Int32` in the template dictionary; string values cause a `FormatException` at bind time.

## Key differences from the commercial fork

| Aspect | Commercial (`Acme.FastReport.McpServer`) | OpenSource (this repo) |
|---|---|---|
| Package | `FastReport.Core.Skia` | `FastReport.OpenSource` |
| NuGet feed | Private | Public (NuGet.org) |
| PDF export class | `FastReport.Export.Pdf.PDFExport` | `FastReport.Export.PdfSimple.PDFSimpleExport` |
| Docker build | Requires `--secret` for NuGet config | No secrets needed |
| SkiaSharp deps | `SkiaSharp.NativeAssets.Linux`, `HarfBuzzSharp.NativeAssets.Linux` | Not needed (uses System.Drawing) |
| PDF options | Full (EmbeddingFonts, Background, etc.) | Basic (JpegQuality, ImageDpi) |

## Conventions

- Tool methods on `*Tools` classes use `[McpServerTool(Name = "snake_case_name")]` plus `[Description]` on parameters; keep this pattern when adding tools.
- Contracts are plain records under `Contracts/`. Service interfaces live next to their implementations in `Services/`.
- The server is intended to be stateless beyond on-disk artifacts and the SQLite KB; do not introduce shared mutable Report instances across requests.
