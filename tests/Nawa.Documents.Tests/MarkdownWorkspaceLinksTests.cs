namespace Nawa.Documents.Tests;

public sealed class MarkdownWorkspaceLinksTests : IDisposable
{
    private readonly string root = Path.Combine(Path.GetTempPath(), "nawa-links-" + Guid.NewGuid().ToString("N"));
    public MarkdownWorkspaceLinksTests() => Directory.CreateDirectory(root);
    public void Dispose() => Directory.Delete(root, true);
    private async Task<string> Write(string name, string text)
    {
        var path = Path.Combine(root, name); Directory.CreateDirectory(Path.GetDirectoryName(path)!); await File.WriteAllTextAsync(path, text); return path;
    }

    [Fact]
    public async Task ReadsOrdinaryReferenceAndWikiLinksWithBacklinksAndUnsavedSource()
    {
        var current = await Write("main.md", "# Saved\n\n[Stale](old.md)");
        var next = await Write("notes/日本語.md", "# 日本語 العربية\n\n[Home](../main.md#heading)");
        var old = await Write("old.md", "# Old");
        var graph = await MarkdownWorkspaceLinks.ScanAsync(root, current, "# Unsaved\n\n[Next][note]\n\n[note]: notes/%E6%97%A5%E6%9C%AC%E8%AA%9E.md\n\n[[日本語|Alias]]");
        Assert.Equal("Unsaved", graph.Nodes.Single(node => node.Path == current).Title);
        Assert.Contains(new MarkdownLinkEdge(current, next), graph.Edges);
        Assert.Contains(new MarkdownLinkEdge(next, current), graph.Edges);
        Assert.DoesNotContain(new MarkdownLinkEdge(current, old), graph.Edges);
        Assert.Equal(2, graph.Edges.Count); Assert.Empty(graph.Unresolved);
        Assert.Contains("Saved", await File.ReadAllTextAsync(current));
    }

    [Fact]
    public async Task IgnoresCodeImagesHtmlRemoteLinksAndOutsidePaths()
    {
        var current = await Write("current.md", "# Main\n\n`[[Hidden]]`\n\n```md\n[[Hidden]]\n[x](Hidden.md)\n```\n\n![image](Hidden.md)\n\n![[Hidden]]\n\n<div>[[Hidden]]</div>\n\n[Web](https://example.test/a.md) [Outside](../private.md)\n\n\\[[Hidden]]\n");
        await Write("Hidden.md", "hidden");
        var graph = await MarkdownWorkspaceLinks.ScanAsync(root, current);
        Assert.Empty(graph.Edges); Assert.Empty(graph.Unresolved);
    }

    [Fact]
    public async Task AmbiguousWikiNamesStayUnresolvedAndRelativeLinksResolveExactly()
    {
        var current = await Write("main.md", "[[Note]]\n\n[One](one/Note.md)\n\n[[Missing]]");
        var first = await Write("one/Note.md", "first"); await Write("two/Note.md", "second");
        var graph = await MarkdownWorkspaceLinks.ScanAsync(root, current);
        Assert.Equal(new MarkdownLinkEdge(current, first), Assert.Single(graph.Edges));
        Assert.Equal(new[] { "Missing", "Note" }, graph.Unresolved.Select(link => link.Target).Order().ToArray());
    }

    [Fact]
    public async Task BoundsFilesSkipsDependenciesAndReportsOversizedDocuments()
    {
        var current = await Write("main.md", "# Main");
        await Write("node_modules/hidden.md", "[main](../main.md)");
        await Write("large.md", new string('x', MarkdownWorkspaceLinks.MaxFileBytes + 1));
        var graph = await MarkdownWorkspaceLinks.ScanAsync(root, current);
        Assert.Single(graph.Nodes); Assert.Contains(graph.Warnings, warning => warning.Contains("1 MiB", StringComparison.Ordinal));
        for (var i = 0; i < MarkdownWorkspaceLinks.MaxFiles; i++) await Write("bounded/" + i + ".md", "small");
        graph = await MarkdownWorkspaceLinks.ScanAsync(root, current);
        Assert.True(graph.Nodes.Count <= MarkdownWorkspaceLinks.MaxFiles);
        Assert.Contains(graph.Warnings, warning => warning.Contains("400 Markdown", StringComparison.Ordinal));
    }

    [Fact]
    public async Task SkipsReparseFilesAndFoldersAndHonorsCancellation()
    {
        var current = await Write("main.md", "[linked](linked.md)");
        if (!OperatingSystem.IsWindows())
        {
            var outside = Path.Combine(Path.GetTempPath(), "nawa-private-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(outside);
            try
            {
                await File.WriteAllTextAsync(Path.Combine(outside, "private.md"), "# Secret");
                File.CreateSymbolicLink(Path.Combine(root, "linked.md"), Path.Combine(outside, "private.md"));
                Directory.CreateSymbolicLink(Path.Combine(root, "linked-folder"), outside);
                var graph = await MarkdownWorkspaceLinks.ScanAsync(root, current);
                Assert.Single(graph.Nodes); Assert.Empty(graph.Edges);
                Assert.DoesNotContain(graph.Nodes, node => node.Title == "Secret");
            }
            finally { Directory.Delete(outside, true); }
        }
        using var cancellation = new CancellationTokenSource(); cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => MarkdownWorkspaceLinks.ScanAsync(root, current, cancellationToken: cancellation.Token));
    }
}
