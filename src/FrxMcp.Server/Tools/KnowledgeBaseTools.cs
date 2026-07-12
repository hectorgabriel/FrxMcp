using ModelContextProtocol.Server;
using FrxMcp.Server.Contracts;
using FrxMcp.Server.Services;
using System.ComponentModel;

namespace FrxMcp.Server.Tools;

[McpServerToolType]
public sealed class KnowledgeBaseTools
{
    private readonly IKnowledgeBaseService _knowledgeBaseService;

    public KnowledgeBaseTools(IKnowledgeBaseService knowledgeBaseService)
    {
        _knowledgeBaseService = knowledgeBaseService;
    }

    [McpServerTool(Name = "index_fastreport_docs"), Description("Build or refresh the local SQLite FastReport knowledge base from the workspace docs folder.")]
    public Task<IndexKnowledgeBaseResult> IndexFastReportDocs(
        [Description("When true, forces a rebuild even when the docs folder signature has not changed.")]
        bool forceRebuild = false)
    {
        return _knowledgeBaseService.IndexAsync(forceRebuild);
    }

    [McpServerTool(Name = "list_fastreport_docs"), Description("List the documentation files currently indexed into the FastReport knowledge base.")]
    public Task<ListKnowledgeDocumentsResult> ListFastReportDocs()
    {
        return _knowledgeBaseService.ListDocumentsAsync();
    }

    [McpServerTool(Name = "search_fastreport_docs"), Description("Search the SQLite-backed FastReport knowledge base and return the most relevant chunks for report-building tasks.")]
    public Task<SearchKnowledgeBaseResult> SearchFastReportDocs(
        [Description("Natural-language or keyword query to search inside the indexed FastReport documentation.")]
        string query,
        [Description("Maximum number of results to return.")]
        int maxResults = 5,
        [Description("Optional source filter: markdown or pdf.")]
        string? sourceKind = null)
    {
        return _knowledgeBaseService.SearchAsync(query, maxResults, sourceKind);
    }

    [McpServerTool(Name = "read_fastreport_doc_chunk"), Description("Read the full documentation chunk previously returned by search_fastreport_docs.")]
    public Task<ReadKnowledgeChunkResult> ReadFastReportDocChunk(
        [Description("Chunk identifier returned by search_fastreport_docs.")]
        long chunkId)
    {
        return _knowledgeBaseService.ReadChunkAsync(chunkId);
    }
}