namespace FrxMcp.Server.Contracts;

public sealed record ValidateTemplateResult(
    bool Success,
    bool Valid,
    bool RuntimeAvailable,
    string ValidationMode,
    string TemplatePath,
    IReadOnlyList<string> Errors,
    IReadOnlyList<string> Warnings);