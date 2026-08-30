using System.Text.Json;
using Microsoft.Extensions.Logging;
using FrxMcp.Server.Contracts;

namespace FrxMcp.Server.Services;

public sealed class PlaceholderReportExecutionService : IReportExecutionService
{
    private readonly IFrxTemplateInspector _templateInspector;
    private readonly ILogger<PlaceholderReportExecutionService> _logger;
    private readonly IWorkspacePathResolver _workspacePathResolver;

    public PlaceholderReportExecutionService(
        IWorkspacePathResolver workspacePathResolver,
        IFrxTemplateInspector templateInspector,
        ILogger<PlaceholderReportExecutionService> logger)
    {
        _workspacePathResolver = workspacePathResolver;
        _templateInspector = templateInspector;
        _logger = logger;
    }

    public async Task<ValidateTemplateResult> ValidateAsync(ValidateTemplateRequest request, CancellationToken cancellationToken = default)
    {
        var warnings = new List<string>();
        var errors = new List<string>();
        var hasInlineXml = !string.IsNullOrWhiteSpace(request.TemplateXml);
        string resolvedTemplatePath;

        try
        {
            if (hasInlineXml == !string.IsNullOrWhiteSpace(request.TemplatePath))
            {
                throw new InvalidOperationException("Provide exactly one of 'templatePath' or 'templateXml'.");
            }

            resolvedTemplatePath = hasInlineXml
                ? FrxTemplateInspector.InlineTemplateLabel
                : _workspacePathResolver.ResolveInputFilePath(request.TemplatePath!, ".frx");
        }
        catch (Exception exception)
        {
            _logger.LogWarning(exception, "Validation failed before inspection for template '{TemplatePath}'.", request.TemplatePath);
            return new ValidateTemplateResult(false, false, false, "structural-only", request.TemplatePath ?? FrxTemplateInspector.InlineTemplateLabel, [exception.Message], []);
        }

        var inspection = hasInlineXml
            ? await _templateInspector.InspectAsync(null, request.TemplateXml)
            : await _templateInspector.InspectAsync(resolvedTemplatePath);
        if (!inspection.Success)
        {
            errors.AddRange(inspection.Errors);
        }

        errors.AddRange(ValidateJsonPayload("dataJson", request.DataJson));
        errors.AddRange(ValidateJsonPayload("parametersJson", request.ParametersJson));

        warnings.Add("FastReport runtime integration is not configured yet; validation currently checks template readability and JSON payload structure only.");

        return new ValidateTemplateResult(
            Success: errors.Count == 0,
            Valid: errors.Count == 0,
            RuntimeAvailable: false,
            ValidationMode: "structural-only",
            TemplatePath: resolvedTemplatePath,
            Errors: errors,
            Warnings: warnings);
    }

    public Task<RenderPreviewResult> RenderPreviewAsync(RenderPreviewRequest request, CancellationToken cancellationToken = default)
    {
        return Task.FromResult(BuildRuntimeUnavailableRenderResult(request.TemplatePath, request.TemplateXml, request.OutputPath, request.Format, request.DataJson, request.ParametersJson));
    }

    public Task<ExportReportResult> ExportReportAsync(ExportReportRequest request, CancellationToken cancellationToken = default)
    {
        return Task.FromResult(BuildRuntimeUnavailableExportResult(request.TemplatePath, request.TemplateXml, request.OutputPath, request.Format, request.DataJson, request.ParametersJson));
    }

    private RenderPreviewResult BuildRuntimeUnavailableRenderResult(
        string? templatePath,
        string? templateXml,
        string? outputPath,
        string format,
        string? dataJson,
        string? parametersJson)
    {
        var displayPath = !string.IsNullOrWhiteSpace(templateXml) ? FrxTemplateInspector.InlineTemplateLabel : templatePath ?? FrxTemplateInspector.InlineTemplateLabel;

        return new RenderPreviewResult(
            Success: false,
            ProducedArtifact: false,
            RuntimeAvailable: false,
            TemplatePath: displayPath,
            OutputPath: outputPath,
            Format: format,
            Errors: ["FastReport runtime is not available. Set 'FastReport:UseRuntime' to true and ensure the FastReport.OpenSource NuGet packages are restored."],
            Warnings: ["FastReport runtime integration is not configured; rendering is unavailable."],
            ContentBase64: null);
    }

    private ExportReportResult BuildRuntimeUnavailableExportResult(
        string? templatePath,
        string? templateXml,
        string? outputPath,
        string format,
        string? dataJson,
        string? parametersJson)
    {
        var displayPath = !string.IsNullOrWhiteSpace(templateXml) ? FrxTemplateInspector.InlineTemplateLabel : templatePath ?? FrxTemplateInspector.InlineTemplateLabel;

        return new ExportReportResult(
            Success: false,
            ProducedArtifact: false,
            RuntimeAvailable: false,
            TemplatePath: displayPath,
            OutputPath: outputPath,
            Format: format,
            Errors: ["FastReport runtime is not available. Set 'FastReport:UseRuntime' to true and ensure the FastReport.OpenSource NuGet packages are restored."],
            Warnings: []);
    }

    private static List<string> ValidateJsonPayload(string name, string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return [];
        }

        try
        {
            using var document = JsonDocument.Parse(json);
            return [];
        }
        catch (JsonException exception)
        {
            return [$"The '{name}' argument is not valid JSON: {exception.Message}"];
        }
    }
}
