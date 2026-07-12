namespace FrxMcp.Server.Contracts;

public sealed record ListKnowledgeDocumentsResult(
    bool Success,
    string DatabasePath,
    IReadOnlyList<KnowledgeDocumentInfo> Documents,
    IReadOnlyList<string> Errors,
    IReadOnlyList<string> Warnings);