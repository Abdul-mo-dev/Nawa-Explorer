namespace Nawa.Cli;

/// <summary>A pinned directory grant for headless document tools. Client-supplied roots never expand it.</summary>
public sealed class PathPolicy
{
    private readonly (string Requested, string Physical)[] roots;
    private readonly string directory;
    public bool AllowWrite { get; }
    public IReadOnlyList<string> Roots => roots.Select(x => x.Requested).ToArray();

    public PathPolicy(IEnumerable<string>? allowedRoots, bool allowWrite, string? workingDirectory = null)
    {
        directory = Path.GetFullPath(workingDirectory ?? Environment.CurrentDirectory);
        AllowWrite = allowWrite;
        roots = (allowedRoots ?? []).Select(path => Path.GetFullPath(path, directory)).Distinct(Comparer).Select(path =>
        {
            if (!Directory.Exists(path)) throw new DirectoryNotFoundException("An allowed root does not exist: " + path);
            return (path, Physical(path));
        }).ToArray();
    }

    public string Resolve(string requested, bool write = false)
    {
        if (string.IsNullOrWhiteSpace(requested) || requested.Length > 32_768 || requested.Contains('\0')) throw new ArgumentException("A valid local file path is required.");
        if (write && !AllowWrite) throw new UnauthorizedAccessException("Writes are disabled for this server. Start nawa mcp with --allow-write after reviewing the granted --root directories.");
        var path = Path.GetFullPath(requested, directory);
        if (path.StartsWith("\\\\", StringComparison.Ordinal)) throw new UnauthorizedAccessException("Network share paths are not available through native automation.");
        var physical = Physical(path);
        if (roots.Length > 0 && !roots.Any(root => Comparer.Equals(root.Physical, Physical(root.Requested)) && Within(root.Physical, physical)))
            throw new UnauthorizedAccessException("The file is outside the directories granted to this process, or a root was redirected.");
        return physical;
    }

    public void RequireWrite()
    {
        if (!AllowWrite) throw new UnauthorizedAccessException("Writes are disabled for this server. Start nawa mcp with --allow-write to permit reviewed mutations.");
    }

    private static StringComparer Comparer => OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
    private static bool Within(string root, string path)
    {
        root = Path.TrimEndingDirectorySeparator(root);
        return Comparer.Equals(root, path) || path.StartsWith(Path.EndsInDirectorySeparator(root) ? root : root + Path.DirectorySeparatorChar, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
    }

    private static string Physical(string path)
    {
        var root = Path.GetPathRoot(path) ?? throw new ArgumentException("A rooted path is required.");
        var current = root;
        foreach (var component in path[root.Length..].Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar], StringSplitOptions.RemoveEmptyEntries))
        {
            current = Path.Combine(current, component);
            FileSystemInfo info = Directory.Exists(current) ? new DirectoryInfo(current) : new FileInfo(current);
            // LinkTarget also detects dangling links, which File.Exists intentionally hides.
            if (info.LinkTarget is not null)
            {
                var target = info.ResolveLinkTarget(returnFinalTarget: true) ?? throw new IOException("Cannot resolve a symbolic link in the requested path.");
                if (!target.Exists) throw new IOException("A symbolic link points to a missing target.");
                current = target.FullName;
            }
            else if (info.Exists && (info.Attributes & FileAttributes.ReparsePoint) != 0) throw new UnauthorizedAccessException("An unsupported reparse point occurs in the requested path.");
        }
        return Path.GetFullPath(current);
    }
}
