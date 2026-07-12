namespace FrxMcp.Server.Contracts;

public sealed record InspectTemplateResult(
    bool Success,
    string TemplatePath,
    string? ReportName,
    int PageCount,
    IReadOnlyList<string> Pages,
    IReadOnlyList<string> Bands,
    IReadOnlyList<string> Objects,
    IReadOnlyList<string> DataSources,
    IReadOnlyList<string> Errors,
    IReadOnlyList<string> Warnings);