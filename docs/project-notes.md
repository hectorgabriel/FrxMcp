# FrxMcp — Project Notes

Practical guidance for AI agents using the FastReport MCP tools. These notes cover the server's known behaviors and workarounds that are not part of standard FastReport documentation.

## BusinessObjectDataSource Binding Limitation

### The gap

When a `.frx` template is authored with the FastReport designer, its DataBands are bound to `BusinessObjectDataSource` definitions in the template dictionary. The MCP server registers data via `report.RegisterData(DataTable, name)`, which creates a **system data source** — a separate object from the business-object source the template expects.

**Result:** DataBands iterate empty business objects and emit zero rows. Text-object expressions like `DatosGenerales.NombreResponsable` also fail because the data source is not available as a .NET object in the script context.

### What has been tried

| Approach | Result |
|---|---|
| `report.RegisterData(DataTable, name)` | Creates separate system source — BO-bound bands ignore it |
| `report.RegisterData(IEnumerable, name)` with `Dictionary<string,?>` | No discoverable properties via reflection |
| `Reflection.Emit` dynamic types with real .NET properties | `bo.LoadData(ArrayList)` silently rejects them (`RowCount` stays 0) |
| `bo.Reference = dynamicType` then `LoadData` | Still rejected — types don't match the template's compiled script assembly |
| Non-public `LoadData(IEnumerable, ArrayList)` via reflection | Same silent rejection |

**Root cause:** Templates with C# expressions require the actual .NET types from FastReport's compiled script assembly. Without the original application's business-object types, no programmatic approach populates `BusinessObjectDataSource` rows.

### What does work

- **Parameters** bind correctly via `report.SetParameterValue()`
- **Report-level text objects** with `[field]` bracket syntax resolve from system data sources
- **DataBand iteration** works when the template uses regular data sources (not BusinessObjectDataSource)

## Zero-Byte PDF Diagnostic

When `report.Prepare()` returns `true` but the exported PDF is empty (zero bytes):

1. Check `report.PreparedPages.Count` — if it's `0` while `report.Pages.Count > 0`, all page `VisibleExpression` conditions evaluated to `false`
2. Common `VisibleExpression` patterns: `[Estatus]==[EstatusDocumento]`, `[MuestraConceptos]=="OK"`, etc.
3. These fail because the data source they reference is empty (see BO limitation above)

## VisibleExpression Workaround

**Remove page visibility conditions from the `.frx` template** so pages always render:

```bash
sed 's/ VisibleExpression="[^"]*"//g' template.frx > template_novis.frx
```

This produces a copy with all `VisibleExpression` attributes stripped. Pages then render unconditionally, and `[field]` bracket-syntax expressions resolve from registered system `DataTable` sources.

**Trade-off:** All pages render regardless of data state. Conditional page visibility is lost.

## Data Type Requirements

Template fields have declared .NET types in the dictionary. Submitting JSON that doesn't match causes a `FormatException`:

| Template Field Example | Declared Type | Valid JSON |
|---|---|---|
| `DatosGeneralesConceptos.ServicioAutorizado` | `System.Int32` | `1` (not `"Vuelo"`) |
| `DatosGeneralesConceptos.PrecioUnitario` | `System.Decimal` | `4500.00` |
| `DatosGeneralesConceptos.Concepto` | `System.String` | `"Transporte Aéreo"` |

Use `inspect_template` first to discover the data sources and their structure, then match types in your JSON payload.

## Docker Image Details

- **Base:** Ubuntu Noble 24.04 (`mcr.microsoft.com/dotnet/aspnet:10.0`)
- **Apt sources:** `/etc/apt/sources.list.d/ubuntu.sources` (deb822 format, multiverse enabled)
- **Installed fonts:** DejaVu, Liberation 2, Caladea (Cambria-compatible), Carlito (Calibri-compatible), Microsoft Core Fonts (Arial, Times New Roman, Courier New, Verdana, Georgia, Trebuchet MS, Comic Sans MS)
- **Rendering:** Headless via `FastReport.Core.Skia` + `SkiaSharp.NativeAssets.Linux`
- **Output:** PDF only

## Template Pre-Processing

When a template doesn't render with the default `DataTable`-based data binding:

1. Use `inspect_template` to check if data sources are `BusinessObjectDataSource` type (the XML element name in the .frx)
2. If yes, check if pages have `VisibleExpression` attributes: `grep -o 'VisibleExpression="[^"]*"' template.frx`
3. Strip them: `sed 's/ VisibleExpression="[^"]*"//g' template.frx > template_clean.frx`
4. Render with `template_clean.frx`

If the template still doesn't render after this, check the Docker container logs for script compilation errors (e.g., missing assembly references or invalid C# expressions).
