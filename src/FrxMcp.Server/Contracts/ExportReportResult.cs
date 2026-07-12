namespace FrxMcp.Server.Contracts;

public sealed record ExportReportResult(
    bool Success,
    bool ProducedArtifact,
    bool RuntimeAvailable,
    string TemplatePath,
    string? OutputPath,
    string Format,
    IReadOnlyList<string> Errors,
    IReadOnlyList<string> Warnings,
    string? ContentBase64 = null);
