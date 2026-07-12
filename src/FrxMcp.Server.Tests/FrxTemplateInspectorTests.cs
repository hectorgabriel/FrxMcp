using Microsoft.Extensions.Logging.Abstractions;
using FrxMcp.Server.Services;

namespace FrxMcp.Server.Tests;

public class FrxTemplateInspectorTests
{
    [Fact]
    public async Task InspectAsync_ExtractsPagesBandsObjectsAndDataSources()
    {
        var workspaceRoot = Directory.CreateTempSubdirectory("frx-mcp-tests-").FullName;
        var templatePath = Path.Combine(workspaceRoot, "samples", "invoice.frx");
        Directory.CreateDirectory(Path.GetDirectoryName(templatePath)!);
        File.WriteAllText(templatePath, """
<Report Name="InvoiceReport">
  <Dictionary>
    <TableDataSource Name="Products" Alias="ProductsAlias" />
  </Dictionary>
  <ReportPage Name="Page1">
    <ReportTitleBand Name="TitleBand">
      <TextObject Name="TitleText" Text="Invoice" />
    </ReportTitleBand>
    <DataBand Name="Data1">
      <TextObject Name="ProductName" Text="[Products.Name]" />
    </DataBand>
  </ReportPage>
</Report>
""");

        var inspector = new FrxTemplateInspector(
            new WorkspacePathResolver(new TestHostEnvironment { ContentRootPath = workspaceRoot }),
            NullLogger<FrxTemplateInspector>.Instance);

        var result = await inspector.InspectAsync(Path.Combine("samples", "invoice.frx"));

        Assert.True(result.Success);
        Assert.Equal("InvoiceReport", result.ReportName);
        Assert.Equal(1, result.PageCount);
        Assert.Contains("Page1", result.Pages);
        Assert.Contains("TitleBand", result.Bands);
        Assert.Contains("Data1", result.Bands);
        Assert.Contains("TitleText", result.Objects);
        Assert.Contains("ProductName", result.Objects);
        Assert.Contains("ProductsAlias", result.DataSources);
    }

    [Fact]
    public async Task InspectAsync_WithInlineTemplateXml_ExtractsMetadata()
    {
        var workspaceRoot = Directory.CreateTempSubdirectory("frx-mcp-tests-").FullName;
        var inspector = new FrxTemplateInspector(
            new WorkspacePathResolver(new TestHostEnvironment { ContentRootPath = workspaceRoot }),
            NullLogger<FrxTemplateInspector>.Instance);

        var result = await inspector.InspectAsync(null, """
<Report Name="InlineReport">
  <Dictionary />
  <ReportPage Name="Page1">
    <DataBand Name="Data1" />
  </ReportPage>
</Report>
""");

        Assert.True(result.Success, string.Join(Environment.NewLine, result.Errors));
        Assert.Equal("InlineReport", result.ReportName);
        Assert.Contains("Page1", result.Pages);
        Assert.Contains("Data1", result.Bands);
    }

    [Fact]
    public async Task InspectAsync_WithBothPathAndXml_Fails()
    {
        var workspaceRoot = Directory.CreateTempSubdirectory("frx-mcp-tests-").FullName;
        var inspector = new FrxTemplateInspector(
            new WorkspacePathResolver(new TestHostEnvironment { ContentRootPath = workspaceRoot }),
            NullLogger<FrxTemplateInspector>.Instance);

        var result = await inspector.InspectAsync("samples/a.frx", "<Report />");

        Assert.False(result.Success);
        Assert.Contains(result.Errors, error => error.Contains("exactly one", StringComparison.OrdinalIgnoreCase));
    }
}