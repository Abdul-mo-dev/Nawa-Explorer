using System.Text;
using System.Text.RegularExpressions;
using Markdig;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;

namespace Nawa.Documents;

public sealed record MarkdownLinkNode(string Path, string RelativePath, string Title);
public sealed record MarkdownLinkEdge(string From, string To);
public sealed record MarkdownUnresolvedLink(string From, string Target);
public sealed record MarkdownLinkGraph(string Root, string CurrentPath, IReadOnlyList<MarkdownLinkNode> Nodes,
    IReadOnlyList<MarkdownLinkEdge> Edges, IReadOnlyList<MarkdownUnresolvedLink> Unresolved, IReadOnlyList<string> Warnings);

/// <summary>Bounded, read-only Markdown link inspection. Never fetches remote resources or follows detected reparse points.</summary>
public static class MarkdownWorkspaceLinks
{
    public const int MaxFiles = 400, MaxFileBytes = 1_048_576, MaxTotalBytes = 16_777_216, MaxEntries = 10_000, MaxLinks = 8_000;
    private static readonly StringComparer Paths = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
    private static readonly StringComparison PathComparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
    private static readonly MarkdownPipeline Pipeline = new MarkdownPipelineBuilder().UsePreciseSourceLocation().Build();
    private static readonly Regex Wiki = new(@"(?<!!)\[\[([^\]\r\n]{1,512})\]\]", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
    private static readonly HashSet<string> ExcludedDirectories = new(StringComparer.OrdinalIgnoreCase) { ".git", ".svn", ".hg", "node_modules", "bin", "obj", ".venv", "venv" };

    public static Task<MarkdownLinkGraph> ScanAsync(string root, string currentPath, string? currentSource = null, CancellationToken cancellationToken = default)
        => Task.Run(() => Scan(root, currentPath, currentSource, cancellationToken), cancellationToken);

    private static MarkdownLinkGraph Scan(string root, string currentPath, string? currentSource, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root)); currentPath = Path.GetFullPath(currentPath);
        if (!Directory.Exists(root) || !Inside(root, currentPath) || !IsMarkdown(currentPath)) throw new ArgumentException("Choose a saved Markdown document inside an existing folder.");
        if (HasReparsePoint(root, root) || HasReparsePoint(root, currentPath)) throw new IOException("Link inspection does not follow symbolic links or junctions.");
        var warnings = new HashSet<string>(StringComparer.Ordinal);
        var candidates = new List<string> { currentPath }; var unique = new HashSet<string>(Paths) { currentPath };
        var directories = new Stack<(string Path, int Depth)>(); directories.Push((root, 0)); var entries = 0;
        while (directories.Count > 0 && candidates.Count < MaxFiles && entries < MaxEntries)
        {
            token.ThrowIfCancellationRequested(); var (directory, depth) = directories.Pop();
            try
            {
                if (HasReparsePoint(root, directory)) continue;
                foreach (var entry in Directory.EnumerateFileSystemEntries(directory))
                {
                    token.ThrowIfCancellationRequested();
                    if (++entries > MaxEntries) break;
                    var attributes = File.GetAttributes(entry);
                    if ((attributes & FileAttributes.ReparsePoint) != 0) continue;
                    if ((attributes & FileAttributes.Directory) != 0)
                    {
                        if (!ExcludedDirectories.Contains(Path.GetFileName(entry)))
                        {
                            if (depth < 16) directories.Push((entry, depth + 1));
                            else warnings.Add("Folders deeper than 16 levels were omitted.");
                        }
                    }
                    else if (IsMarkdown(entry) && unique.Add(entry))
                    {
                        candidates.Add(entry);
                        if (candidates.Count >= MaxFiles) break;
                    }
                }
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { warnings.Add("Some inaccessible folders or files were omitted."); }
        }
        if (candidates.Count >= MaxFiles || entries >= MaxEntries) warnings.Add("The scan reached its limit of 400 Markdown files or 10,000 directory entries. Results may be incomplete.");
        var nodes = new List<MarkdownLinkNode>(); var rawLinks = new List<(string From, string Target, bool Wiki)>(); long bytes = 0;
        foreach (var path in candidates)
        {
            token.ThrowIfCancellationRequested();
            try
            {
                if (HasReparsePoint(root, path)) continue;
                string source;
                if (Paths.Equals(path, currentPath) && currentSource is not null)
                {
                    var size = Encoding.UTF8.GetByteCount(currentSource);
                    if (size > MaxFileBytes) { warnings.Add("Markdown documents larger than 1 MiB were omitted."); continue; }
                    source = currentSource; bytes += size;
                }
                else
                {
                    using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                    if (file.Length > MaxFileBytes) { warnings.Add("Markdown documents larger than 1 MiB were omitted."); continue; }
                    if (bytes + file.Length > MaxTotalBytes) { warnings.Add("The scan reached its 16 MiB content limit. Results may be incomplete."); break; }
                    // Read a bounded snapshot even if another process grows the file after Length was checked.
                    using var snapshot = new MemoryStream(); var buffer = new byte[8192]; int count;
                    while ((count = file.Read(buffer, 0, (int)Math.Min(buffer.Length, MaxFileBytes + 1 - snapshot.Length))) > 0)
                    { token.ThrowIfCancellationRequested(); snapshot.Write(buffer, 0, count); if (snapshot.Length > MaxFileBytes) break; }
                    if (snapshot.Length > MaxFileBytes) { warnings.Add("A file grew beyond the 1 MiB limit and was omitted."); continue; }
                    bytes += snapshot.Length; snapshot.Position = 0;
                    using var reader = new StreamReader(snapshot, Encoding.UTF8, true); source = reader.ReadToEnd();
                }
                if (bytes > MaxTotalBytes) { warnings.Add("The scan reached its 16 MiB content limit. Results may be incomplete."); break; }
                var document = Markdown.Parse(source, Pipeline);
                var title = document.Descendants<HeadingBlock>().FirstOrDefault()?.Inline is { } heading
                    ? string.Concat(heading.Descendants<LiteralInline>().Select(item => item.Content.ToString())).Trim() : "";
                if (title.Length == 0) title = Path.GetFileNameWithoutExtension(path);
                nodes.Add(new(path, Path.GetRelativePath(root, path), title.Length > 160 ? title[..160] : title));
                foreach (var link in document.Descendants<LinkInline>().Where(item => !item.IsImage))
                {
                    if (rawLinks.Count >= MaxLinks) break;
                    if (!string.IsNullOrWhiteSpace(link.Url)) rawLinks.Add((path, link.Url, false));
                }
                // Mask code, HTML and ordinary links before finding wiki syntax, so examples and link labels are not edges.
                var visible = source.ToCharArray();
                foreach (var part in document.Descendants().Where(item => item is CodeBlock or CodeInline or HtmlBlock or HtmlInline or LinkInline))
                {
                    var span = part.Span; var end = Math.Min(visible.Length - 1, span.End);
                    for (var i = Math.Max(0, span.Start); i <= end; i++) visible[i] = ' ';
                }
                foreach (Match match in Wiki.Matches(new string(visible)))
                {
                    if (rawLinks.Count >= MaxLinks) break;
                    if (match.Index > 0 && source[match.Index - 1] == '\\') continue;
                    rawLinks.Add((path, match.Groups[1].Value.Split('|', 2)[0].Trim(), true));
                }
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { warnings.Add("Some inaccessible folders or files were omitted."); }
        }
        if (rawLinks.Count >= MaxLinks) warnings.Add("The graph reached its limit of 8,000 links. Results may be incomplete.");
        var byPath = nodes.ToDictionary(node => node.Path, Paths);
        var byName = nodes.GroupBy(node => Path.GetFileNameWithoutExtension(node.Path), Paths).ToDictionary(group => group.Key, group => group.ToArray(), Paths);
        var edges = new HashSet<MarkdownLinkEdge>(); var unresolved = new HashSet<MarkdownUnresolvedLink>();
        foreach (var link in rawLinks)
        {
            token.ThrowIfCancellationRequested(); var target = link.Target.Trim();
            if (target.Length == 0 || target[0] == '#' || target.StartsWith("//", StringComparison.Ordinal) || Uri.TryCreate(target, UriKind.Absolute, out _)) continue;
            target = target.Split(['#', '?'], 2)[0];
            try { target = Uri.UnescapeDataString(target).Replace('\\', Path.DirectorySeparatorChar).Replace('/', Path.DirectorySeparatorChar); }
            catch (UriFormatException) { continue; }
            if (target.Length == 0 || Path.IsPathRooted(target)) continue;
            var extension = Path.GetExtension(target);
            if (extension.Length > 0 && !IsMarkdown(target)) continue;
            string absolute;
            try { absolute = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(link.From)!, target)); }
            catch (Exception error) when (error is ArgumentException or NotSupportedException or PathTooLongException) { continue; }
            if (!Inside(root, absolute)) continue;
            string? resolved = byPath.ContainsKey(absolute) ? absolute : null;
            if (resolved is null && extension.Length == 0)
                resolved = new[] { absolute + ".md", absolute + ".markdown" }.FirstOrDefault(byPath.ContainsKey);
            if (resolved is null && link.Wiki && !target.Contains(Path.DirectorySeparatorChar) && byName.TryGetValue(Path.GetFileNameWithoutExtension(target), out var matches) && matches.Length == 1)
                resolved = matches[0].Path;
            if (resolved is not null) edges.Add(new(link.From, resolved));
            else unresolved.Add(new(link.From, link.Target));
        }
        return new(root, currentPath, nodes.OrderBy(node => node.RelativePath, Paths).ToArray(), edges.ToArray(), unresolved.ToArray(), warnings.ToArray());
    }

    private static bool Inside(string root, string path) => Paths.Equals(root, path) || path.StartsWith(Path.EndsInDirectorySeparator(root) ? root : root + Path.DirectorySeparatorChar, PathComparison);
    private static bool IsMarkdown(string path) => Path.GetExtension(path).Equals(".md", StringComparison.OrdinalIgnoreCase) || Path.GetExtension(path).Equals(".markdown", StringComparison.OrdinalIgnoreCase);
    private static bool HasReparsePoint(string root, string path)
    {
        var current = path;
        while (Inside(root, current))
        {
            if ((File.Exists(current) || Directory.Exists(current)) && (File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0) return true;
            if (Paths.Equals(root, current)) break;
            current = Path.GetDirectoryName(current) ?? root;
        }
        return false;
    }
}
