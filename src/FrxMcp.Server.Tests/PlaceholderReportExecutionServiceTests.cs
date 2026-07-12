using Microsoft.Extensions.Logging.Abstractions;
using FrxMcp.Server.Contracts;
using FrxMcp.Server.Services;

namespace FrxMcp.Server.Tests;

public class PlaceholderReportExecutionServiceTests
{
    [Fact]
    public async Task ValidateAsync_ReturnsStructuralOnlySuccessForReadableTemplate()
    {
        var workspaceRoot = Directory.CreateTempSubdirectory("frx-mcp-tests-").FullName;
        var templatePath = Path.Combine(workspaceRoot, "templates", "basic.frx");
        Directory.CreateDirectory(Path.GetDirectoryName(templatePath)!);
        File.WriteAllText(templatePath, "<Report Name=\"Basic\"><ReportPage Name=\"Page1\" /></Report>");

        var resolver = new WorkspacePathResolver(new TestHostEnvironment { ContentRootPath = workspaceRoot });
        var inspector = new FrxTemplateInspector(resolver, NullLogger<FrxTemplateInspector>.Instance);
        var service = new PlaceholderReportExecutionService(resolver, inspector, NullLogger<PlaceholderReportExecutionService>.Instance);

        var result = await service.ValidateAsync(new ValidateTemplateRequest(
            TemplatePath: Path.Combine("templates", "basic.frx"),
            DataJson: "{}",
            ParametersJson: "{\"year\":2026}"));

        Assert.True(result.Success);
        Assert.True(result.Valid);
        Assert.False(result.RuntimeAvailable);
        Assert.Equal("structural-only", result.ValidationMode);
        Assert.Single(result.Warnings);
        Assert.Empty(result.Errors);
    }
}