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

## Quick Start

### Build and run with Docker (recommended)

```bash
# No private NuGet feed needed — FastReport.OpenSource is on NuGet.org
docker compose build
docker compose up -d
```

### Run locally

```bash
dotnet run --project src/FrxMcp.Server
```

The MCP endpoint is available at `http://127.0.0.1:3001/mcp`.

## Health Checks

- Liveness: `http://127.0.0.1:3001/health/live` — process is running
- Readiness: `http://127.0.0.1:3001/health/ready` — knowledge base is queryable

## Configuration

See `src/FrxMcp.Server/appsettings.json`:

- `FastReport:UseRuntime` — set to `false` to use placeholder service (structural-only validation)
- `KnowledgeBase:WarmupOnStartup` — build docs index at startup
- `KnowledgeBase:DocsPath` — directory containing `.md` and `.pdf` docs
- `KnowledgeBase:DatabasePath` — SQLite database location
- `Security:ApiKey` — optional bearer token that gates the `/mcp` endpoint (see Security)

## Security

**A report template can contain embedded C# script that executes during rendering.** Treat every client that can reach the `/mcp` endpoint as able to run arbitrary code inside the server process. Two controls apply:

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
- `validate_template` — Validate template + JSON data bindings. Keys in `dataJson`/`parametersJson` that the template does not define are reported as errors (an unknown *column* is a warning), so a typo surfaces here instead of silently rendering a blank report.
- `render_preview` — Render PDF preview (base64 or file)
- `export_report` — Export template to PDF file

### Knowledge Base Tools
- `index_fastreport_docs` — Build/refresh documentation index
- `list_fastreport_docs` — List indexed documents
- `search_fastreport_docs` — Full-text search across docs
- `read_fastreport_doc_chunk` — Read a specific documentation chunk
