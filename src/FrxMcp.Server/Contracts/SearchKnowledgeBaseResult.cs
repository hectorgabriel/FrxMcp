namespace FrxMcp.Server.Contracts;

public sealed record SearchKnowledgeBaseResult(
    bool Success,
    string Query,
    IReadOnlyList<KnowledgeSearchHit> Hits,
    IReadOnlyList<string> Errors,
    IReadOnlyList<string> Warnings);