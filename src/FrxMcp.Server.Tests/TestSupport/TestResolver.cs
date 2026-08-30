using Microsoft.Extensions.Options;
using FrxMcp.Server.Options;
using FrxMcp.Server.Services;

namespace FrxMcp.Server.Tests;

internal static class TestResolver
{
    /// <summary>
    /// Builds a resolver over a temp workspace. Defaults to the shipping output allowlist
    /// (<c>artifacts</c>) so tests exercise the same write boundary as production; pass explicit
    /// directories to widen or narrow it.
    /// </summary>
    public static WorkspacePathResolver Create(string workspaceRoot, params string[] outputDirectories)
    {
        return Build(workspaceRoot, outputDirectories.Length == 0 ? ["artifacts"] : outputDirectories);
    }

    /// <summary>Resolver with no output allowlist, i.e. the whole workspace is writable.</summary>
    public static WorkspacePathResolver CreateUnrestricted(string workspaceRoot) => Build(workspaceRoot, []);

    private static WorkspacePathResolver Build(string workspaceRoot, IList<string> outputDirectories)
    {
        return new WorkspacePathResolver(
            new TestHostEnvironment { ContentRootPath = workspaceRoot },
            Microsoft.Extensions.Options.Options.Create(new SecurityOptions
            {
                OutputDirectories = outputDirectories
            }));
    }
}
