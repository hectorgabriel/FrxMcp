using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using FrxMcp.Server.Contracts;
using FrxMcp.Server.Options;
using FrxMcp.Server.Services;

namespace FrxMcp.Server.Tests;

public class KnowledgeBaseWarmupHostedServiceTests
{
    [Fact]
    public async Task StartAsync_WarmsUpKnowledgeBaseWhenEnabled()
    {
        var knowledgeBaseService = new RecordingKnowledgeBaseService();
        var service = CreateService(knowledgeBaseService, warmupOnStartup: true);

        await service.StartAsync(CancellationToken.None);

        Assert.True(knowledgeBaseService.IndexCalled);
        Assert.False(knowledgeBaseService.LastForceRebuild);
    }

    [Fact]
    public async Task StartAsync_SkipsWarmupWhenDisabled()
    {
        var knowledgeBaseService = new RecordingKnowledgeBaseService();
        var service = CreateService(knowledgeBaseService, warmupOnStartup: false);

        await service.StartAsync(CancellationToken.None);

        Assert.False(knowledgeBaseService.IndexCalled);
    }

    private static KnowledgeBaseWarmupHostedService CreateService(IKnowledgeBaseService knowledgeBaseService, bool warmupOnStartup)
    {
        return new KnowledgeBaseWarmupHostedService(
            knowledgeBaseService,
            Microsoft.Extensions.Options.Options.Create(new KnowledgeBaseOptions { WarmupOnStartup = warmupOnStartup }),
            NullLogger<KnowledgeBaseWarmupHostedService>.Instance);
    }

    private sealed class RecordingKnowledgeBaseService : IKnowledgeBaseService
    {
        public bool IndexCalled { get; private set; }

        public bool LastForceRebuild { get; private set; }

        public Task<IndexKnowledgeBaseResult> IndexAsync(bool forceRebuild = false, CancellationToken cancellationToken = default)
        {
            IndexCalled = true;
            LastForceRebuild = forceRebuild;

            return Task.FromResult(new IndexKnowledgeBaseResult(
                true,
                false,
                "artifacts/knowledge/fastreport-docs.db",
                2,
                8,
                Array.Empty<string>(),
                Array.Empty<string>()));
        }

        public Task<ListKnowledgeDocumentsResult> ListDocumentsAsync(CancellationToken cancellationToken = default)
        {
            throw new NotSupportedException();
        }

        public Task<SearchKnowledgeBaseResult> SearchAsync(string query, int? maxResults = null, string? sourceKind = null, CancellationToken cancellationToken = default)
        {
            throw new NotSupportedException();
        }

        public Task<ReadKnowledgeChunkResult> ReadChunkAsync(long chunkId, CancellationToken cancellationToken = default)
        {
            throw new NotSupportedException();
        }

        public Task<KnowledgeBaseStatus> GetStatusAsync(CancellationToken cancellationToken = default)
        {
            throw new NotSupportedException();
        }
    }
}