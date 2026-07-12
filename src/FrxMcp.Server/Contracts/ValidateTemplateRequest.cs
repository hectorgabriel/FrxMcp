namespace FrxMcp.Server.Contracts;

public sealed record ValidateTemplateRequest(
    string? TemplatePath,
    string? DataJson,
    string? ParametersJson,
    string? TemplateXml = null);
