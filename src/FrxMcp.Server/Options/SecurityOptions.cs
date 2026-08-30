namespace FrxMcp.Server.Options;

public sealed class SecurityOptions
{
    public const string SectionName = "Security";

    /// <summary>
    /// Optional shared secret. When set (via configuration or the <c>MCP_API_KEY</c>
    /// environment variable), every request to the <c>/mcp</c> endpoint must present it as
    /// <c>Authorization: Bearer &lt;key&gt;</c>. When left empty the endpoint is unauthenticated
    /// and must be isolated to a trusted network — the server logs a warning at startup in that case.
    /// Health endpoints (<c>/health/*</c>) are always reachable without the key so container probes work.
    /// </summary>
    public string? ApiKey { get; set; }

    /// <summary>
    /// Workspace-relative directories that <c>render_preview</c> and <c>export_report</c> may write
    /// into. Rendering is the only part of this server that creates files, and without a boundary a
    /// caller could point <c>outputPath</c> at <c>appsettings.json</c>, a source file, or
    /// <c>.git/</c> and overwrite it with PDF bytes. Set to an empty list to allow the whole
    /// workspace (not recommended).
    /// </summary>
    public IList<string> OutputDirectories { get; set; } = ["artifacts"];

    /// <summary>
    /// Extra browser origins permitted to call <c>/mcp</c>. Loopback origins are always allowed, and
    /// a request with no <c>Origin</c> header (every non-browser MCP client) is unaffected. The MCP
    /// specification requires servers to validate this header: without it a page in the user's
    /// browser can reach a locally bound server through DNS rebinding.
    /// </summary>
    public IList<string> AllowedOrigins { get; set; } = [];
}
