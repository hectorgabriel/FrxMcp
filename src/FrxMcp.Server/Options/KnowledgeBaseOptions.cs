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

    /// <summary>
    /// Upper bound on <c>maxResults</c> for a single search. Without a ceiling a caller can ask for
    /// the entire corpus in one response.
    /// </summary>
    public int MaxSearchResults { get; set; } = 50;

    /// <summary>
    /// How long a freshness check is trusted before a read operation re-scans the docs folder.
    /// Every search, list and read used to walk the corpus recursively and stat every file just to
    /// confirm nothing had changed, which also made the readiness probe do it on each poll.
    /// Set to 0 to check on every call; <c>index_fastreport_docs</c> always re-scans regardless.
    /// </summary>
    public int AutoIndexIntervalSeconds { get; set; } = 30;
}
