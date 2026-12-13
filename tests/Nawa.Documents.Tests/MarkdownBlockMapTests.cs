namespace Nawa.Documents.Tests;

public sealed class MarkdownBlockMapTests
{
    [Fact]
    public void ParagraphEditPreservesMetadataDiagramsMathReferencesAndLineEndings()
    {
        const string original = "---\r\ntitle: Report\r\n---\r\n\r\n# Heading\r\n\r\nA **paragraph**.\r\n\r\n```mermaid\r\nflowchart LR\r\n A-->B\r\n```\r\n\r\n$$\r\nx^2\r\n$$\r\n\r\n[reference]: https://example.test \"A title\"\r\n";
        var blocks = MarkdownBlockMap.Parse(original);
        var paragraph = Assert.Single(blocks, block => block.Source == "A **paragraph**.");
        var updated = MarkdownBlockMap.Replace(original, paragraph, "An *edited* paragraph.");
        Assert.Equal(original.Replace("A **paragraph**.", "An *edited* paragraph.", StringComparison.Ordinal), updated);
        Assert.Contains(blocks, block => block.Kind == "FencedCodeBlock" && block.Source.Contains("A-->B", StringComparison.Ordinal));
        Assert.Contains(blocks, block => block.Source.Contains("[reference]:", StringComparison.Ordinal));
    }
    [Fact]
    public void EditsRejectStaleRangesAndDoNotTouchIdenticalSiblingParagraphs()
    {
        const string source = "Same text.\n\nSame text.\n\n<!-- Keep exactly -->\n";
        var blocks = MarkdownBlockMap.Parse(source); var selected = blocks[1];
        Assert.Equal("Same text.\n\nChanged.\n\n<!-- Keep exactly -->\n", MarkdownBlockMap.Replace(source, selected, "Changed."));
        Assert.Throws<InvalidOperationException>(() => MarkdownBlockMap.Replace("prefix\n" + source, selected, "Changed."));
    }
    [Fact]
    public void EmptyDocumentAndOpaqueSourceHaveEditableRanges()
    {
        var empty = Assert.Single(MarkdownBlockMap.Parse("")); Assert.Equal("First paragraph", MarkdownBlockMap.Replace("", empty, "First paragraph"));
        const string reference = "[id]: https://example.test\n";
        var block = Assert.Single(MarkdownBlockMap.Parse(reference)); Assert.Equal(reference.TrimEnd('\n'), block.Source);
        Assert.Equal("[id]: https://updated.test\n", MarkdownBlockMap.Replace(reference, block, "[id]: https://updated.test"));
    }
}
