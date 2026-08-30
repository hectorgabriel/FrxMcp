# FrxMcp

A .NET 10 MCP (Model Context Protocol) server that exposes FastReport OpenSource template operations (inspect, validate, render to PDF, export) and a SQLite-backed FastReport documentation knowledge base. The server runs as a persistent HTTP service; clients connect to `http://127.0.0.1:3001/mcp`.

## Key Differences from the Commercial Edition

This fork uses **FastReport.OpenSource** (public NuGet, no license required) instead of the commercial `FastReport.Core.Skia`:

| Feature | Commercial (`FastReport.Core.Skia`) | OpenSource (`FastReport.OpenSource`) |
|---|---|---|
| NuGet source | Private feed | [NuGet.org](https://www.nuget.org/packages/FastReport.OpenSource) |
| License | Required | Not required (MIT) |
| PDF export | `PDFExport` (rich) | `PDFSimpleExport` (basic) |
| PDF options | EmbeddingFonts, Background, JpegCompression, etc. | JpegQuality, ImageDpi only |
| Rendering | SkiaSharp | System.Drawing (libgdiplus on Linux) |
| Report objects | Map, rich text, MS Chart, SVG, sparkline, advanced matrix, digital signature | Not available — a template using one fails to load |

## Quick Start

### Build and run with Docker (recommended)

```bash
# No private NuGet feed needed — FastReport.OpenSource is on NuGet.org
docker compose build
docker compose up -d
```

The runtime image is ~610 MB. It deliberately does **not** copy the SDK targeting packs out of the
build stage; embedded report script still compiles without them.

### Run locally

```bash
dotnet run --project src/FrxMcp.Server
```

The MCP endpoint is available at `http://127.0.0.1:3001/mcp`.

## Health Checks

- Liveness: `http://127.0.0.1:3001/health/live` — process is running
- Readiness: `http://127.0.0.1:3001/health/ready` — HTTP 200 once the server can serve requests

The knowledge base is an optional subsystem, so an unusable index reports `Degraded` (still HTTP 200,
with the reason in the body) rather than failing readiness — the report tools do not depend on it.
The probe queries the existing index only; it never scans `docs/` or triggers a rebuild.

## Configuration

See `src/FrxMcp.Server/appsettings.json`:

- `FastReport:UseRuntime` — set to `false` to use placeholder service (structural-only validation)
- `FastReport:EnableScriptSecurity` — sandbox embedded report script (default `true`; see Security)
- `KnowledgeBase:WarmupOnStartup` — build docs index at startup
- `KnowledgeBase:DocsPath` — directory containing `.md` and `.pdf` docs
- `KnowledgeBase:DatabasePath` — SQLite database location
- `KnowledgeBase:AutoIndexIntervalSeconds` — how long a freshness check is trusted before a read re-scans `docs/` (default 30; 0 = every call). `index_fastreport_docs` always re-scans
- `KnowledgeBase:MaxSearchResults` — ceiling on `maxResults` for one search (default 50)
- `Security:ApiKey` — optional bearer token that gates the `/mcp` endpoint (see Security)
- `Security:OutputDirectories` — workspace-relative directories rendering may write to (default `["artifacts"]`; empty list allows the whole workspace)
- `Security:AllowedOrigins` — extra browser origins allowed to call `/mcp` (loopback is always allowed)
- `FastReport:RenderTimeoutSeconds` / `FastReport:MaxConcurrentRenders` / `FastReport:MaxInlineResponseBytes` — render budgets (see Security)

## Security

**A report template can contain embedded C# script that executes during rendering.** Three controls apply:

- **Script sandboxing (on by default).** `FastReport:EnableScriptSecurity` turns on FastReport's script validation and replaces the most dangerous BCL surface (`System.IO`, `System.Reflection`, …) with stubs, so a template that calls e.g. `File.WriteAllText` fails to compile instead of running. Set it to `false` only when every template rendered by this server is trusted and one legitimately needs blocked API surface. The sandbox also rejects any script containing `typeof`, `GetType`, `GetTypes` or `Assembly`; `System.Linq`, `System.Data`, generic collections and the `Report` API remain available.
- **Write confinement (on by default).** `render_preview`/`export_report` may only create `.pdf` files, and only under `Security:OutputDirectories` (default `artifacts`). Without this an `outputPath` could overwrite source, configuration or `.git` content with report bytes, since the workspace is your own repository.
- **Origin validation (always on).** The MCP specification requires local HTTP servers to validate the `Origin` header, otherwise a page in your browser can reach the loopback-bound port via DNS rebinding. Requests with no `Origin` (every non-browser MCP client) are unaffected; loopback origins are always accepted; add others with `Security:AllowedOrigins`.
- **Render budgets (on by default).** A render is cancelled after `FastReport:RenderTimeoutSeconds` (120), at most `FastReport:MaxConcurrentRenders` run at once, and an inline base64 PDF larger than `FastReport:MaxInlineResponseBytes` (16 MiB) is refused with advice to write to a file. A template controls its own cost — expressions, embedded script and unbounded data bands all run during preparation.
- **Network isolation (always on by default).** `docker-compose.yml` binds the port to `127.0.0.1` only, and the container runs as the non-root `app` user.
- **Bearer-token authentication (opt-in).** Set `Security:ApiKey` in configuration, or the `MCP_API_KEY` environment variable (the env var wins), to require `Authorization: Bearer <key>` on every `/mcp` request. Health endpoints stay open for probes. When no key is set the server logs a startup warning and the endpoint is unauthenticated — only acceptable behind a trusted network or authenticating proxy.

```bash
# Require a token when running locally
MCP_API_KEY=$(openssl rand -hex 32) dotnet run --project src/FrxMcp.Server
```

Clients then pass the token in the MCP server config, e.g. in `.vscode/mcp.json`:

```json
{
  "servers": {
    "frx-mcp": {
      "type": "http",
      "url": "http://127.0.0.1:3001/mcp",
      "headers": { "Authorization": "Bearer <key>" }
    }
  }
}
```

### PDF export options

> **PDF output is rasterised.** `PDFSimpleExport` draws each page into an embedded JPEG, so exported
> PDFs have no selectable or searchable text layer. That is also why the only meaningful tuning
> knobs are image-related.

`PDFSimpleExport` (OpenSource) supports only `jpegQuality` (1–100, clamped to 10–100 internally) and `imageDpi` (96–1200). The `embeddingFonts`, `background`, `imagesOriginalResolution`, and `jpegCompression` properties are accepted for compatibility with the commercial request shape but are ignored, and each returns a warning in the tool response.

## MCP Tools

### Report Tools
- `inspect_template` — Extract metadata from .frx templates
- `validate_template` — Validate template + JSON data bindings. A template that uses a report object this edition does not ship (a map, rich text, MS Chart, SVG, sparkline, advanced matrix or digital signature) fails here with `Can't find object <TypeName>`: FastReport aborts while loading the `.frx`, so the template cannot be rendered at all by the OpenSource build. Keys in `dataJson`/`parametersJson` that the template does not define are reported as errors (an unknown *column* is a warning), so a typo surfaces here instead of silently rendering a blank report.
- `render_preview` — Render PDF preview (base64 or file)
- `export_report` — Export template to PDF file

### Knowledge Base Tools
- `index_fastreport_docs` — Build/refresh documentation index
- `list_fastreport_docs` — List indexed documents
- `search_fastreport_docs` — Full-text search across docs
- `read_fastreport_doc_chunk` — Read a specific documentation chunk
