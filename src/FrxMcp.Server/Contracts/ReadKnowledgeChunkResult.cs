namespace FrxMcp.Server.Contracts;

public sealed record ReadKnowledgeChunkResult(
    bool Success,
    long ChunkId,
    string SourcePath,
    string Title,
    string SourceKind,
    string? SectionTitle,
    string? HeadingPath,
    int ChunkIndex,
    string Content,
    IReadOnlyList<string> Errors,
    IReadOnlyList<string> Warnings);