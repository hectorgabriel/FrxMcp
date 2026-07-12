using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace FrxMcp.Server.Services;

/// <summary>
/// Readiness check that confirms the SQLite knowledge base can be opened and queried.
/// Used by the <c>/health/ready</c> endpoint for container readiness probes.
/// </summary>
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
            var result = await _knowledgeBaseService.ListDocumentsAsync(cancellationToken);

            if (!result.Success)
            {
                return HealthCheckResult.Unhealthy(
                    "The FastReport knowledge base is not queryable.",
                    data: new Dictionary<string, object> { ["errors"] = result.Errors });
            }

            return HealthCheckResult.Healthy(
                "The FastReport knowledge base is ready.",
                data: new Dictionary<string, object> { ["documentCount"] = result.Documents.Count });
        }
        catch (Exception exception)
        {
            return HealthCheckResult.Unhealthy("The FastReport knowledge base check threw.", exception);
        }
    }
}
