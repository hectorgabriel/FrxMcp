using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using FrxMcp.Server.Options;
using FrxMcp.Server.Services;

namespace FrxMcp.Server.Tests;

public class KnowledgeBaseServiceTests
{
    [Fact]
    public async Task SearchAsync_AutoIndexesMarkdownAndPdfDocuments()
    {
        var workspaceRoot = Directory.CreateTempSubdirectory("frx-mcp-knowledge-tests-").FullName;
        CreateKnowledgeDocsWorkspace(workspaceRoot);

        var service = CreateService(workspaceRoot);

        var markdownSearch = await service.SearchAsync("DataBand picture object parameter", sourceKind: "markdown");
        var markdownDiagnostic = BuildDiagnostic(markdownSearch.Errors, markdownSearch.Warnings);

        Assert.True(markdownSearch.Success, markdownDiagnostic);
        Assert.Contains(markdownSearch.Hits, hit => hit.SourcePath == "docs/Manual.md");
        Assert.True(File.Exists(Path.Combine(workspaceRoot, "artifacts", "knowledge", "fastreport-docs.db")));

        var listResult = await service.ListDocumentsAsync();
        var listDiagnostic = BuildDiagnostic(listResult.Errors, listResult.Warnings);

        Assert.True(listResult.Success, listDiagnostic);

        var markdownDoc = Assert.Single(listResult.Documents.Where(document => document.SourcePath == "docs/Manual.md"));
        var pdfDoc = Assert.Single(listResult.Documents.Where(document => document.SourcePath == "docs/FRNetUserManual-en.pdf"));

        Assert.Equal("markdown", markdownDoc.SourceKind);
        Assert.True(markdownDoc.ChunkCount > 0);
        Assert.Equal("pdf", pdfDoc.SourceKind);
        Assert.True(pdfDoc.ChunkCount > 0);

        var pdfSearch = await service.SearchAsync("Fundamentals", sourceKind: "pdf");
        var pdfDiagnostic = BuildDiagnostic(pdfSearch.Errors, pdfSearch.Warnings);

        Assert.True(pdfSearch.Success, pdfDiagnostic);
        Assert.Contains(pdfSearch.Hits, hit => hit.SourcePath == "docs/FRNetUserManual-en.pdf");

        var pdfChunk = await service.ReadChunkAsync(pdfSearch.Hits[0].ChunkId);
        var chunkDiagnostic = BuildDiagnostic(pdfChunk.Errors, pdfChunk.Warnings);

        Assert.True(pdfChunk.Success, chunkDiagnostic);
        Assert.Equal("pdf", pdfChunk.SourceKind);
        Assert.False(string.IsNullOrWhiteSpace(pdfChunk.Content));
    }

    [Fact]
    public async Task SearchAsync_FallsBackToPartialMatchesWhenStrictMatchReturnsNoHits()
    {
        var workspaceRoot = Directory.CreateTempSubdirectory("frx-mcp-knowledge-tests-").FullName;
        CreateKnowledgeDocsWorkspace(workspaceRoot);

        var service = CreateService(workspaceRoot);

        var search = await service.SearchAsync("DataBand Fundamentals", maxResults: 10);
        var diagnostic = BuildDiagnostic(search.Errors, search.Warnings);

        Assert.True(search.Success, diagnostic);
        Assert.NotEmpty(search.Hits);
        Assert.Contains(search.Hits, hit => hit.SourcePath == "docs/Manual.md");
        Assert.Contains(search.Hits, hit => hit.SourcePath == "docs/FRNetUserManual-en.pdf");
        Assert.Contains(search.Warnings, warning => warning.Contains("partial matches", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task SearchAsync_HandlesPunctuationOnlyQueryWithoutSqlError()
    {
        var workspaceRoot = Directory.CreateTempSubdirectory("frx-mcp-knowledge-tests-").FullName;
        CreateKnowledgeDocsWorkspace(workspaceRoot);

        var service = CreateService(workspaceRoot);

        // A query with FTS5 special characters and no word tokens must not raise a syntax error.
        var search = await service.SearchAsync("\"(* :", maxResults: 5);

        Assert.True(search.Success, BuildDiagnostic(search.Errors, search.Warnings));
        Assert.Empty(search.Errors);
    }

    [Theory]
    // FTS5 treats bare AND/OR/NOT/NEAR as operators, so an ordinary query containing one of those
    // words used to come back as "fts5: syntax error" instead of results.
    [InlineData("fonts AND images")]
    [InlineData("NOT found")]
    [InlineData("bands OR parameters")]
    [InlineData("NEAR the page")]
    public async Task SearchAsync_WithFtsOperatorWordsInTheQuery_DoesNotError(string query)
    {
        var workspaceRoot = Directory.CreateTempSubdirectory("frx-mcp-fts-keyword-tests-").FullName;
        CreateKnowledgeDocsWorkspace(workspaceRoot);

        var search = await CreateService(workspaceRoot).SearchAsync(query);

        Assert.True(search.Success, BuildDiagnostic(search.Errors, search.Warnings));
        Assert.Empty(search.Errors);
    }

    [Fact]
    public async Task SearchAsync_ClampsMaxResultsToTheConfiguredCeiling()
    {
        var workspaceRoot = Directory.CreateTempSubdirectory("frx-mcp-clamp-tests-").FullName;
        CreateKnowledgeDocsWorkspace(workspaceRoot);

        var service = CreateService(workspaceRoot, options => options.MaxSearchResults = 3);

        var search = await service.SearchAsync("report", maxResults: int.MaxValue);

        Assert.True(search.Success, BuildDiagnostic(search.Errors, search.Warnings));
        Assert.True(search.Hits.Count <= 3, $"Expected at most 3 hits, got {search.Hits.Count}.");
        Assert.Contains(search.Warnings, warning => warning.Contains("reduced", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task GetStatusAsync_ReportsUnavailableBeforeIndexingAndAvailableAfter()
    {
        var workspaceRoot = Directory.CreateTempSubdirectory("frx-mcp-status-tests-").FullName;
        CreateKnowledgeDocsWorkspace(workspaceRoot);

        var service = CreateService(workspaceRoot);

        var before = await service.GetStatusAsync();
        Assert.False(before.Available);
        Assert.NotNull(before.Detail);

        await service.IndexAsync();

        var after = await service.GetStatusAsync();
        Assert.True(after.Available, after.Detail);
        Assert.True(after.DocumentCount > 0);
        Assert.True(after.ChunkCount > 0);
    }

    [Fact]
    public async Task GetStatusAsync_WithMissingDocsFolder_ReportsUnavailableInsteadOfThrowing()
    {
        // The container-without-bind-mount case: no docs/ at all. This must not throw, because the
        // readiness probe calls it and the report tools are unaffected by a missing corpus.
        var workspaceRoot = Directory.CreateTempSubdirectory("frx-mcp-nodocs-tests-").FullName;

        var status = await CreateService(workspaceRoot).GetStatusAsync();

        Assert.False(status.Available);
        Assert.Equal(0, status.DocumentCount);
    }

    [Fact]
    public async Task SearchAsync_DoesNotRescanTheCorpusWithinTheAutoIndexInterval()
    {
        var workspaceRoot = Directory.CreateTempSubdirectory("frx-mcp-ttl-tests-").FullName;
        CreateKnowledgeDocsWorkspace(workspaceRoot);

        var service = CreateService(workspaceRoot, options => options.AutoIndexIntervalSeconds = 300);
        await service.SearchAsync("DataBand");

        File.WriteAllText(Path.Combine(workspaceRoot, "docs", "Added.md"), "# Added\nA freshly added zebra document.\n");

        var cached = await service.SearchAsync("zebra");
        Assert.DoesNotContain(cached.Hits, hit => hit.SourcePath == "docs/Added.md");

        // An explicit index always re-scans, so the new document is picked up on demand.
        await service.IndexAsync();

        var rescanned = await service.SearchAsync("zebra");
        Assert.Contains(rescanned.Hits, hit => hit.SourcePath == "docs/Added.md");
    }

    [Fact]
    public async Task SearchAsync_WithIntervalDisabled_PicksUpCorpusChangesImmediately()
    {
        var workspaceRoot = Directory.CreateTempSubdirectory("frx-mcp-nottl-tests-").FullName;
        CreateKnowledgeDocsWorkspace(workspaceRoot);

        var service = CreateService(workspaceRoot, options => options.AutoIndexIntervalSeconds = 0);
        await service.SearchAsync("DataBand");

        File.WriteAllText(Path.Combine(workspaceRoot, "docs", "Added.md"), "# Added\nA freshly added zebra document.\n");

        var search = await service.SearchAsync("zebra");

        Assert.Contains(search.Hits, hit => hit.SourcePath == "docs/Added.md");
    }

    private static SqliteKnowledgeBaseService CreateService(string workspaceRoot, Action<KnowledgeBaseOptions>? configure = null)
    {
        var options = new KnowledgeBaseOptions
        {
            DocsPath = "docs",
            DatabasePath = "artifacts/knowledge/fastreport-docs.db",
            ChunkSize = 400,
            ChunkOverlap = 60,
            DefaultSearchResults = 5
        };
        configure?.Invoke(options);

        return new SqliteKnowledgeBaseService(
            TestResolver.Create(workspaceRoot),
            Microsoft.Extensions.Options.Options.Create(options),
            NullLogger<SqliteKnowledgeBaseService>.Instance);
    }

    private static void CreateKnowledgeDocsWorkspace(string workspaceRoot)
    {
        var docsDirectory = Path.Combine(workspaceRoot, "docs");
        Directory.CreateDirectory(docsDirectory);

        File.WriteAllText(Path.Combine(docsDirectory, "Manual.md"), """
# FastReport Layout Guide

## Data Bands
Use a DataBand to repeat rows for every record in a collection.
Each row can include a picture object when the report needs a logo or image from the payload.
Report parameter values can be used for titles, filters, and labels.

## Parameters
Use clear parameter names so the agent can bind values predictably.
""");

        // Generated rather than copied out of the repository's docs/ folder: that file is not in
        // source control, so every test in this class failed on a fresh clone.
        File.WriteAllBytes(Path.Combine(docsDirectory, "FRNetUserManual-en.pdf"), MinimalPdf.Create([
            "FastReport Fundamentals",
            "This chapter covers the Fundamentals of report design.",
            "It explains bands, the report page, and how the engine prepares output.",
        ]));
    }

    private static string BuildDiagnostic(IReadOnlyList<string> errors, IReadOnlyList<string> warnings)
    {
        return string.Join(Environment.NewLine, errors.Concat(warnings));
    }
}