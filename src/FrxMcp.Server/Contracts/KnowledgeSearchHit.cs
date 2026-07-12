namespace FrxMcp.Server.Contracts;

public sealed record KnowledgeSearchHit(
    long ChunkId,
    string SourcePath,
    string Title,
    string SourceKind,
    string? SectionTitle,
    string Excerpt,
    double Rank);