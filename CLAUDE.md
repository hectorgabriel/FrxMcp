# CLAUDE.md

This file provides guidance to Claude Code (claude.ai/code) when working with code in this repository.

## Project Overview

A .NET 10 MCP (Model Context Protocol) server that exposes FastReport OpenSource template operations (inspect, validate, render to PDF, export) and a SQLite-backed FastReport documentation knowledge base. The server runs as a persistent HTTP service, not stdio — clients connect to `http://127.0.0.1:3001/mcp`.

**This is the OpenSource fork** — it uses `FastReport.OpenSource` and `FastReport.OpenSource.Export.PdfSimple` from NuGet.org (public, no license required). A sibling checkout at `../Acme.FastReport.McpServer` is described there as the original commercial project, but as of 2026-08-30 its `.csproj` also references `FastReport.OpenSource` 2026.2.3 — it is **not** currently a licensed build and behaves identically on edition-gated features. Check its `PackageReference` before treating it as a commercial fallback.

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

Reliability notes:

- **Freshness is checked at most once per `KnowledgeBase:AutoIndexIntervalSeconds` (default 30).** Every search/list/read used to walk the docs tree recursively and stat every file just to confirm nothing had changed — including on each readiness poll. Within the interval the previous scan is reused, so a docs edit can take up to that long to appear; `index_fastreport_docs` always re-scans immediately. Set the interval to 0 to check on every call.
- **Search terms are quoted phrases.** `BuildFtsQueries` emits `"term"*`, not `term*`. A bare term that happens to be an FTS5 operator (`AND`, `OR`, `NOT`, `NEAR`) is parsed as syntax, so an ordinary query like `fonts AND images` used to fail with `fts5: syntax error near "AND"`.
- **`maxResults` is clamped** to `KnowledgeBase:MaxSearchResults` (default 50) with a warning, so one call cannot return the whole corpus.
- **The knowledge base is optional to readiness.** `KnowledgeBaseHealthCheck` calls `GetStatusAsync`, which queries the existing database and never scans or rebuilds. An unusable index reports `Degraded` (still HTTP 200) rather than `Unhealthy`: the four report tools do not depend on it, and a missing `docs/` folder — for example a container run without the workspace bind mount — used to leave the server permanently "not ready".

### FastReport OpenSource runtime notes

- Uses `FastReport.OpenSource` (2026.2.3) + `FastReport.OpenSource.Export.PdfSimple` (2026.2.3) — both public on NuGet.org.
- Rendering uses System.Drawing (libgdiplus on Linux), not SkiaSharp.
- **Commercial-only report objects fail at load.** The OpenSource assembly does not register the objects that ship only in the commercial edition, so a template containing one aborts inside `Report.Load` with `Can't find object <TypeName>` — before any binding, script or rendering happens. `validate_template` surfaces this as an error, not a warning, and there is no partial render to fall back on. Verified case: `artifacts/Sales_USA.frx` fails with `Can't find object MapObject`. The commercial build additionally creates map, rich-text, MS Chart, SVG, sparkline, advanced-matrix and digital-signature objects, whose factory methods are absent from `FastReport.OpenSource`. The fix is to strip the object from the `.frx` or render it with a genuinely licensed FastReport build — the sibling checkout at `../Acme.FastReport.McpServer` is not one (see Project Overview) and fails identically.
- `PDFSimpleExport` only supports `JpegQuality` (10-100) and `ImageDpi` (96-1200). Commercial options like `EmbeddingFonts`, `Background`, `ImagesOriginalResolution`, and `JpegCompression` are not available. The server warns when unsupported options are requested.
- The Dockerfile uses **Ubuntu Noble (24.04)**-based `aspnet:10.0`. `libgdiplus` is installed for System.Drawing support.
- **The runtime image does not need the SDK targeting packs.** It used to copy `/usr/share/dotnet/packs` out of the build stage, adding 104 MB. Report script compiles and runs without them — verified by A/B rendering a template whose script exercises `System.Linq`, `System.Data.DataTable` and `DateTime`, with byte-identical output either way — so the copy was dropped and the image went from 737 MB to 610 MB.
- **Fonts installed**: `fonts-dejavu-core`, `fonts-liberation2`, `fonts-crosextra-caladea` (Cambria-compatible), `fonts-crosextra-carlito` (Calibri-compatible), `ttf-mscorefonts-installer` (Arial, Times New Roman, Courier New, Verdana, Georgia, Trebuchet MS, Comic Sans MS — from multiverse, requires EULA pre-acceptance via `debconf-set-selections`). Also `libgdiplus`, `libicu74`, `libharfbuzz0b`.
- **PDF output is rasterised.** `PDFSimpleExport` draws each page into an embedded JPEG (`/Image` + `DCTDecode`, no `/Font`), so exported PDFs have no selectable or searchable text layer. This is why `JpegQuality` and `ImageDpi` are the only meaningful knobs, and why tests compare rendered pages by hashing stream payloads rather than extracting text. The trailer also carries a random `/ID`, so two renders of identical data are never byte-identical.
- **BusinessObjectDataSource binding**: FastReport resolves business-object columns through real CLR property descriptors (`Column.PropName`), so a `DataTable`, `Dictionary<string, object>` or `ExpandoObject` binds as empty rather than failing. `BusinessObjectRowTypeFactory` emits a runtime type with one auto-property per template column and hands `Report.RegisterData(IEnumerable, name)` a strongly-typed `List<T>`. Value-type columns are widened to `Nullable<T>` so an absent field stays blank instead of rendering `0`.
- **Binding schema comes from the loaded `Report`**, not from a second parse of the `.frx` XML — `BuildBindingMetadata` reads `report.Dictionary.AllObjects` and `report.Parameters`, so data source kinds and column CLR types are whatever FastReport itself resolved.
- **Unknown payload keys are errors.** An unrecognised `dataJson` data source or `parametersJson` parameter now fails with a message listing what the template does define; an unrecognised *column* is a warning. Silently ignoring these is what let a typo'd payload render a blank report while `validate_template` reported success.
- **Zero-byte PDF diagnostic**: implemented in `DescribeEmptyPdf`. When `Prepare()` returns true but `report.PreparedPages.Count` is 0 while `report.Pages.Count > 0`, the error says every page's `VisibleExpression` evaluated false rather than blaming the host platform. **Workaround**: strip `VisibleExpression="..."` from `.frx` page elements.
- **Numeric/date columns accept JSON strings.** `ConvertJsonValue` parses string payloads with `InvariantCulture`, so an `Int32` column such as `DatosGeneralesConceptos.ServicioAutorizado` no longer throws `FormatException` when the caller sends `"2"`.
- **Report script is sandboxed by default.** `FastReportRuntimeConfigurator` sets `Config.WebMode` and turns on `Config.EnableScriptSecurity` + `ScriptSecurityProps.AddStubClasses` before the first FastReport object exists. Templates can embed C# that runs during `Prepare()`, so without this any caller reaching `/mcp` has code execution in the server process. Disable only for fully trusted templates via `FastReport:EnableScriptSecurity=false`.
- **What the sandbox actually blocks.** `AddStubClasses` replaces System.IO/System.Reflection members, and a regex stop list rejects any script containing `typeof`, `GetType`, `GetTypes` or `Assembly` — so a template doing `table.Columns.Add("c", typeof(string))` will not compile. Verified working under the sandbox: `System.Linq`, `System.Data.DataTable`, generic collections, `DateTime`, and the `Report` API. A stub hit produces a useful message (`CS0117: Please, don't use the method 'Exists'`) but a stop-list hit surfaces from FastReport only as `CompilerException: Error`, so `DescribeException` appends the constraint and the setting that relaxes it.
- **Write confinement.** `ResolveOutputFilePath` pins the extension to `.pdf` and confines writes to `Security:OutputDirectories` (default `artifacts`). Being inside the workspace is not a boundary on its own — the workspace is the caller's repository, so an unconstrained `outputPath` can overwrite source, config or `.git` content.
- **Origin validation.** `OriginValidator` rejects non-loopback browser origins on `/mcp` (MCP spec requirement against DNS rebinding). A missing `Origin` header — every non-browser client — is allowed through; the literal string `null` (sandboxed iframe, `file://`) is not.
- **Render budgets.** `FastReportExecutionService` gates renders behind a `SemaphoreSlim` (`MaxConcurrentRenders`), applies a linked-CTS timeout (`RenderTimeoutSeconds`), preparing via `report.PrepareAsync(token)` — the only genuinely cancellable step — and refuses inline base64 responses over `MaxInlineResponseBytes`. Tool methods take a `CancellationToken`; the MCP SDK injects it and keeps it out of the published tool schema.

## Key differences from the commercial edition

| Aspect | Commercial edition (`FastReport.Core.Skia`) | OpenSource (this repo) |
|---|---|---|
| Package | `FastReport.Core.Skia` | `FastReport.OpenSource` |
| NuGet feed | Private | Public (NuGet.org) |
| PDF export class | `FastReport.Export.Pdf.PDFExport` | `FastReport.Export.PdfSimple.PDFSimpleExport` |
| Docker build | Requires `--secret` for NuGet config | No secrets needed |
| SkiaSharp deps | `SkiaSharp.NativeAssets.Linux`, `HarfBuzzSharp.NativeAssets.Linux` | Not needed (uses System.Drawing) |
| PDF options | Full (EmbeddingFonts, Background, etc.) | Basic (JpegQuality, ImageDpi) |
| Report objects | Adds map, rich text, MS Chart, SVG, sparkline, advanced matrix, digital signature | Those objects are absent — a template using one fails to load |

## Conventions

- Tool methods on `*Tools` classes use `[McpServerTool(Name = "snake_case_name")]` plus `[Description]` on parameters; keep this pattern when adding tools.
- Contracts are plain records under `Contracts/`. Service interfaces live next to their implementations in `Services/`.
- The server is intended to be stateless beyond on-disk artifacts and the SQLite KB; do not introduce shared mutable Report instances across requests.
