namespace FrxMcp.Server.Services;

public interface IWorkspacePathResolver
{
    string WorkspaceRoot { get; }

    string ResolveWorkspacePath(string path);

    string ResolveInputFilePath(string path, string? expectedExtension = null);

    string ResolveOutputFilePath(string path, string? expectedExtension = null);
}
