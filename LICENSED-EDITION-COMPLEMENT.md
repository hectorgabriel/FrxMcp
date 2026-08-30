# Complementing a Licensed-FastReport MCP Server

This document summarizes **FrxMcp** (this repo) and explains
how to carry its work over to a sibling project that uses the **licensed/commercial FastReport
package** (`FastReport.Core.Skia` / FastReport .NET with the full `PDFExport`). It has two goals:

1. **Port the portable parts** — the hardening and structural fixes here are edition-independent
   and should be applied to the licensed project verbatim or nearly so.
2. **Flag the edition-specific parts** — a handful of behaviors were deliberately constrained
   because the OpenSource edition is missing components and export options that the licensed
   package provides. In the licensed project these constraints should be *relaxed*, not copied.

> **Applicability note (verified 2026-08-30).** The sibling project at `../Acme.FastReport.McpServer`
> references `FastReport.OpenSource` 2026.2.3 + `FastReport.OpenSource.Export.PdfSimple` 2026.2.3 —
> the same packages as this repo — even though its `CLAUDE.md` describes it as the commercial fork.
> **There is currently no licensed checkout on this machine.** Section 4 therefore describes work
> still to be done against a real licensed package, not a port between two existing repos, and
> `../Acme.FastReport.McpServer` cannot be used as a fallback for edition-gated features: it fails
> on them exactly as this repo does. Re-check its `PackageReference` before relying on any of this.
> Section 3 applies regardless of edition.

Baseline for this summary: commit `0494ef3` of the OpenSource server. Sections 3 and 6 were
refreshed at that commit; anything not called out below still reflects the initial commit `1f6d8c1`.

---

## 1. What this server is

A .NET 10 MCP server (HTTP transport at `/mcp`) exposing FastReport template operations plus a
SQLite-backed documentation knowledge base.

- **Report tools:** `inspect_template`, `validate_template`, `render_preview`, `export_report`.
- **Knowledge-base tools:** `index_fastreport_docs`, `list_fastreport_docs`,
  `search_fastreport_docs`, `read_fastreport_doc_chunk`.
- **Security boundary:** every tool path passes through `WorkspacePathResolver`, which confines file
  access to the workspace root (`ContentRootPath`, `/workspace` in Docker) and resolves symlinks to
  block escapes.
- **Rendering:** `report.Prepare()` then `PDFSimpleExport`. PDF is the only supported output format.

---

## 2. Edition differences at a glance

| Aspect | OpenSource (this repo) | Licensed / commercial |
|---|---|---|
| NuGet package | `FastReport.OpenSource` (NuGet.org, MIT) | `FastReport.Core.Skia` (private feed, license required) |
| PDF export class | `FastReport.Export.PdfSimple.PDFSimpleExport` | `FastReport.Export.Pdf.PDFExport` |
| Rendering backend | System.Drawing (`libgdiplus` on Linux) | SkiaSharp (`SkiaSharp.NativeAssets.Linux`, `HarfBuzzSharp.NativeAssets.Linux`) |
| Docker restore | No secret (public feed) | Needs `--secret` / NuGet config for the private feed |
| PDF options | `JpegQuality`, `ImageDpi` only | Full set (font embedding, backgrounds, image resolution, JPEG compression, …) |
| Map / gauge / advanced objects | **Not available** | Available |

---

## 3. What ports directly to the licensed project

These changes are edition-independent. Apply them as-is.

### 3.1 Buildable project layout
- Keep every service class inside the server project's compile glob. In this repo the original
  breakage was five service files sitting in a stray directory outside the `.csproj`; the fix was to
  relocate them under `src/<Project>/Services/`.
- Ship a solution file (classic `.sln`) that the Dockerfile and CI reference. The .NET 10 SDK now
  defaults to `.slnx`; generate `.sln` explicitly (`dotnet new sln --format sln`) if the tooling
  expects the classic format.

### 3.2 `.gitignore`
Exclude build output (`bin/`, `obj/`), the rebuildable knowledge-base DB
(`artifacts/knowledge/*.db*`), generated report output (`artifacts/output/*`), and OS cruft
(`.DS_Store`). The KB database and exported PDFs are regenerated at runtime and should never be
committed.

### 3.3 Non-root container user
Run the container as the base image's non-root `app` user (UID 1654):

```dockerfile
RUN chown -R app:app /workspace
USER app
```

This matters for **both** editions because **a FastReport template can embed C# script that executes
during `Prepare()`** — you do not want that running as root. Bind-mount caveat: on Linux hosts the
mounted workspace must be writable by UID 1654 (grant group/other write, or run with
`--user "$(id -u):$(id -g)"`); Docker Desktop handles this transparently. Verified in this repo: the
container writes the KB DB and exported PDFs to the bind mount as `app:app`.

### 3.4 Opt-in bearer-token authentication + unauthenticated warning
`/mcp` has no auth by default and is protected only by the localhost port binding. This repo added:
- `Security:ApiKey` (config) / `MCP_API_KEY` (env var, wins) → requires
  `Authorization: Bearer <key>` on `/mcp`, using a constant-time comparison. Health endpoints stay
  open for probes.
- A prominent startup **warning** when no key is set, stating that the endpoint executes template C#.

The template-executes-code risk is identical (or higher) in the licensed edition, so this gate is
just as valuable there. Middleware lives in `Program.cs` before `MapMcp`.

### 3.5 SQLite advisory suppression (documented)
`Microsoft.Data.Sqlite` transitively pulls `SQLitePCLRaw.lib.e_sqlite3 <= 2.1.11`, flagged by
`NU1903` for **CVE-2025-6965**. The advisory has **no patched release**. It requires attacker-controlled
SQL to exploit; this server runs only static, fully parameterized queries (the FTS search term is a
bound `MATCH` parameter), so it is **not reachable**. Both projects use the same `Microsoft.Data.Sqlite`,
so the same documented `NuGetAuditSuppress` applies:

```xml
<ItemGroup>
  <!-- CVE-2025-6965: no patched release; not reachable (all SQL is static/parameterized).
       Remove once SQLitePCLRaw ships a fix. -->
  <NuGetAuditSuppress Include="https://github.com/advisories/GHSA-2m69-gcr7-jv3q" />
</ItemGroup>
```

### 3.6 Nullability hygiene
`PlaceholderReportExecutionService` returned a possibly-null `TemplatePath` into a non-nullable record
field (CS8604). Coalesce to a sensible label. Same pattern likely exists in the licensed project's
placeholder path.

### 3.7 Verification approach
Because the render path needs a native backend absent on macOS, verify rendering **in the Linux
container**, not on the dev host. This repo drives the live `/mcp` endpoint (JSON-RPC over the
Streamable-HTTP/SSE transport) and asserts a valid PDF (`%PDF-` header + `%%EOF`). The same harness
works against the licensed server.

### 3.8 Hardening added after the initial commit
All of the following landed after baseline `1f6d8c1`, are edition-independent, and should be ported:

- **Script sandboxing** (`7a6a0e8`) — `FastReportRuntimeConfigurator` sets `Config.WebMode` plus
  `EnableScriptSecurity` + `AddStubClasses` before the first FastReport object exists. A template's
  embedded C# runs during `Prepare()`, so without this any caller reaching `/mcp` has code execution
  in the server process. This matters *more* in the licensed edition, not less.
- **Write confinement** (`7a6a0e8`) — `ResolveOutputFilePath` pins the extension to `.pdf` and
  confines writes to `Security:OutputDirectories`. Workspace containment alone is not a boundary:
  the workspace is the caller's own repository.
- **Origin validation** (`7a6a0e8`) — `OriginValidator` rejects non-loopback browser origins on
  `/mcp` per the MCP spec (DNS-rebinding defence); absent `Origin` is allowed, literal `null` is not.
- **Render budgets** (`7a6a0e8`) — `SemaphoreSlim` on `MaxConcurrentRenders`, a linked-CTS
  `RenderTimeoutSeconds`, `PrepareAsync(token)`, and a `MaxInlineResponseBytes` cap on base64 replies.
- **BusinessObject binding** (`4af26d9`) — see section 6; this replaced the `DataTable` approach.
- **Unknown payload keys are errors** (`4af26d9`) — an unrecognised data source or parameter fails
  with a list of what the template does define; an unknown *column* is a warning.
- **Knowledge-base readiness and rescan fixes** (`b742bce`, `9ab7e70`) — the KB is optional to
  readiness (`Degraded`, not `Unhealthy`), freshness is checked at most once per
  `AutoIndexIntervalSeconds`, FTS terms are quoted phrases, `maxResults` is clamped, and the SQLite
  WAL is checkpointed after indexing.
- **Sandbox diagnostics** (`dcb2fcf`) — a stop-list hit surfaces from FastReport only as
  `CompilerException: Error`, so `DescribeException` appends the constraint and the relaxing setting.
- **Slimmer runtime image** (`76c3c7e`) — the SDK targeting-pack copy was dropped (737 MB → 610 MB);
  report script still compiles. Re-verify against the licensed package's own native assets.

---

## 4. What must CHANGE for the licensed edition

Do **not** copy these constraints — the licensed package removes them.

### 4.1 Use `PDFExport`, not `PDFSimpleExport`
Swap `FastReport.Export.PdfSimple.PDFSimpleExport` for `FastReport.Export.Pdf.PDFExport`. The
licensed exporter supports the full option set below.

### 4.2 `PdfExportOptions` — the "unsupported" options become real
In the OpenSource server, four options are accepted only for request-shape compatibility and are
**ignored with a warning**. In the licensed edition they are genuine knobs — wire them to `PDFExport`
and **remove the "not supported" warnings**.

| Option | OpenSource behavior | Licensed behavior |
|---|---|---|
| `JpegQuality` (1–100) | Supported (`export.JpegQuality`) | Supported |
| `ImageDpi` (96–1200) | Supported (`export.ImageDpi`) | Supported |
| `EmbeddingFonts` | Ignored + warning (always embedded) | Real → `PDFExport.EmbeddingFonts` |
| `Background` | Ignored + warning (always rendered) | Real → `PDFExport.Background` |
| `ImagesOriginalResolution` | Mapped to `ImageDpi` (true→1200, false→300) | Real → `PDFExport.ImagesOriginalResolution` |
| `JpegCompression` | Ignored + warning (always on) | Real → `PDFExport.JpegCompression` |

Concretely in the licensed project: delete the `BuildPdfExportWarnings` entries for these four
options, replace the `ImagesOriginalResolution → ImageDpi` mapping with the direct property, and
update each `[Description]` on `PdfExportOptions` and the `render_preview` / `export_report` tool
descriptions to state the options are honored.

### 4.3 Commercial-only report objects render
The OpenSource engine throws `Can't find object <Name>` for components it doesn't ship. Verified this
session: `artifacts/Sales_USA.frx` failed with **`Can't find object MapObject`** because the Map
plugin is commercial-only. Other commercial-only objects (gauges, advanced matrices, etc.) behave the
same. In the licensed edition these templates render normally — so templates that fail here are
expected to **succeed there**, and the licensed project's test corpus can include them.

### 4.4 Docker base image and native assets
- OpenSource: Ubuntu-based `aspnet:10.0` + `libgdiplus` (System.Drawing).
- Licensed: SkiaSharp backend needs `SkiaSharp.NativeAssets.Linux` and
  `HarfBuzzSharp.NativeAssets.Linux` restored, and typically **does not** need `libgdiplus`. Keep the
  font packages (DejaVu, Liberation, Caladea/Carlito, msttcorefonts) — fonts matter to both backends.

### 4.5 Private feed + build secret
The licensed package restores from a private NuGet feed. The Dockerfile must mount a NuGet config as
a build secret (`RUN --mount=type=secret,...`) rather than the secret-free restore used here. Keep
the credentials out of image layers and out of git.

### 4.6 Licensing / activation
Whatever license-key or activation step the commercial package requires must be provisioned at
build or runtime (env var / mounted file), and must not be committed. Not applicable to OpenSource.

---

## 5. Render verification results (this session, Linux container)

| Template | Result | Output |
|---|---|---|
| `artifacts/test-noscript.frx` | success | 138,166-byte valid PDF |
| `artifacts/project_status_report.frx` | success | 228,471-byte valid PDF |
| `artifacts/lines_shapes.frx` | success | 387,051-byte valid PDF |
| `artifacts/Sales_USA.frx` | **fail** | `Can't find object MapObject` (commercial-only; would render in licensed edition) |

The server correctly surfaced the MapObject failure as an error instead of crashing or writing a
zero-byte PDF — the empty-output guard in `ExecutePdfExport` is worth keeping in both editions.

---

## 6. Shared gotchas (documented in CLAUDE.md, apply to both editions)

- **BusinessObjectDataSource binding — solved, port the solution.** `RegisterData(DataTable, name)`
  creates a *separate* system data source, so expressions bound to `BusinessObjectDataSource`
  definitions never resolve it; a `Dictionary<string, object>` or `ExpandoObject` binds empty for the
  same reason (FastReport resolves columns through real CLR property descriptors via `Column.PropName`).
  `BusinessObjectRowTypeFactory` (`4af26d9`) emits a runtime type with one auto-property per template
  column and passes a strongly-typed `List<T>`, widening value types to `Nullable<T>` so an absent
  field renders blank instead of `0`. This superseded the JSON→`DataTable` converter entirely.
- **Zero-byte PDF / `VisibleExpression`:** if `Prepare()` returns true but `PreparedPages.Count == 0`
  while `Pages.Count > 0`, page `VisibleExpression` conditions all evaluated false — strip them (the
  `_novis` template variants exist for this reason).
- **Dictionary type mismatches:** fields declared `Int32` in the template dictionary used to throw
  `FormatException` when bound with string values. `ConvertJsonValue` now parses string payloads with
  `InvariantCulture`, so a JSON `"2"` binds to an `Int32` column cleanly.

---

## 7. Port checklist for the licensed project

- [ ] Confirm the target actually uses the licensed FastReport package. **As of 2026-08-30 no
      checkout on this machine does** — `../Acme.FastReport.McpServer` is OpenSource too.
- [ ] Relocate any out-of-project service files; ensure `dotnet build` on the `.sln` is clean.
- [ ] Add/verify `.gitignore` (build output, KB DB, report output, OS files).
- [ ] Add non-root `USER app` + `chown` to the Dockerfile; document the bind-mount UID caveat.
- [ ] Add the `Security:ApiKey` / `MCP_API_KEY` bearer gate + unauthenticated startup warning.
- [ ] Add the documented `NuGetAuditSuppress` for CVE-2025-6965.
- [ ] Fix any placeholder-service nullability warnings.
- [ ] Switch to `PDFExport` and make the four extra `PdfExportOptions` real (drop the warnings).
- [ ] Restore Skia native assets; drop `libgdiplus` if unused; keep fonts.
- [ ] Wire the private-feed build secret and license activation.
- [ ] Verify rendering in the Linux container against the live `/mcp` endpoint, including a
      map/gauge template that only the licensed edition can render.
