using Microsoft.Extensions.Logging.Abstractions;
using FrxMcp.Server.Contracts;
using FrxMcp.Server.Options;
using FrxMcp.Server.Services;

namespace FrxMcp.Server.Tests;

/// <summary>
/// A render is driven by a caller-supplied template, so its cost is caller-controlled: expressions,
/// embedded script and unbounded data bands all run during Prepare, and every page is rasterised.
/// </summary>
public class FastReportResourceLimitTests
{
    [FastReportRuntimeFact]
    public async Task ExportReportAsync_WhenInlinePdfExceedsTheCap_FailsWithGuidance()
    {
        var workspaceRoot = Directory.CreateTempSubdirectory("frx-mcp-size-cap-tests-").FullName;
        var templatePath = CreateTemplate(workspaceRoot);
        var service = CreateService(workspaceRoot, new FastReportOptions { MaxInlineResponseBytes = 1024 });

        var result = await service.ExportReportAsync(new ExportReportRequest(
            TemplatePath: Path.GetRelativePath(workspaceRoot, templatePath),
            OutputPath: null,
            Format: "pdf",
            DataJson: null,
            ParametersJson: null));

        Assert.False(result.Success);
        Assert.Null(result.ContentBase64);
        var error = Assert.Single(result.Errors);
        Assert.Contains("inline response", error);
        Assert.Contains("outputPath", error);
    }

    [FastReportRuntimeFact]
    public async Task ExportReportAsync_UnderTheCap_StillReturnsInlinePdf()
    {
        var workspaceRoot = Directory.CreateTempSubdirectory("frx-mcp-size-ok-tests-").FullName;
        var templatePath = CreateTemplate(workspaceRoot);
        var service = CreateService(workspaceRoot, new FastReportOptions());

        var result = await service.ExportReportAsync(new ExportReportRequest(
            TemplatePath: Path.GetRelativePath(workspaceRoot, templatePath),
            OutputPath: null,
            Format: "pdf",
            DataJson: null,
            ParametersJson: null));

        Assert.True(result.Success, string.Join(Environment.NewLine, result.Errors));
        Assert.NotNull(result.ContentBase64);
    }

    [FastReportRuntimeFact]
    public async Task ExportReportAsync_WithAlreadyCancelledToken_DoesNotRender()
    {
        var workspaceRoot = Directory.CreateTempSubdirectory("frx-mcp-cancel-tests-").FullName;
        var templatePath = CreateTemplate(workspaceRoot);
        var service = CreateService(workspaceRoot, new FastReportOptions());

        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => service.ExportReportAsync(
            new ExportReportRequest(
                TemplatePath: Path.GetRelativePath(workspaceRoot, templatePath),
                OutputPath: null,
                Format: "pdf",
                DataJson: null,
                ParametersJson: null),
            cancelled.Token));
    }

    [FastReportRuntimeFact]
    public async Task ExportReportAsync_SerialisedByTheConcurrencyGate_StillCompletesEveryRequest()
    {
        // Guards the gate's release path: a leaked permit would hang the later renders.
        var workspaceRoot = Directory.CreateTempSubdirectory("frx-mcp-gate-tests-").FullName;
        var templatePath = CreateTemplate(workspaceRoot);
        var relativePath = Path.GetRelativePath(workspaceRoot, templatePath);
        var service = CreateService(workspaceRoot, new FastReportOptions { MaxConcurrentRenders = 1 });

        var renders = Enumerable.Range(0, 4).Select(_ => service.ExportReportAsync(new ExportReportRequest(
            TemplatePath: relativePath,
            OutputPath: null,
            Format: "pdf",
            DataJson: null,
            ParametersJson: null)));

        var results = await Task.WhenAll(renders);

        Assert.All(results, result => Assert.True(result.Success, string.Join(Environment.NewLine, result.Errors)));
    }

    private static FastReportExecutionService CreateService(string workspaceRoot, FastReportOptions options)
    {
        var resolver = TestResolver.Create(workspaceRoot);
        return new FastReportExecutionService(
            resolver,
            new FrxTemplateInspector(resolver, NullLogger<FrxTemplateInspector>.Instance),
            NullLogger<FastReportExecutionService>.Instance,
            Microsoft.Extensions.Options.Options.Create(options));
    }

    private static string CreateTemplate(string workspaceRoot)
    {
        var destinationPath = Path.Combine(workspaceRoot, "templates", "simple.frx");
        Directory.CreateDirectory(Path.GetDirectoryName(destinationPath)!);
        File.WriteAllText(destinationPath, """
<?xml version="1.0" encoding="utf-8"?>
<Report ScriptLanguage="CSharp" ReportInfo.Name="simple">
  <ReportPage Name="Page1" PaperWidth="210" PaperHeight="297">
    <ReportTitleBand Name="ReportTitle1" Width="718.2" Height="28.35">
      <TextObject Name="Text1" Left="0" Top="0" Width="300" Height="18.9" Text="Resource limits" Font="Arial, 10pt"/>
    </ReportTitleBand>
  </ReportPage>
</Report>
""");
        return destinationPath;
    }
}
