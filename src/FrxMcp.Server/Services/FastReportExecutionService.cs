using System.Data;
using System.Globalization;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;
using FastReport;
using FastReport.Data;
using FastReport.Export.PdfSimple;
using Microsoft.Extensions.Logging;
using FrxMcp.Server.Contracts;

namespace FrxMcp.Server.Services;

public sealed class FastReportExecutionService : IReportExecutionService
{
    private const string InlineTemplateLabel = "(inline templateXml)";
    private const string EmptyPdfError = "FastReport completed without producing a non-empty output PDF. On non-Linux hosts this usually means the native rendering backend (System.Drawing / SkiaSharp) is unavailable; run the server in the Docker (Linux) image.";

    private static readonly JsonDocumentOptions JsonDocumentOptions = new()
    {
        AllowTrailingCommas = true,
        CommentHandling = JsonCommentHandling.Skip
    };

    private readonly IFrxTemplateInspector _templateInspector;
    private readonly ILogger<FastReportExecutionService> _logger;
    private readonly IWorkspacePathResolver _workspacePathResolver;

    public FastReportExecutionService(
        IWorkspacePathResolver workspacePathResolver,
        IFrxTemplateInspector templateInspector,
        ILogger<FastReportExecutionService> logger)
    {
        _workspacePathResolver = workspacePathResolver;
        _templateInspector = templateInspector;
        _logger = logger;
    }

    public async Task<ValidateTemplateResult> ValidateAsync(ValidateTemplateRequest request)
    {
        var errors = new List<string>();
        var hasInlineXml = !string.IsNullOrWhiteSpace(request.TemplateXml);
        string resolvedTemplatePath;

        try
        {
            resolvedTemplatePath = ResolveTemplateSource(request.TemplatePath, request.TemplateXml);
        }
        catch (Exception exception)
        {
            _logger.LogWarning(exception, "Validation failed before inspection for template '{TemplatePath}'.", request.TemplatePath);
            return new ValidateTemplateResult(false, false, true, "runtime-bindable", request.TemplatePath ?? InlineTemplateLabel, [exception.Message], []);
        }

        var inspection = hasInlineXml
            ? await _templateInspector.InspectAsync(null, request.TemplateXml)
            : await _templateInspector.InspectAsync(resolvedTemplatePath);
        if (!inspection.Success)
        {
            errors.AddRange(inspection.Errors);
        }

        TemplateBindingMetadata metadata;

        try
        {
            metadata = LoadTemplateBindingMetadata(LoadTemplateDocument(request.TemplateXml, resolvedTemplatePath), resolvedTemplatePath);
        }
        catch (Exception exception)
        {
            _logger.LogWarning(exception, "Validation failed while reading template metadata for '{TemplatePath}'.", resolvedTemplatePath);
            errors.Add(exception.Message);
            return new ValidateTemplateResult(errors.Count == 0, errors.Count == 0, true, "runtime-bindable", resolvedTemplatePath, errors, []);
        }

        try
        {
            _ = ParseDataTables(request.DataJson, metadata);
        }
        catch (Exception exception)
        {
            errors.Add(exception.Message);
        }

        try
        {
            _ = ParseParameters(request.ParametersJson, metadata);
        }
        catch (Exception exception)
        {
            errors.Add(exception.Message);
        }

        try
        {
            using var report = new Report();
            LoadReport(report, request.TemplateXml, resolvedTemplatePath);
        }
        catch (Exception exception)
        {
            _logger.LogWarning(exception, "FastReport failed to load template '{TemplatePath}'.", resolvedTemplatePath);
            errors.Add($"FastReport failed to load template '{resolvedTemplatePath}': {DescribeException(exception)}");
        }

        return new ValidateTemplateResult(
            Success: errors.Count == 0,
            Valid: errors.Count == 0,
            RuntimeAvailable: true,
            ValidationMode: "runtime-bindable",
            TemplatePath: resolvedTemplatePath,
            Errors: errors,
            Warnings: []);
    }

    public async Task<RenderPreviewResult> RenderPreviewAsync(RenderPreviewRequest request)
    {
        // FastReport's Prepare/Export is synchronous and CPU/IO bound; run it off
        // the request thread so concurrent MCP calls do not starve the thread pool.
        var result = await Task.Run(() => ExecutePdfExport(
            request.TemplatePath, request.TemplateXml, request.OutputPath, request.Format, request.DataJson, request.ParametersJson, request.PdfOptions));

        return new RenderPreviewResult(
            Success: result.Success,
            ProducedArtifact: result.ProducedArtifact,
            RuntimeAvailable: result.RuntimeAvailable,
            TemplatePath: result.TemplatePath,
            OutputPath: result.OutputPath,
            Format: result.Format,
            Errors: result.Errors,
            Warnings: result.Warnings,
            ContentBase64: result.ContentBase64);
    }

    public Task<ExportReportResult> ExportReportAsync(ExportReportRequest request)
    {
        // See RenderPreviewAsync: keep heavy synchronous rendering off the request thread.
        return Task.Run(() => ExecutePdfExport(
            request.TemplatePath, request.TemplateXml, request.OutputPath, request.Format, request.DataJson, request.ParametersJson, request.PdfOptions));
    }

    private ExportReportResult ExecutePdfExport(
        string? templatePath,
        string? templateXml,
        string? outputPath,
        string format,
        string? dataJson,
        string? parametersJson,
        PdfExportOptions? pdfOptions)
    {
        var normalizedFormat = NormalizeFormat(format);
        string resolvedTemplatePath;
        string? resolvedOutputPath = null;

        try
        {
            resolvedTemplatePath = ResolveTemplateSource(templatePath, templateXml);

            if (!string.IsNullOrWhiteSpace(outputPath))
            {
                resolvedOutputPath = _workspacePathResolver.ResolveOutputFilePath(outputPath);
            }
        }
        catch (Exception exception)
        {
            return new ExportReportResult(false, false, true, templatePath ?? InlineTemplateLabel, outputPath, normalizedFormat, [exception.Message], []);
        }

        if (!string.Equals(normalizedFormat, "pdf", StringComparison.OrdinalIgnoreCase))
        {
            return new ExportReportResult(
                Success: false,
                ProducedArtifact: false,
                RuntimeAvailable: true,
                TemplatePath: resolvedTemplatePath,
                OutputPath: resolvedOutputPath,
                Format: normalizedFormat,
                Errors: [$"Only 'pdf' output is currently supported. Received '{normalizedFormat}'."],
                Warnings: []);
        }

        try
        {
            var metadata = LoadTemplateBindingMetadata(LoadTemplateDocument(templateXml, resolvedTemplatePath), resolvedTemplatePath);
            var dataTables = ParseDataTables(dataJson, metadata);
            var parameters = ParseParameters(parametersJson, metadata);
            var warnings = BuildPdfExportWarnings(metadata, pdfOptions);

            using var report = new Report();
            LoadReport(report, templateXml, resolvedTemplatePath);
            BindDataSources(report, dataTables);
            BindParameters(report, parameters);

            if (!report.Prepare())
            {
                return new ExportReportResult(false, false, true, resolvedTemplatePath, resolvedOutputPath, normalizedFormat, ["FastReport did not prepare the report successfully."], []);
            }

            using var export = new PDFSimpleExport();
            ApplyPdfSimpleExportOptions(export, pdfOptions);

            string? contentBase64 = null;

            if (resolvedOutputPath is not null)
            {
                var outputDirectory = Path.GetDirectoryName(resolvedOutputPath);
                if (!string.IsNullOrEmpty(outputDirectory))
                {
                    Directory.CreateDirectory(outputDirectory);
                }

                report.Export(export, resolvedOutputPath);

                // Require a non-empty file: some native backends (e.g. an unsupported host
                // platform) can return without throwing yet leave a zero-byte PDF behind.
                // Treating that as success would silently hand back a broken artifact.
                if (!File.Exists(resolvedOutputPath) || new FileInfo(resolvedOutputPath).Length == 0)
                {
                    return new ExportReportResult(false, false, true, resolvedTemplatePath, resolvedOutputPath, normalizedFormat, [EmptyPdfError], warnings);
                }
            }
            else
            {
                using var buffer = new MemoryStream();
                report.Export(export, buffer);

                if (buffer.Length == 0)
                {
                    return new ExportReportResult(false, false, true, resolvedTemplatePath, resolvedOutputPath, normalizedFormat, [EmptyPdfError], warnings);
                }

                contentBase64 = Convert.ToBase64String(buffer.ToArray());
            }

            return new ExportReportResult(
                Success: true,
                ProducedArtifact: true,
                RuntimeAvailable: true,
                TemplatePath: resolvedTemplatePath,
                OutputPath: resolvedOutputPath,
                Format: normalizedFormat,
                Errors: [],
                Warnings: warnings,
                ContentBase64: contentBase64);
        }
        catch (Exception exception)
        {
            _logger.LogError(exception, "FastReport failed while exporting template '{TemplatePath}' to '{OutputPath}'.", resolvedTemplatePath, resolvedOutputPath);

            return new ExportReportResult(
                Success: false,
                ProducedArtifact: false,
                RuntimeAvailable: true,
                TemplatePath: resolvedTemplatePath,
                OutputPath: resolvedOutputPath,
                Format: normalizedFormat,
                Errors: [DescribeException(exception)],
                Warnings: []);
        }
    }

    private static string DescribeException(Exception exception)
    {
        var innermost = exception.GetBaseException();

        if (ReferenceEquals(innermost, exception) || string.Equals(innermost.Message, exception.Message, StringComparison.Ordinal))
        {
            return exception.Message;
        }

        if (exception is TargetInvocationException)
        {
            return $"{innermost.GetType().Name}: {innermost.Message}";
        }

        return $"{exception.Message} Inner: {innermost.GetType().Name}: {innermost.Message}";
    }

    private static void BindDataSources(Report report, IReadOnlyCollection<DataTable> dataTables)
    {
        // Register each DataTable as a system data source so [field] bracket
        // expressions resolve.  BusinessObjectDataSource-bound templates need
        // their page VisibleExpression conditions removed for pages to render.
        report.Dictionary.ClearRegisteredData();

        foreach (var dataTable in dataTables)
        {
            report.RegisterData(dataTable, dataTable.TableName);

            if (report.GetDataSource(dataTable.TableName) is DataSourceBase dataSource)
            {
                dataSource.Enabled = true;
            }
        }
    }

    private static void BindParameters(Report report, IReadOnlyDictionary<string, object?> parameters)
    {
        foreach (var (name, value) in parameters)
        {
            report.SetParameterValue(name, value);
        }
    }

    /// <summary>
    /// Applies tuning options to <c>PDFSimpleExport</c>, which supports only
    /// <c>JpegQuality</c> (10–100) and <c>ImageDpi</c> (96–1200). <c>ImagesOriginalResolution</c>
    /// is translated into an <c>ImageDpi</c> value when <c>ImageDpi</c> is not set directly.
    /// <c>EmbeddingFonts</c>, <c>Background</c>, and <c>JpegCompression</c> have no equivalent
    /// here — they are ignored (and surfaced as warnings by <see cref="BuildPdfExportWarnings"/>).
    /// </summary>
    private static void ApplyPdfSimpleExportOptions(PDFSimpleExport export, PdfExportOptions? pdfOptions)
    {
        if (pdfOptions is null)
        {
            return;
        }

        if (pdfOptions.JpegQuality is < 1 or > 100)
        {
            throw new InvalidOperationException("The 'jpegQuality' option must be between 1 and 100.");
        }

        // PDFSimpleExport clamps JpegQuality to 10-100 internally.
        if (pdfOptions.JpegQuality.HasValue)
        {
            export.JpegQuality = pdfOptions.JpegQuality.Value;
        }

        if (pdfOptions.ImageDpi is < 96 or > 1200)
        {
            throw new InvalidOperationException("The 'imageDpi' option must be between 96 and 1200.");
        }

        // Prefer the explicit ImageDpi knob. Fall back to the legacy
        // ImagesOriginalResolution flag (true -> 1200 DPI, false -> 300 DPI) only
        // when ImageDpi is not supplied, so old commercial-shaped requests still work.
        if (pdfOptions.ImageDpi.HasValue)
        {
            export.ImageDpi = pdfOptions.ImageDpi.Value;
        }
        else if (pdfOptions.ImagesOriginalResolution.HasValue)
        {
            export.ImageDpi = pdfOptions.ImagesOriginalResolution.Value ? 1200 : 300;
        }
    }

    private static IReadOnlyList<string> BuildPdfExportWarnings(TemplateBindingMetadata metadata, PdfExportOptions? pdfOptions)
    {
        var warnings = new List<string>();

        // PDFSimpleExport does not support EmbeddingFonts, Background, or
        // JpegCompression — warn when these are requested.
        if (pdfOptions?.EmbeddingFonts.HasValue is true)
        {
            warnings.Add("The 'embeddingFonts' option is not supported by PDFSimpleExport (OpenSource edition). Font embedding is always enabled in this backend.");
        }

        if (pdfOptions?.Background.HasValue is true)
        {
            warnings.Add("The 'background' option is not supported by PDFSimpleExport (OpenSource edition). Backgrounds are always rendered.");
        }

        if (pdfOptions?.JpegCompression.HasValue is true)
        {
            warnings.Add("The 'jpegCompression' option is not supported by PDFSimpleExport (OpenSource edition). JPEG compression is always used for images.");
        }

        if (pdfOptions?.JpegQuality.HasValue is true && pdfOptions.JpegCompression is not true)
        {
            warnings.Add("The 'jpegQuality' option is applied; 'jpegCompression' is ignored (always on in OpenSource edition).");
        }

        if (metadata.ContainsEmbeddedWatermarkImage)
        {
            warnings.Add("The template embeds a watermark image. Consider replacing it with a smaller asset for smaller PDF file size.");
        }

        return warnings;
    }

    private static IReadOnlyCollection<DataTable> ParseDataTables(string? dataJson, TemplateBindingMetadata metadata)
    {
        var tables = metadata.DataSources.Values
            .Select(CreateDataTable)
            .ToDictionary(table => table.TableName, StringComparer.Ordinal);

        if (string.IsNullOrWhiteSpace(dataJson))
        {
            return tables.Values.ToArray();
        }

        using var document = JsonDocument.Parse(dataJson, JsonDocumentOptions);
        if (document.RootElement.ValueKind != JsonValueKind.Object)
        {
            throw new InvalidOperationException("The 'dataJson' argument must be a JSON object whose properties match report data source names.");
        }

        foreach (var property in document.RootElement.EnumerateObject())
        {
            if (!tables.TryGetValue(property.Name, out var table))
            {
                continue;
            }

            AddRows(table, property.Value, metadata.DataSources[property.Name]);
        }

        return tables.Values.ToArray();
    }

    private static IReadOnlyDictionary<string, object?> ParseParameters(string? parametersJson, TemplateBindingMetadata metadata)
    {
        var parameters = new Dictionary<string, object?>(StringComparer.Ordinal);

        if (string.IsNullOrWhiteSpace(parametersJson))
        {
            return parameters;
        }

        using var document = JsonDocument.Parse(parametersJson, JsonDocumentOptions);
        if (document.RootElement.ValueKind != JsonValueKind.Object)
        {
            throw new InvalidOperationException("The 'parametersJson' argument must be a JSON object whose properties match report parameter names.");
        }

        foreach (var property in document.RootElement.EnumerateObject())
        {
            if (!metadata.Parameters.TryGetValue(property.Name, out var targetType))
            {
                continue;
            }

            parameters[property.Name] = ConvertJsonValue(property.Value, targetType, $"parameter '{property.Name}'");
        }

        return parameters;
    }

    private static DataTable CreateDataTable(DataSourceSchema schema)
    {
        var table = new DataTable(schema.Name)
        {
            Locale = CultureInfo.InvariantCulture
        };

        foreach (var column in schema.Columns)
        {
            table.Columns.Add(new DataColumn(column.Name, column.Type)
            {
                AllowDBNull = true
            });
        }

        return table;
    }

    private static void AddRows(DataTable table, JsonElement value, DataSourceSchema schema)
    {
        switch (value.ValueKind)
        {
            case JsonValueKind.Array:
                foreach (var item in value.EnumerateArray())
                {
                    AddRow(table, item, schema);
                }
                break;

            case JsonValueKind.Object:
                AddRow(table, value, schema);
                break;

            case JsonValueKind.Null:
                break;

            default:
                throw new InvalidOperationException($"The data source '{schema.Name}' must be a JSON object, array of objects, or null.");
        }
    }

    private static void AddRow(DataTable table, JsonElement value, DataSourceSchema schema)
    {
        if (value.ValueKind != JsonValueKind.Object)
        {
            throw new InvalidOperationException($"Rows for data source '{schema.Name}' must be JSON objects.");
        }

        var row = table.NewRow();

        foreach (var column in schema.Columns)
        {
            if (value.TryGetProperty(column.Name, out var propertyValue))
            {
                row[column.Name] = ConvertJsonValue(propertyValue, column.Type, $"column '{schema.Name}.{column.Name}'") ?? DBNull.Value;
            }
            else
            {
                row[column.Name] = DBNull.Value;
            }
        }

        table.Rows.Add(row);
    }

    private static object? ConvertJsonValue(JsonElement value, Type targetType, string context)
    {
        if (value.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
        {
            return null;
        }

        var nonNullableType = Nullable.GetUnderlyingType(targetType) ?? targetType;

        try
        {
            if (nonNullableType == typeof(string))
            {
                return value.ValueKind == JsonValueKind.String ? value.GetString() : value.ToString();
            }

            if (nonNullableType == typeof(int))
            {
                return value.GetInt32();
            }

            if (nonNullableType == typeof(long))
            {
                return value.GetInt64();
            }

            if (nonNullableType == typeof(double))
            {
                return value.GetDouble();
            }

            if (nonNullableType == typeof(decimal))
            {
                return value.GetDecimal();
            }

            if (nonNullableType == typeof(bool))
            {
                if (value.ValueKind == JsonValueKind.True) return true;
                if (value.ValueKind == JsonValueKind.False) return false;
                return bool.Parse(value.ToString());
            }

            if (nonNullableType == typeof(DateTime))
            {
                return value.GetDateTime();
            }

            if (nonNullableType == typeof(Guid))
            {
                return value.GetGuid();
            }

            return value.ToString();
        }
        catch (Exception exception)
        {
            throw new InvalidOperationException($"Failed to convert {context} to {nonNullableType.Name}: {exception.Message}", exception);
        }
    }

    // ---- Template source resolution & loading ----

    private string ResolveTemplateSource(string? templatePath, string? templateXml)
    {
        var hasInlineXml = !string.IsNullOrWhiteSpace(templateXml);
        var hasPath = !string.IsNullOrWhiteSpace(templatePath);

        if (hasInlineXml == hasPath)
        {
            throw new InvalidOperationException("Provide exactly one of 'templatePath' or 'templateXml'.");
        }

        return hasInlineXml
            ? InlineTemplateLabel
            : _workspacePathResolver.ResolveInputFilePath(templatePath!, ".frx");
    }

    private static XDocument LoadTemplateDocument(string? templateXml, string templatePath)
    {
        if (!string.IsNullOrWhiteSpace(templateXml))
        {
            return XDocument.Parse(FrxTemplateInspector.NormalizeInlineXml(templateXml), LoadOptions.None);
        }

        return XDocument.Load(templatePath, LoadOptions.None);
    }

    private static void LoadReport(Report report, string? templateXml, string templatePath)
    {
        if (!string.IsNullOrWhiteSpace(templateXml))
        {
            using var stream = new MemoryStream(Encoding.UTF8.GetBytes(templateXml));
            report.Load(stream);
        }
        else
        {
            report.Load(templatePath);
        }
    }

    private static string NormalizeFormat(string format)
    {
        return string.IsNullOrWhiteSpace(format) ? "pdf" : format.Trim().ToLowerInvariant();
    }

    // ---- Template binding metadata (extracted from .frx XML) ----

    private sealed record TemplateBindingMetadata(
        Dictionary<string, DataSourceSchema> DataSources,
        Dictionary<string, Type> Parameters,
        bool ContainsEmbeddedWatermarkImage);

    private sealed record DataSourceSchema(string Name, List<ColumnSchema> Columns);

    private sealed record ColumnSchema(string Name, Type Type);

    private static TemplateBindingMetadata LoadTemplateBindingMetadata(XDocument document, string templatePath)
    {
        var root = document.Root ?? throw new InvalidOperationException($"Template '{templatePath}' has no root element.");

        var dataSources = new Dictionary<string, DataSourceSchema>(StringComparer.Ordinal);
        var parameters = new Dictionary<string, Type>(StringComparer.Ordinal);
        var containsWatermark = false;

        foreach (var element in root.Descendants())
        {
            var name = element.Attribute("Name")?.Value;
            if (string.IsNullOrWhiteSpace(name))
            {
                continue;
            }

            switch (element.Name.LocalName)
            {
                case "TableDataSource":
                case "DataBand":
                {
                    if (dataSources.ContainsKey(name)) break;

                    var columns = new List<ColumnSchema>();
                    foreach (var column in element.Elements("Column"))
                    {
                        var columnName = column.Attribute("Name")?.Value;
                        if (string.IsNullOrWhiteSpace(columnName)) continue;

                        var dataType = column.Attribute("DataType")?.Value ?? "System.String";
                        var type = Type.GetType(dataType) ?? typeof(string);
                        columns.Add(new ColumnSchema(columnName, type));
                    }

                    dataSources[name] = new DataSourceSchema(name, columns);
                    break;
                }
                case "Parameter":
                {
                    if (parameters.ContainsKey(name)) break;

                    var dataType = element.Attribute("DataType")?.Value ?? "System.String";
                    var type = Type.GetType(dataType) ?? typeof(string);
                    parameters[name] = type;
                    break;
                }
            }

            // Detect watermark images embedded in the template.
            if (!containsWatermark && element.Name.LocalName == "PictureObject")
            {
                var imageProperty = element.Attribute("Image")?.Value
                    ?? element.Attribute("ImageLocation")?.Value
                    ?? element.Element("Image")?.Value;
                if (!string.IsNullOrWhiteSpace(imageProperty))
                {
                    containsWatermark = true;
                }
            }
        }

        return new TemplateBindingMetadata(dataSources, parameters, containsWatermark);
    }
}
