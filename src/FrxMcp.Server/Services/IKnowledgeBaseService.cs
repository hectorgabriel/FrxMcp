using FrxMcp.Server.Contracts;

namespace FrxMcp.Server.Services;

public interface IKnowledgeBaseService
{
    Task<IndexKnowledgeBaseResult> IndexAsync(bool forceRebuild = false, CancellationToken cancellationToken = default);

    Task<ListKnowledgeDocumentsResult> ListDocumentsAsync(CancellationToken cancellationToken = default);

    Task<SearchKnowledgeBaseResult> SearchAsync(string query, int? maxResults = null, string? sourceKind = null, CancellationToken cancellationToken = default);

    Task<ReadKnowledgeChunkResult> ReadChunkAsync(long chunkId, CancellationToken cancellationToken = default);
}
