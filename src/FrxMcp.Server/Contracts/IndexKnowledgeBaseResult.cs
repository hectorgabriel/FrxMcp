namespace FrxMcp.Server.Contracts;

public sealed record IndexKnowledgeBaseResult(
    bool Success,
    bool Rebuilt,
    string DatabasePath,
    int DocumentCount,
    int ChunkCount,
    IReadOnlyList<string> Errors,
    IReadOnlyList<string> Warnings);