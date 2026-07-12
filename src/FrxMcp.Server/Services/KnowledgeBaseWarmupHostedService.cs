using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using FrxMcp.Server.Options;

namespace FrxMcp.Server.Services;

public sealed class KnowledgeBaseWarmupHostedService : IHostedService
{
    private readonly IKnowledgeBaseService _knowledgeBaseService;
    private readonly KnowledgeBaseOptions _options;
    private readonly ILogger<KnowledgeBaseWarmupHostedService> _logger;

    public KnowledgeBaseWarmupHostedService(
        IKnowledgeBaseService knowledgeBaseService,
        IOptions<KnowledgeBaseOptions> options,
        ILogger<KnowledgeBaseWarmupHostedService> logger)
    {
        _knowledgeBaseService = knowledgeBaseService;
        _options = options.Value;
        _logger = logger;
    }

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        if (!_options.WarmupOnStartup)
        {
            _logger.LogDebug("Skipping FastReport knowledge base startup warmup because it is disabled.");
            return;
        }

        _logger.LogInformation("Warming up the FastReport knowledge base at startup.");

        var result = await _knowledgeBaseService.IndexAsync(false, cancellationToken);

        if (!result.Success)
        {
            _logger.LogError("FastReport knowledge base startup warmup failed: {Errors}", string.Join(" | ", result.Errors));
            return;
        }

        if (result.Warnings.Count > 0)
        {
            _logger.LogWarning("FastReport knowledge base startup warmup completed with warnings: {Warnings}", string.Join(" | ", result.Warnings));
        }

        _logger.LogInformation(
            "FastReport knowledge base startup warmup completed. DatabasePath={DatabasePath} Documents={DocumentCount} Chunks={ChunkCount} Rebuilt={Rebuilt}",
            result.DatabasePath,
            result.DocumentCount,
            result.ChunkCount,
            result.Rebuilt);
    }

    public Task StopAsync(CancellationToken cancellationToken)
    {
        return Task.CompletedTask;
    }
}