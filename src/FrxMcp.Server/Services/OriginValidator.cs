namespace FrxMcp.Server.Services;

/// <summary>
/// Decides whether a browser <c>Origin</c> may call the MCP endpoint.
/// </summary>
/// <remarks>
/// The MCP specification requires local HTTP servers to validate <c>Origin</c>. Without it, a page
/// the user visits can script requests at <c>http://127.0.0.1:3001/mcp</c> — the port binding does
/// not help, because the browser is already inside the trust boundary. Absence of CORS response
/// headers blocks the *reply* from being read, but a request that renders a template has already
/// had its effect by then, so the request itself must be refused.
///
/// Requests with no <c>Origin</c> header — every non-browser MCP client — are unaffected.
/// </remarks>
public sealed class OriginValidator
{
    private static readonly string[] LoopbackHosts = ["localhost", "127.0.0.1", "[::1]", "::1"];

    private readonly HashSet<string> _allowed;

    public OriginValidator(IEnumerable<string> allowedOrigins)
    {
        _allowed = new HashSet<string>(
            allowedOrigins.Where(origin => !string.IsNullOrWhiteSpace(origin)).Select(origin => origin.Trim().TrimEnd('/')),
            StringComparer.OrdinalIgnoreCase);
    }

    public bool IsAllowed(string? origin)
    {
        // No Origin means the caller is not a browser; nothing to defend against here.
        if (string.IsNullOrWhiteSpace(origin))
        {
            return true;
        }

        var candidate = origin.Trim().TrimEnd('/');

        if (_allowed.Contains(candidate))
        {
            return true;
        }

        // "null" is what a sandboxed iframe or a file:// page sends. Never trust it.
        if (!Uri.TryCreate(candidate, UriKind.Absolute, out var uri))
        {
            return false;
        }

        return uri.IsLoopback || LoopbackHosts.Contains(uri.Host, StringComparer.OrdinalIgnoreCase);
    }
}
