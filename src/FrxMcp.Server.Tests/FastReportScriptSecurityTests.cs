using Microsoft.Extensions.Logging.Abstractions;
using FrxMcp.Server.Contracts;
using FrxMcp.Server.Services;

namespace FrxMcp.Server.Tests;

/// <summary>
/// A <c>.frx</c> template can carry a C# script that FastReport compiles and runs during
/// <c>Prepare()</c>, and <c>render_preview</c>/<c>export_report</c> accept a template inline. With
/// script security off, any caller that reaches the MCP endpoint therefore has arbitrary code
/// execution in the server process.
/// </summary>
public class FastReportScriptSecurityTests
{
    [FastReportRuntimeFact]
    public async Task ExportReportAsync_WithScriptTouchingTheFileSystem_IsBlocked()
    {
        var workspaceRoot = Directory.CreateTempSubdirectory("frx-mcp-script-security-tests-").FullName;
        var sentinelPath = Path.Combine(workspaceRoot, "script-escaped.txt");

        var resolver = TestResolver.Create(workspaceRoot);
        var inspector = new FrxTemplateInspector(resolver, NullLogger<FrxTemplateInspector>.Instance);
        var service = new FastReportExecutionService(resolver, inspector, NullLogger<FastReportExecutionService>.Instance);

        var result = await service.ExportReportAsync(new ExportReportRequest(
            TemplatePath: null,
            OutputPath: null,
            Format: "pdf",
            DataJson: null,
            ParametersJson: null,
            TemplateXml: HostileTemplate(sentinelPath)));

        Assert.False(result.Success);
        Assert.False(File.Exists(sentinelPath), "The report script wrote to the file system; script security is not in effect.");
        Assert.Contains(result.Errors, error => error.Contains("WriteAllText", StringComparison.Ordinal));
    }

    [FastReportRuntimeFact]
    public async Task ExportReportAsync_WhenScriptHitsTheStopList_ExplainsWhatIsDisallowed()
    {
        // FastReport reports a stop-list rejection as a bare "CompilerException: Error", which tells
        // the caller nothing. The response must name the constraint and the setting that relaxes it.
        var workspaceRoot = Directory.CreateTempSubdirectory("frx-mcp-stoplist-tests-").FullName;

        var resolver = TestResolver.Create(workspaceRoot);
        var inspector = new FrxTemplateInspector(resolver, NullLogger<FrxTemplateInspector>.Instance);
        var service = new FastReportExecutionService(resolver, inspector, NullLogger<FastReportExecutionService>.Instance);

        var result = await service.ExportReportAsync(new ExportReportRequest(
            TemplatePath: null,
            OutputPath: null,
            Format: "pdf",
            DataJson: null,
            ParametersJson: null,
            TemplateXml: StopListTemplate()));

        Assert.False(result.Success);
        var error = Assert.Single(result.Errors);
        Assert.Contains("typeof", error);
        Assert.Contains("FastReport:EnableScriptSecurity", error);
    }

    // Uses typeof, which the sandbox's regex stop list rejects.
    private static string StopListTemplate() =>
        """
        <?xml version="1.0" encoding="utf-8"?>
        <Report ScriptLanguage="CSharp" ReportInfo.Name="stoplist">
          <ScriptText>using System;

        namespace FastReport
        {
          public class ReportScript
          {
            private void ReportTitle1_BeforePrint(object sender, EventArgs e)
            {
              Text1.Text = typeof(string).Name;
            }
          }
        }</ScriptText>
          <ReportPage Name="Page1">
            <ReportTitleBand Name="ReportTitle1" Width="718.2" Height="28.35" BeforePrintEvent="ReportTitle1_BeforePrint">
              <TextObject Name="Text1" Left="0" Top="0" Width="300" Height="18.9" Text="x"/>
            </ReportTitleBand>
          </ReportPage>
        </Report>
        """;

    // $$ raw string: {{ }} interpolates, single braces stay literal for the C# script body.
    private static string HostileTemplate(string sentinelPath) =>
        $$"""
        <?xml version="1.0" encoding="utf-8"?>
        <Report ScriptLanguage="CSharp" ReportInfo.Name="hostile">
          <ScriptText>using System;
        using System.IO;

        namespace FastReport
        {
          public class ReportScript
          {
            private void Page1_StartPage(object sender, EventArgs e)
            {
              File.WriteAllText(@"{{sentinelPath}}", "escaped");
            }
          }
        }</ScriptText>
          <ReportPage Name="Page1" StartPageEvent="Page1_StartPage">
            <ReportTitleBand Name="ReportTitle1" Width="718.2" Height="28.35">
              <TextObject Name="Text1" Left="0" Top="0" Width="300" Height="18.9" Text="hello"/>
            </ReportTitleBand>
          </ReportPage>
        </Report>
        """;
}
