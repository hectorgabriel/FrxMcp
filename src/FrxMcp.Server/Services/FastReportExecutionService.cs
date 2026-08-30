using System.Collections;
using System.Data;
using System.Globalization;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;
using FastReport;
using FastReport.Data;
using FastReport.Export.PdfSimple;
using FastReport.Utils;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using FrxMcp.Server.Contracts;
using FrxMcp.Server.Options;

namespace FrxMcp.Server.Services;

public sealed class FastReportExecutionService : IReportExecutionService, IDisposable
{
    private const string InlineTemplateLabel = "(inline templateXml)";
    private const string EmptyPdfError = "FastReport completed without producing a non-empty output PDF. On non-Linux hosts this usually means the native rendering backend (System.Drawing / libgdiplus) is unavailable; run the server in the Docker (Linux) image.";

    private static readonly JsonDocumentOptions JsonDocumentOptions = new()
    {
        AllowTrailingCommas = true,
        CommentHandling = JsonCommentHandling.Skip
    };

    private readonly IFrxTemplateInspector _templateInspector;
    private readonly ILogger<FastReportExecutionService> _logger;
    private readonly IWorkspacePathResolver _workspacePathResolver;
    private readonly FastReportOptions _options;

    // Rendering is synchronous, CPU bound and rasterises every page, so concurrent renders are
    // capped rather than left to the thread pool.
    private readonly SemaphoreSlim _renderGate;

    public FastReportExecutionService(
        IWorkspacePathResolver workspacePathResolver,
        IFrxTemplateInspector templateInspector,
        ILogger<FastReportExecutionService> logger,
        IOptions<FastReportOptions>? options = null)
    {
        _workspacePathResolver = workspacePathResolver;
        _templateInspector = templateInspector;
        _logger = logger;
        _options = options?.Value ?? new FastReportOptions();
        _renderGate = new SemaphoreSlim(Math.Max(1, _options.MaxConcurrentRenders));
    }

    public void Dispose() => _renderGate.Dispose();

    private TimeSpan RenderTimeout => _options.RenderTimeoutSeconds > 0
        ? TimeSpan.FromSeconds(_options.RenderTimeoutSeconds)
        : Timeout.InfiniteTimeSpan;

    public async Task<ValidateTemplateResult> ValidateAsync(ValidateTemplateRequest request, CancellationToken cancellationToken = default)
    {
        var errors = new List<string>();
        var warnings = new List<string>();
        var hasInlineXml = !string.IsNullOrWhiteSpace(request.TemplateXml);
        string resolvedTemplatePath;

        try
        {
            resolvedTemplatePath = ResolveTemplateSource(request.TemplatePath, request.TemplateXml);
        }
        catch (Exception exception)
        {
            _logger.LogWarning(exception, "Validation failed before inspection for template '{TemplatePath}'.", request.TemplatePath);
            return Invalid(request.TemplatePath ?? InlineTemplateLabel, [exception.Message], []);
        }

        var inspection = hasInlineXml
            ? await _templateInspector.InspectAsync(null, request.TemplateXml)
            : await _templateInspector.InspectAsync(resolvedTemplatePath);
        if (!inspection.Success)
        {
            errors.AddRange(inspection.Errors);
        }

        XDocument document;

        try
        {
            document = LoadTemplateDocument(request.TemplateXml, resolvedTemplatePath);
        }
        catch (Exception exception)
        {
            _logger.LogWarning(exception, "Validation failed while reading template XML for '{TemplatePath}'.", resolvedTemplatePath);
            errors.Add(exception.Message);
            return Invalid(resolvedTemplatePath, errors, warnings);
        }

        // Validation only parses and loads — it never calls Prepare, so no template script runs and
        // there is nothing to rate-limit. Loading a large template still costs something, so honour
        // cancellation before paying for it.
        cancellationToken.ThrowIfCancellationRequested();

        // The binding schema is read back off the loaded report rather than the raw XML, so the
        // column types and data source kinds are whatever FastReport itself resolved.
        using var report = new Report();

        try
        {
            LoadReport(report, request.TemplateXml, resolvedTemplatePath);
        }
        catch (Exception exception)
        {
            _logger.LogWarning(exception, "FastReport failed to load template '{TemplatePath}'.", resolvedTemplatePath);
            errors.Add($"FastReport failed to load template '{resolvedTemplatePath}': {DescribeException(exception)}");
            return Invalid(resolvedTemplatePath, errors, warnings);
        }

        var metadata = BuildBindingMetadata(report, document);

        try
        {
            warnings.AddRange(ParseDataSources(request.DataJson, metadata).Warnings);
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

        return new ValidateTemplateResult(
            Success: errors.Count == 0,
            Valid: errors.Count == 0,
            RuntimeAvailable: true,
            ValidationMode: "runtime-bindable",
            TemplatePath: resolvedTemplatePath,
            Errors: errors,
            Warnings: warnings);

        static ValidateTemplateResult Invalid(string templatePath, IReadOnlyList<string> errors, IReadOnlyList<string> warnings) =>
            new(false, false, true, "runtime-bindable", templatePath, errors, warnings);
    }

    public async Task<RenderPreviewResult> RenderPreviewAsync(RenderPreviewRequest request, CancellationToken cancellationToken = default)
    {
        var result = await ExecutePdfExportAsync(
            request.TemplatePath, request.TemplateXml, request.OutputPath, request.Format,
            request.DataJson, request.ParametersJson, request.PdfOptions, cancellationToken);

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

    public Task<ExportReportResult> ExportReportAsync(ExportReportRequest request, CancellationToken cancellationToken = default)
    {
        return ExecutePdfExportAsync(
            request.TemplatePath, request.TemplateXml, request.OutputPath, request.Format,
            request.DataJson, request.ParametersJson, request.PdfOptions, cancellationToken);
    }

    /// <summary>
    /// Wraps a render in the resource controls: a concurrency gate, a wall-clock timeout, and the
    /// caller's own cancellation token. A template drives the work — expressions, embedded script
    /// and unbounded data bands — so an unbounded render is caller-controlled resource consumption.
    /// </summary>
    private async Task<ExportReportResult> ExecutePdfExportAsync(
        string? templatePath,
        string? templateXml,
        string? outputPath,
        string format,
        string? dataJson,
        string? parametersJson,
        PdfExportOptions? pdfOptions,
        CancellationToken cancellationToken)
    {
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        budget.CancelAfter(RenderTimeout);

        var acquired = false;

        try
        {
            await _renderGate.WaitAsync(budget.Token);
            acquired = true;

            // Task.Run keeps the synchronous parts (Load, Export) off the request thread;
            // Prepare is awaited through FastReport's own cancellable overload inside.
            return await Task.Run(() => ExecutePdfExportCore(
                templatePath, templateXml, outputPath, format, dataJson, parametersJson, pdfOptions, budget.Token), budget.Token);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            _logger.LogWarning("Rendering '{TemplatePath}' exceeded the {Timeout}s budget and was cancelled.",
                templatePath ?? InlineTemplateLabel, _options.RenderTimeoutSeconds);

            return new ExportReportResult(
                Success: false,
                ProducedArtifact: false,
                RuntimeAvailable: true,
                TemplatePath: templatePath ?? InlineTemplateLabel,
                OutputPath: outputPath,
                Format: NormalizeFormat(format),
                Errors: [$"Rendering exceeded the {_options.RenderTimeoutSeconds}s budget and was cancelled. "
                    + "Simplify the template or raise FastReport:RenderTimeoutSeconds."],
                Warnings: []);
        }
        finally
        {
            if (acquired)
            {
                _renderGate.Release();
            }
        }
    }

    private ExportReportResult ExecutePdfExportCore(
        string? templatePath,
        string? templateXml,
        string? outputPath,
        string format,
        string? dataJson,
        string? parametersJson,
        PdfExportOptions? pdfOptions,
        CancellationToken cancellationToken)
    {
        var normalizedFormat = NormalizeFormat(format);
        string resolvedTemplatePath;
        string? resolvedOutputPath = null;

        try
        {
            resolvedTemplatePath = ResolveTemplateSource(templatePath, templateXml);

            if (!string.IsNullOrWhiteSpace(outputPath))
            {
                resolvedOutputPath = _workspacePathResolver.ResolveOutputFilePath(outputPath, ".pdf");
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
            var document = LoadTemplateDocument(templateXml, resolvedTemplatePath);

            using var report = new Report();
            LoadReport(report, templateXml, resolvedTemplatePath);

            var metadata = BuildBindingMetadata(report, document);
            var boundData = ParseDataSources(dataJson, metadata);
            var parameters = ParseParameters(parametersJson, metadata);
            var warnings = BuildPdfExportWarnings(metadata, pdfOptions).Concat(boundData.Warnings).ToArray();

            BindDataSources(report, boundData.DataSources);
            BindParameters(report, parameters);

            // PrepareAsync is the only cancellable step; template logic runs here.
            if (!report.PrepareAsync(cancellationToken).GetAwaiter().GetResult())
            {
                return new ExportReportResult(false, false, true, resolvedTemplatePath, resolvedOutputPath, normalizedFormat, ["FastReport did not prepare the report successfully."], warnings);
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
                    return new ExportReportResult(false, false, true, resolvedTemplatePath, resolvedOutputPath, normalizedFormat, [DescribeEmptyPdf(report)], warnings);
                }
            }
            else
            {
                using var buffer = new MemoryStream();
                report.Export(export, buffer);

                if (buffer.Length == 0)
                {
                    return new ExportReportResult(false, false, true, resolvedTemplatePath, resolvedOutputPath, normalizedFormat, [DescribeEmptyPdf(report)], warnings);
                }

                // Base64 inflates the payload by a third on top of the buffered PDF, and the whole
                // thing has to fit in the client's context. Past the cap, insist on a file.
                if (_options.MaxInlineResponseBytes > 0 && buffer.Length > _options.MaxInlineResponseBytes)
                {
                    return new ExportReportResult(
                        Success: false,
                        ProducedArtifact: false,
                        RuntimeAvailable: true,
                        TemplatePath: resolvedTemplatePath,
                        OutputPath: resolvedOutputPath,
                        Format: normalizedFormat,
                        Errors: [$"The rendered PDF is {buffer.Length:N0} bytes, over the "
                            + $"{_options.MaxInlineResponseBytes:N0} byte limit for an inline response. "
                            + "Supply 'outputPath' to write it to the workspace instead, or lower 'imageDpi'."],
                        Warnings: warnings);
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

    /// <summary>
    /// <c>Prepare()</c> can report success while producing no pages at all, which then exports as a
    /// zero-byte PDF. The usual cause is that every page's <c>VisibleExpression</c> evaluated false,
    /// so say that outright instead of blaming the host platform.
    /// </summary>
    private static string DescribeEmptyPdf(Report report)
    {
        if (report.PreparedPages.Count == 0 && report.Pages.Count > 0)
        {
            return $"FastReport prepared 0 of {report.Pages.Count} page(s), so the exported PDF is empty. "
                + "This usually means every page's VisibleExpression evaluated to false — check those conditions "
                + "(and the data/parameters they depend on), or remove VisibleExpression from the page elements.";
        }

        return EmptyPdfError;
    }

    /// <summary>
    /// Turns an engine exception into something a caller can act on. Script security rejections are
    /// the awkward case: FastReport reports a stop-list hit as a bare <c>CompilerException: Error</c>
    /// with no indication of what was disallowed, so the constraint is spelled out here.
    /// </summary>
    private string DescribeException(Exception exception)
    {
        var described = DescribeExceptionCore(exception);

        if (_options.EnableScriptSecurity && IsCompilerException(exception))
        {
            described += " " + ScriptSecurityHint;
        }

        return described;
    }

    private const string ScriptSecurityHint =
        "The template's embedded script failed to compile while script security was enabled "
        + "(FastReport:EnableScriptSecurity). That sandbox stubs out System.IO and System.Reflection, "
        + "and rejects any script containing 'typeof', 'GetType', 'GetTypes' or 'Assembly' — a stop-list "
        + "hit is reported by FastReport only as 'Error'. Rework the script to avoid those, or set "
        + "FastReport:EnableScriptSecurity to false if every template this server renders is trusted.";

    private static bool IsCompilerException(Exception exception) =>
        exception is CompilerException || exception.GetBaseException() is CompilerException;

    private static string DescribeExceptionCore(Exception exception)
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

    private static void BindDataSources(Report report, IReadOnlyCollection<BoundDataSource> dataSources)
    {
        report.Dictionary.ClearRegisteredData();

        foreach (var dataSource in dataSources)
        {
            if (dataSource.BusinessObjectRows is not null)
            {
                // A BusinessObjectDataSource resolves each column through a CLR property on the
                // item type, so it has to be fed an IEnumerable of real objects. Registering a
                // DataTable under the same name instead creates a *separate* system data source
                // that the template's bands and expressions never look at.
                report.RegisterData((IEnumerable)dataSource.BusinessObjectRows, dataSource.Name);
            }
            else if (dataSource.Table is not null)
            {
                report.RegisterData(dataSource.Table, dataSource.Name);
            }

            if (report.GetDataSource(dataSource.Name) is { } registered)
            {
                registered.Enabled = true;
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

    // ---- Payload parsing ----

    /// <summary>
    /// Turns the caller's <c>dataJson</c> into something each template data source can actually
    /// consume: an <c>IList</c> of emitted row objects for a <c>BusinessObjectDataSource</c>, a
    /// <see cref="DataTable"/> for everything else. Table sources are always materialised (even
    /// with no payload) so <c>[Table.Field]</c> expressions still resolve to empty.
    /// </summary>
    private static BoundData ParseDataSources(string? dataJson, TemplateBindingMetadata metadata)
    {
        var warnings = new List<string>();
        var tables = metadata.DataSources
            .Where(schema => !schema.IsBusinessObject)
            .ToDictionary(schema => schema.Name, CreateDataTable, StringComparer.Ordinal);

        if (string.IsNullOrWhiteSpace(dataJson))
        {
            return new BoundData([.. tables.Select(entry => new BoundDataSource(entry.Key, entry.Value, null))], warnings);
        }

        using var document = JsonDocument.Parse(dataJson, JsonDocumentOptions);
        if (document.RootElement.ValueKind != JsonValueKind.Object)
        {
            throw new InvalidOperationException("The 'dataJson' argument must be a JSON object whose properties match report data source names.");
        }

        var businessObjects = new List<BoundDataSource>();
        var unknown = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);

        foreach (var property in document.RootElement.EnumerateObject())
        {
            if (!metadata.DataSourceLookup.TryGetValue(property.Name, out var schema))
            {
                unknown.Add(property.Name);
                continue;
            }

            if (!seen.Add(schema.Name))
            {
                warnings.Add($"The data source '{schema.Name}' was supplied more than once (matched by both name and alias); only the first payload was used.");
                continue;
            }

            if (schema.IsBusinessObject)
            {
                businessObjects.Add(new BoundDataSource(schema.Name, null, BuildBusinessObjectRows(schema, property.Value, warnings)));
            }
            else
            {
                AddRows(tables[schema.Name], property.Value, schema, warnings);
            }
        }

        // Silently dropping an unmatched key is how a typo'd payload used to render a blank
        // report while validate_template still reported success, so it is an error now.
        if (unknown.Count > 0)
        {
            throw new InvalidOperationException(
                $"The 'dataJson' argument contains data source(s) that the template does not define: {Quote(unknown)}. "
                + $"{DescribeKnown("data source", metadata.DataSources.Select(schema => schema.Name))}");
        }

        return new BoundData([.. tables.Select(entry => new BoundDataSource(entry.Key, entry.Value, null)), .. businessObjects], warnings);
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

        var unknown = new List<string>();

        foreach (var property in document.RootElement.EnumerateObject())
        {
            if (!metadata.Parameters.TryGetValue(property.Name, out var targetType))
            {
                unknown.Add(property.Name);
                continue;
            }

            parameters[property.Name] = ConvertJsonValue(property.Value, targetType, $"parameter '{property.Name}'");
        }

        if (unknown.Count > 0)
        {
            throw new InvalidOperationException(
                $"The 'parametersJson' argument contains parameter(s) that the template does not define: {Quote(unknown)}. "
                + $"{DescribeKnown("parameter", metadata.Parameters.Keys)}");
        }

        return parameters;
    }

    private static string Quote(IEnumerable<string> names) =>
        string.Join(", ", names.Select(name => $"'{name}'"));

    private static string DescribeKnown(string noun, IEnumerable<string> names)
    {
        var known = names.Distinct(StringComparer.Ordinal).OrderBy(name => name, StringComparer.Ordinal).ToArray();
        return known.Length == 0
            ? $"The template defines no {noun}s."
            : $"The template defines these {noun}s: {Quote(known)}.";
    }

    private static IList BuildBusinessObjectRows(DataSourceSchema schema, JsonElement value, List<string> warnings)
    {
        var rowType = BusinessObjectRowTypeFactory.CreateRowType(
            schema.Name,
            [.. schema.Columns.Select(column => (column.Name, column.Type))]);
        var rows = BusinessObjectRowTypeFactory.CreateRowList(rowType);
        var setters = schema.Columns.ToDictionary(
            column => column.Name,
            column => rowType.GetProperty(column.Name)!,
            StringComparer.Ordinal);
        var unknownColumns = new HashSet<string>(StringComparer.Ordinal);

        switch (value.ValueKind)
        {
            case JsonValueKind.Array:
                foreach (var item in value.EnumerateArray())
                {
                    rows.Add(BuildBusinessObjectRow(rowType, setters, schema, item, unknownColumns));
                }
                break;

            // A single object is accepted as a one-row source; report headers routinely bind a
            // "document header" data source that only ever has one row.
            case JsonValueKind.Object:
                rows.Add(BuildBusinessObjectRow(rowType, setters, schema, value, unknownColumns));
                break;

            case JsonValueKind.Null:
                break;

            default:
                throw new InvalidOperationException($"The data source '{schema.Name}' must be a JSON object, array of objects, or null.");
        }

        WarnAboutUnknownColumns(schema, unknownColumns, warnings);
        return rows;
    }

    private static object BuildBusinessObjectRow(
        Type rowType,
        IReadOnlyDictionary<string, PropertyInfo> setters,
        DataSourceSchema schema,
        JsonElement value,
        HashSet<string> unknownColumns)
    {
        if (value.ValueKind != JsonValueKind.Object)
        {
            throw new InvalidOperationException($"Rows for data source '{schema.Name}' must be JSON objects.");
        }

        var row = Activator.CreateInstance(rowType)!;

        foreach (var property in value.EnumerateObject())
        {
            if (!setters.TryGetValue(property.Name, out var setter))
            {
                unknownColumns.Add(property.Name);
                continue;
            }

            var columnType = schema.Columns.First(column => column.Name == property.Name).Type;
            setter.SetValue(row, ConvertJsonValue(property.Value, columnType, $"column '{schema.Name}.{property.Name}'"));
        }

        return row;
    }

    private static void WarnAboutUnknownColumns(DataSourceSchema schema, HashSet<string> unknownColumns, List<string> warnings)
    {
        if (unknownColumns.Count == 0)
        {
            return;
        }

        warnings.Add(
            $"The data source '{schema.Name}' received field(s) the template does not define: "
            + $"{Quote(unknownColumns.OrderBy(name => name, StringComparer.Ordinal))}. They were ignored. "
            + $"Defined columns: {Quote(schema.Columns.Select(column => column.Name))}.");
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

    private static void AddRows(DataTable table, JsonElement value, DataSourceSchema schema, List<string> warnings)
    {
        var unknownColumns = new HashSet<string>(StringComparer.Ordinal);

        switch (value.ValueKind)
        {
            case JsonValueKind.Array:
                foreach (var item in value.EnumerateArray())
                {
                    AddRow(table, item, schema, unknownColumns);
                }
                break;

            case JsonValueKind.Object:
                AddRow(table, value, schema, unknownColumns);
                break;

            case JsonValueKind.Null:
                break;

            default:
                throw new InvalidOperationException($"The data source '{schema.Name}' must be a JSON object, array of objects, or null.");
        }

        WarnAboutUnknownColumns(schema, unknownColumns, warnings);
    }

    private static void AddRow(DataTable table, JsonElement value, DataSourceSchema schema, HashSet<string> unknownColumns)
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

        foreach (var property in value.EnumerateObject())
        {
            if (!table.Columns.Contains(property.Name))
            {
                unknownColumns.Add(property.Name);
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
                return value.ValueKind == JsonValueKind.String ? int.Parse(value.GetString()!, CultureInfo.InvariantCulture) : value.GetInt32();
            }

            if (nonNullableType == typeof(long))
            {
                return value.ValueKind == JsonValueKind.String ? long.Parse(value.GetString()!, CultureInfo.InvariantCulture) : value.GetInt64();
            }

            if (nonNullableType == typeof(double))
            {
                return value.ValueKind == JsonValueKind.String ? double.Parse(value.GetString()!, CultureInfo.InvariantCulture) : value.GetDouble();
            }

            if (nonNullableType == typeof(decimal))
            {
                return value.ValueKind == JsonValueKind.String ? decimal.Parse(value.GetString()!, CultureInfo.InvariantCulture) : value.GetDecimal();
            }

            if (nonNullableType == typeof(float))
            {
                return value.ValueKind == JsonValueKind.String ? float.Parse(value.GetString()!, CultureInfo.InvariantCulture) : value.GetSingle();
            }

            if (nonNullableType == typeof(bool))
            {
                if (value.ValueKind == JsonValueKind.True) return true;
                if (value.ValueKind == JsonValueKind.False) return false;
                return bool.Parse(value.ToString());
            }

            if (nonNullableType == typeof(DateTime))
            {
                return value.ValueKind == JsonValueKind.String ? value.GetDateTime() : DateTime.Parse(value.ToString(), CultureInfo.InvariantCulture);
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
            // A leading U+FEFF is a legitimate byte-order mark once encoded, so unlike the
            // XDocument.Parse path this does not need NormalizeInlineXml.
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

    // ---- Template binding metadata ----

    private sealed record TemplateBindingMetadata(
        IReadOnlyList<DataSourceSchema> DataSources,
        IReadOnlyDictionary<string, DataSourceSchema> DataSourceLookup,
        IReadOnlyDictionary<string, Type> Parameters,
        bool ContainsEmbeddedWatermarkImage);

    private sealed record DataSourceSchema(string Name, bool IsBusinessObject, IReadOnlyList<ColumnSchema> Columns);

    private sealed record ColumnSchema(string Name, Type Type);

    private sealed record BoundData(IReadOnlyList<BoundDataSource> DataSources, IReadOnlyList<string> Warnings);

    private sealed record BoundDataSource(string Name, DataTable? Table, IList? BusinessObjectRows);

    /// <summary>
    /// Reads the binding schema off the <em>loaded report</em> rather than the raw <c>.frx</c> XML.
    /// FastReport has already resolved every data source kind and column CLR type by this point, so
    /// there is no second, drifting interpretation of the template — the previous XML walk missed
    /// <c>BusinessObjectDataSource</c> entirely and mistook <c>DataBand</c> elements for data sources.
    /// Only the watermark hint still comes from the XML, since it is a serialisation detail.
    /// </summary>
    private static TemplateBindingMetadata BuildBindingMetadata(Report report, XDocument document)
    {
        var dataSources = new List<DataSourceSchema>();
        var lookup = new Dictionary<string, DataSourceSchema>(StringComparer.Ordinal);

        foreach (var item in report.Dictionary.AllObjects)
        {
            if (item is not DataSourceBase dataSource || string.IsNullOrWhiteSpace(dataSource.Name))
            {
                continue;
            }

            if (lookup.ContainsKey(dataSource.Name))
            {
                continue;
            }

            var columns = dataSource.Columns
                .Cast<Column>()
                .Where(column => !string.IsNullOrWhiteSpace(column.Name))
                .Select(column => new ColumnSchema(column.Name, column.DataType ?? typeof(string)))
                .ToArray();

            var schema = new DataSourceSchema(dataSource.Name, dataSource is BusinessObjectDataSource, columns);
            dataSources.Add(schema);
            lookup[dataSource.Name] = schema;

            // The designer allows an alias that differs from the name; accept either as a payload key.
            if (!string.IsNullOrWhiteSpace(dataSource.Alias))
            {
                lookup.TryAdd(dataSource.Alias, schema);
            }
        }

        var parameters = new Dictionary<string, Type>(StringComparer.Ordinal);
        CollectParameters(report.Parameters, parameters);

        return new TemplateBindingMetadata(dataSources, lookup, parameters, ContainsEmbeddedWatermarkImage(document));
    }

    private static void CollectParameters(ParameterCollection source, Dictionary<string, Type> parameters)
    {
        foreach (Parameter parameter in source)
        {
            if (!string.IsNullOrWhiteSpace(parameter.Name))
            {
                parameters.TryAdd(parameter.Name, parameter.DataType ?? typeof(string));
            }

            CollectParameters(parameter.Parameters, parameters);
        }
    }

    private static bool ContainsEmbeddedWatermarkImage(XDocument document)
    {
        var root = document.Root;
        if (root is null)
        {
            return false;
        }

        return root.Descendants()
            .Where(element => element.Name.LocalName == "PictureObject")
            .Any(element =>
            {
                var image = element.Attribute("Image")?.Value
                    ?? element.Attribute("ImageLocation")?.Value
                    ?? element.Element("Image")?.Value;
                return !string.IsNullOrWhiteSpace(image);
            });
    }
}
