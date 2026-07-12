using Microsoft.Extensions.Hosting;

namespace FrxMcp.Server.Services;

public sealed class WorkspacePathResolver : IWorkspacePathResolver
{
    private readonly StringComparison _pathComparison;
    private readonly string _normalizedRootWithSeparator;
    private readonly string _canonicalRootWithSeparator;

    public WorkspacePathResolver(IHostEnvironment hostEnvironment)
        : this(hostEnvironment.ContentRootPath)
    {
    }

    internal WorkspacePathResolver(string workspaceRoot)
    {
        if (string.IsNullOrWhiteSpace(workspaceRoot))
        {
            throw new ArgumentException("Workspace root must not be empty.", nameof(workspaceRoot));
        }

        WorkspaceRoot = Path.GetFullPath(workspaceRoot);
        _pathComparison = OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;
        _normalizedRootWithSeparator = WorkspaceRoot.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;

        var canonicalRoot = Canonicalize(WorkspaceRoot);
        _canonicalRootWithSeparator = canonicalRoot.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
    }

    public string WorkspaceRoot { get; }

    public string ResolveWorkspacePath(string path)
    {
        return ResolvePathWithinWorkspace(path);
    }

    public string ResolveInputFilePath(string path, string? expectedExtension = null)
    {
        var fullPath = ResolveWorkspacePath(path);

        if (!string.IsNullOrWhiteSpace(expectedExtension) &&
            !string.Equals(Path.GetExtension(fullPath), expectedExtension, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException($"Expected a '{expectedExtension}' file but received '{fullPath}'.");
        }

        if (!File.Exists(fullPath))
        {
            throw new FileNotFoundException($"The file '{fullPath}' does not exist.", fullPath);
        }

        return fullPath;
    }

    public string ResolveOutputFilePath(string path)
    {
        var fullPath = ResolveWorkspacePath(path);

        if (string.IsNullOrWhiteSpace(Path.GetFileName(fullPath)))
        {
            throw new InvalidOperationException($"The output path '{fullPath}' must include a file name.");
        }

        return fullPath;
    }

    private string ResolvePathWithinWorkspace(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            throw new ArgumentException("A file path is required.", nameof(path));
        }

        var candidatePath = Path.IsPathFullyQualified(path)
            ? path
            : Path.Combine(WorkspaceRoot, path);

        var fullPath = Path.GetFullPath(candidatePath);

        if (!IsWithinWorkspace(fullPath))
        {
            throw new InvalidOperationException($"The path '{path}' resolves outside the allowed workspace '{WorkspaceRoot}'.");
        }

        // Defense in depth: Path.GetFullPath normalizes "../" segments but does not follow
        // symbolic links, so a symlink placed inside the workspace could still point outside it.
        // Re-check against the canonical (link-resolved) target while still returning the
        // un-canonicalized path so callers keep the path string they expect.
        if (!IsRealPathWithinWorkspace(fullPath))
        {
            throw new InvalidOperationException($"The path '{path}' resolves outside the allowed workspace '{WorkspaceRoot}' through a symbolic link.");
        }

        return fullPath;
    }

    private bool IsWithinWorkspace(string fullPath)
    {
        return string.Equals(fullPath, WorkspaceRoot, _pathComparison) ||
               fullPath.StartsWith(_normalizedRootWithSeparator, _pathComparison);
    }

    private bool IsRealPathWithinWorkspace(string fullPath)
    {
        var canonical = Canonicalize(fullPath);
        var canonicalRoot = _canonicalRootWithSeparator.TrimEnd(Path.DirectorySeparatorChar);

        return string.Equals(canonical, canonicalRoot, _pathComparison) ||
               canonical.StartsWith(_canonicalRootWithSeparator, _pathComparison);
    }

    /// <summary>
    /// Resolves symbolic links along an absolute path, segment by segment, for every component
    /// that already exists on disk. Non-existent trailing segments cannot be links, so they are
    /// appended verbatim. Best-effort: on any IO error the input is returned unchanged.
    /// </summary>
    private static string Canonicalize(string fullPath)
    {
        try
        {
            var root = Path.GetPathRoot(fullPath);
            if (string.IsNullOrEmpty(root))
            {
                return fullPath;
            }

            var segments = Path.GetRelativePath(root, fullPath)
                .Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries);

            var built = root;
            foreach (var segment in segments)
            {
                built = Path.Combine(built, segment);

                FileSystemInfo? info = Directory.Exists(built)
                    ? new DirectoryInfo(built)
                    : File.Exists(built) ? new FileInfo(built) : null;

                var target = info?.ResolveLinkTarget(returnFinalTarget: true);
                if (target is not null)
                {
                    built = target.FullName;
                }
            }

            return Path.GetFullPath(built);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return fullPath;
        }
    }
}