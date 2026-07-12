namespace FrxMcp.Server.Contracts;

public sealed record ExportReportRequest(
    string? TemplatePath,
    string? OutputPath,
    string Format,
    string? DataJson,
    string? ParametersJson,
    PdfExportOptions? PdfOptions = null,
    string? TemplateXml = null);
