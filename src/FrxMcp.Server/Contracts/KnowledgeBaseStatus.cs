namespace FrxMcp.Server.Contracts;

/// <summary>
/// A cheap snapshot of the knowledge base for health reporting: it queries the existing database
/// and never scans the docs folder or rebuilds the index.
/// </summary>
public sealed record KnowledgeBaseStatus(
    bool Available,
    int DocumentCount,
    int ChunkCount,
    string? Detail);
