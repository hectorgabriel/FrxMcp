using ModelContextProtocol.Server;
using FrxMcp.Server.Contracts;
using FrxMcp.Server.Services;
using System.ComponentModel;

namespace FrxMcp.Server.Tools;

[McpServerToolType]
public sealed class ReportTools
{
    private readonly IReportExecutionService _reportExecutionService;
    private readonly IFrxTemplateInspector _templateInspector;

    public ReportTools(IFrxTemplateInspector templateInspector, IReportExecutionService reportExecutionService)
    {
        _templateInspector = templateInspector;
        _reportExecutionService = reportExecutionService;
    }

    [McpServerTool(Name = "inspect_template"), Description("Inspect a FastReport .frx template and return page, band, object, and data source metadata. Provide the template as a workspace path or as inline XML.")]
    public Task<InspectTemplateResult> InspectTemplate(
        [Description("Path to the .frx file. Relative paths are resolved from the server workspace root. Provide exactly one of 'templatePath' or 'templateXml'.")]
        string? templatePath = null,
        [Description("Full .frx report definition XML supplied inline instead of a workspace path.")]
        string? templateXml = null)
    {
        return _templateInspector.InspectAsync(templatePath, templateXml);
    }

    [McpServerTool(Name = "validate_template"), Description("Validate a FastReport template request, including runtime-ready JSON binding checks when the FastReport engine is available. Provide the template as a workspace path or as inline XML.")]
    public Task<ValidateTemplateResult> ValidateTemplate(
        [Description("Path to the .frx file. Provide exactly one of 'templatePath' or 'templateXml'.")]
        string? templatePath = null,
        [Description("Optional JSON string containing the data payload to bind at runtime.")]
        string? dataJson = null,
        [Description("Optional JSON string containing report parameters.")]
        string? parametersJson = null,
        [Description("Full .frx report definition XML supplied inline instead of a workspace path.")]
        string? templateXml = null,
        CancellationToken cancellationToken = default)
    {
        return _reportExecutionService.ValidateAsync(new ValidateTemplateRequest(templatePath, dataJson, parametersJson, templateXml), cancellationToken);
    }

    [McpServerTool(Name = "render_preview"), Description("Render a preview artifact for a FastReport template. Only PDF output is supported; optional PDF size tuning is available. Provide the template as a workspace path or as inline XML; omit 'outputPath' to receive the PDF base64-encoded in 'contentBase64'.")]
    public Task<RenderPreviewResult> RenderPreview(
        [Description("Path to the .frx file. Provide exactly one of 'templatePath' or 'templateXml'.")]
        string? templatePath = null,
        [Description("Output file path for the preview artifact. When omitted, the PDF is returned base64-encoded in 'contentBase64' instead of being written to the workspace.")]
        string? outputPath = null,
        [Description("Output format. Only 'pdf' is currently supported.")]
        string format = "pdf",
        [Description("Optional JSON string containing the data payload to bind at runtime.")]
        string? dataJson = null,
        [Description("Optional JSON string containing report parameters.")]
        string? parametersJson = null,
        [Description("Optional PDF export tuning. Supported by the OpenSource backend: jpegQuality (1-100) and imageDpi (96-1200). The properties embeddingFonts, background, imagesOriginalResolution, and jpegCompression are accepted for compatibility but ignored (each returns a warning).")]
        PdfExportOptions? pdfOptions = null,
        [Description("Full .frx report definition XML supplied inline instead of a workspace path. Note: templates can embed C# script that runs during rendering.")]
        string? templateXml = null,
        CancellationToken cancellationToken = default)
    {
        return _reportExecutionService.RenderPreviewAsync(
            new RenderPreviewRequest(templatePath, outputPath, format, dataJson, parametersJson, pdfOptions, templateXml),
            cancellationToken);
    }

    [McpServerTool(Name = "export_report"), Description("Export a FastReport template to a file. Only PDF output is supported; optional PDF size tuning is available. Provide the template as a workspace path or as inline XML; omit 'outputPath' to receive the PDF base64-encoded in 'contentBase64'.")]
    public Task<ExportReportResult> ExportReport(
        [Description("Path to the .frx file. Provide exactly one of 'templatePath' or 'templateXml'.")]
        string? templatePath = null,
        [Description("Output file path for the exported artifact. When omitted, the PDF is returned base64-encoded in 'contentBase64' instead of being written to the workspace.")]
        string? outputPath = null,
        [Description("Output format. Only 'pdf' is currently supported.")]
        string format = "pdf",
        [Description("Optional JSON string containing the data payload to bind at runtime.")]
        string? dataJson = null,
        [Description("Optional JSON string containing report parameters.")]
        string? parametersJson = null,
        [Description("Optional PDF export tuning. Supported by the OpenSource backend: jpegQuality (1-100) and imageDpi (96-1200). The properties embeddingFonts, background, imagesOriginalResolution, and jpegCompression are accepted for compatibility but ignored (each returns a warning).")]
        PdfExportOptions? pdfOptions = null,
        [Description("Full .frx report definition XML supplied inline instead of a workspace path. Note: templates can embed C# script that runs during rendering.")]
        string? templateXml = null,
        CancellationToken cancellationToken = default)
    {
        return _reportExecutionService.ExportReportAsync(
            new ExportReportRequest(templatePath, outputPath, format, dataJson, parametersJson, pdfOptions, templateXml),
            cancellationToken);
    }
}