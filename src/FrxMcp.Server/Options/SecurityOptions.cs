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
}
