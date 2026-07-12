namespace FrxMcp.Server.Contracts;

public sealed record KnowledgeDocumentInfo(
    string SourcePath,
    string Title,
    string SourceKind,
    int ChunkCount);