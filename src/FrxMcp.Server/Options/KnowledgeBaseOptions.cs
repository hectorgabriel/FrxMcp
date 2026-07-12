namespace FrxMcp.Server.Options;

public sealed class KnowledgeBaseOptions
{
    public const string SectionName = "KnowledgeBase";

    public bool WarmupOnStartup { get; set; } = true;

    public string DocsPath { get; set; } = "docs";

    public string DatabasePath { get; set; } = "artifacts/knowledge/fastreport-docs.db";

    public int ChunkSize { get; set; } = 1800;

    public int ChunkOverlap { get; set; } = 200;

    public int DefaultSearchResults { get; set; } = 5;
}
