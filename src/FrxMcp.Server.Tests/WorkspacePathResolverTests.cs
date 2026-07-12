using FrxMcp.Server.Services;

namespace FrxMcp.Server.Tests;

public class WorkspacePathResolverTests
{
    [Fact]
    public void ResolveInputFilePath_ResolvesRelativePathInsideWorkspace()
    {
        var workspaceRoot = CreateWorkspace();
        var expectedFile = Path.Combine(workspaceRoot, "templates", "sample.frx");
        Directory.CreateDirectory(Path.GetDirectoryName(expectedFile)!);
        File.WriteAllText(expectedFile, "<Report />");

        var resolver = CreateResolver(workspaceRoot);

        var resolvedPath = resolver.ResolveInputFilePath(Path.Combine("templates", "sample.frx"), ".frx");

        Assert.Equal(expectedFile, resolvedPath);
    }

    [Fact]
    public void ResolveWorkspacePath_ResolvesRelativeDirectoryInsideWorkspace()
    {
        var workspaceRoot = CreateWorkspace();
        var resolver = CreateResolver(workspaceRoot);

        var resolvedPath = resolver.ResolveWorkspacePath(Path.Combine("docs", "manuals"));

        Assert.Equal(Path.Combine(workspaceRoot, "docs", "manuals"), resolvedPath);
    }

    [Fact]
    public void ResolveOutputFilePath_RejectsTraversalOutsideWorkspace()
    {
        var workspaceRoot = CreateWorkspace();
        var resolver = CreateResolver(workspaceRoot);

        var escapedPath = Path.Combine("..", "outside", "report.pdf");

        var exception = Assert.Throws<InvalidOperationException>(() => resolver.ResolveOutputFilePath(escapedPath));

        Assert.Contains("outside the allowed workspace", exception.Message);
    }

    [Fact]
    public void ResolveInputFilePath_RejectsSymlinkEscapingWorkspace()
    {
        var workspaceRoot = CreateWorkspace();
        var outsideRoot = CreateWorkspace();

        var secretFile = Path.Combine(outsideRoot, "secret.frx");
        File.WriteAllText(secretFile, "<Report />");

        // A symlink that lives inside the workspace but points at a file outside it.
        var linkPath = Path.Combine(workspaceRoot, "leak.frx");
        try
        {
            File.CreateSymbolicLink(linkPath, secretFile);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or PlatformNotSupportedException)
        {
            // Environment does not permit symlink creation; nothing to assert.
            return;
        }

        var resolver = CreateResolver(workspaceRoot);

        var thrown = Assert.Throws<InvalidOperationException>(() => resolver.ResolveInputFilePath("leak.frx", ".frx"));
        Assert.Contains("symbolic link", thrown.Message);
    }

    private static WorkspacePathResolver CreateResolver(string workspaceRoot)
    {
        return new WorkspacePathResolver(new TestHostEnvironment
        {
            ContentRootPath = workspaceRoot
        });
    }

    private static string CreateWorkspace()
    {
        return Directory.CreateTempSubdirectory("frx-mcp-tests-").FullName;
    }
}