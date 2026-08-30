using FrxMcp.Server.Services;

namespace FrxMcp.Server.Tests;

/// <summary>
/// Rendering is the only thing on this server that writes files. Staying inside the workspace is
/// not a sufficient boundary, because the workspace is the caller's own repository.
/// </summary>
public class WorkspaceOutputBoundaryTests
{
    [Fact]
    public void ResolveOutputFilePath_AcceptsPathInsideAllowedDirectory()
    {
        var workspaceRoot = CreateWorkspace();
        var resolver = TestResolver.Create(workspaceRoot);

        var resolved = resolver.ResolveOutputFilePath(Path.Combine("artifacts", "output", "report.pdf"), ".pdf");

        Assert.Equal(Path.Combine(workspaceRoot, "artifacts", "output", "report.pdf"), resolved);
    }

    [Theory]
    // A .pdf is the one thing rendering may write, so these are rejected purely on location.
    [InlineData("report.pdf")]
    [InlineData("src/FrxMcp.Server/report.pdf")]
    [InlineData(".git/report.pdf")]
    [InlineData("docs/report.pdf")]
    public void ResolveOutputFilePath_RejectsPdfOutsideAllowedDirectories(string path)
    {
        var workspaceRoot = CreateWorkspace();
        var resolver = TestResolver.Create(workspaceRoot);

        var thrown = Assert.Throws<InvalidOperationException>(
            () => resolver.ResolveOutputFilePath(path, ".pdf"));

        Assert.Contains("outside the directories this server may write to", thrown.Message);
    }

    [Theory]
    // The threat this boundary exists for: overwriting the caller's own repository with PDF bytes.
    [InlineData("appsettings.json")]
    [InlineData("src/FrxMcp.Server/Program.cs")]
    [InlineData(".git/config")]
    [InlineData("docs/UserManual.md")]
    [InlineData("artifacts/frSolicitudViatico_novis.frx")]
    public void ResolveOutputFilePath_RefusesToOverwriteRepositoryContent(string path)
    {
        var workspaceRoot = CreateWorkspace();
        var resolver = TestResolver.Create(workspaceRoot);

        Assert.Throws<InvalidOperationException>(() => resolver.ResolveOutputFilePath(path, ".pdf"));
    }

    [Fact]
    public void ResolveOutputFilePath_RejectsNonPdfExtensionEvenInsideAllowedDirectory()
    {
        var workspaceRoot = CreateWorkspace();
        var resolver = TestResolver.Create(workspaceRoot);

        var thrown = Assert.Throws<InvalidOperationException>(
            () => resolver.ResolveOutputFilePath(Path.Combine("artifacts", "Program.cs"), ".pdf"));

        Assert.Contains("must name a '.pdf' file", thrown.Message);
    }

    [Fact]
    public void ResolveOutputFilePath_RejectsTraversalOutOfAnAllowedDirectory()
    {
        var workspaceRoot = CreateWorkspace();
        var resolver = TestResolver.Create(workspaceRoot);

        Assert.Throws<InvalidOperationException>(
            () => resolver.ResolveOutputFilePath(Path.Combine("artifacts", "..", "appsettings.pdf"), ".pdf"));
    }

    [Fact]
    public void ResolveOutputFilePath_AllowsWholeWorkspaceWhenNoDirectoriesConfigured()
    {
        var workspaceRoot = CreateWorkspace();
        var resolver = TestResolver.CreateUnrestricted(workspaceRoot);

        var resolved = resolver.ResolveOutputFilePath(Path.Combine("anywhere", "report.pdf"), ".pdf");

        Assert.Equal(Path.Combine(workspaceRoot, "anywhere", "report.pdf"), resolved);
    }

    private static string CreateWorkspace() =>
        Directory.CreateTempSubdirectory("frx-mcp-output-boundary-tests-").FullName;
}
