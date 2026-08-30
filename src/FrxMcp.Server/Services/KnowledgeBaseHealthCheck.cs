using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace FrxMcp.Server.Services;

/// <summary>
/// Reports on the SQLite knowledge base for the <c>/health/ready</c> endpoint.
/// </summary>
/// <remarks>
/// The knowledge base is an optional subsystem: the four report tools work perfectly well without
/// it. So an unusable index is reported as <see cref="HealthStatus.Degraded"/> — visible in the
/// probe body, and still HTTP 200 — rather than <see cref="HealthStatus.Unhealthy"/>. Previously a
/// missing <c>docs/</c> folder (for example running the container without the workspace bind mount)
/// left the server permanently "not ready" even though every rendering tool was fine.
///
/// The probe queries the existing index only. It never scans the corpus or rebuilds, so polling it
/// every few seconds costs nothing.
/// </remarks>
public sealed class KnowledgeBaseHealthCheck : IHealthCheck
{
    private readonly IKnowledgeBaseService _knowledgeBaseService;

    public KnowledgeBaseHealthCheck(IKnowledgeBaseService knowledgeBaseService)
    {
        _knowledgeBaseService = knowledgeBaseService;
    }

    public async Task<HealthCheckResult> CheckHealthAsync(
        HealthCheckContext context,
        CancellationToken cancellationToken = default)
    {
        try
        {
            var status = await _knowledgeBaseService.GetStatusAsync(cancellationToken);

            if (!status.Available)
            {
                return HealthCheckResult.Degraded(
                    $"The FastReport knowledge base is unavailable; report tools are unaffected. {status.Detail}".TrimEnd(),
                    data: new Dictionary<string, object> { ["detail"] = status.Detail ?? string.Empty });
            }

            return HealthCheckResult.Healthy(
                "The FastReport knowledge base is ready.",
                data: new Dictionary<string, object>
                {
                    ["documentCount"] = status.DocumentCount,
                    ["chunkCount"] = status.ChunkCount
                });
        }
        catch (Exception exception)
        {
            return HealthCheckResult.Degraded("The FastReport knowledge base check threw; report tools are unaffected.", exception);
        }
    }
}
