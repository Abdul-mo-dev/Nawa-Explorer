using Markdig;
using Markdig.Syntax;

namespace Nawa.Documents;

/// <summary>Source ranges used by the native block editor. Unedited source is never regenerated.</summary>
public sealed record MarkdownSourceBlock(int Start, int Length, string Kind, string Source)
{
    public int End => checked(Start + Length);
}

public static class MarkdownBlockMap
{
    private static readonly MarkdownPipeline Pipeline = new MarkdownPipelineBuilder()
        .UseAdvancedExtensions().UseMathematics().UseYamlFrontMatter().Build();

    public static IReadOnlyList<MarkdownSourceBlock> Parse(string source)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (source.Length > 2_000_000) throw new ArgumentException("Markdown editing is limited to two million characters.");
        var document = Markdown.Parse(source, Pipeline);
        var result = new List<MarkdownSourceBlock>();
        var previousEnd = 0;
        foreach (var block in document)
        {
            var start = Math.Clamp(block.Span.Start, previousEnd, source.Length);
            var end = Math.Clamp(block.Span.End + 1, start, source.Length);
            // The parser may omit reference definitions and extension-only source. Keep those
            // gaps as editable blocks instead of deleting them during a nearby paragraph edit.
            AddGap(previousEnd, start);
            if (end > start) result.Add(new(start, end - start, block.GetType().Name, source[start..end]));
            previousEnd = end;
        }
        AddGap(previousEnd, source.Length);
        if (result.Count == 0) result.Add(new(0, source.Length, "ParagraphBlock", source));
        return result;

        void AddGap(int start, int end)
        {
            if (end <= start || string.IsNullOrWhiteSpace(source[start..end])) return;
            result.Add(new(start, end - start, "SourceBlock", source[start..end]));
        }
    }

    public static string Replace(string source, MarkdownSourceBlock block, string replacement)
    {
        ArgumentNullException.ThrowIfNull(source); ArgumentNullException.ThrowIfNull(block); ArgumentNullException.ThrowIfNull(replacement);
        if (block.Start < 0 || block.Length < 0 || block.End > source.Length || source.AsSpan(block.Start, block.Length).SequenceEqual(block.Source.AsSpan()) is false)
            throw new InvalidOperationException("The Markdown block changed. Reopen the current block before applying this edit.");
        if ((long)source.Length - block.Length + replacement.Length > 2_000_000)
            throw new ArgumentException("Markdown editing is limited to two million characters.");
        return source[..block.Start] + replacement + source[block.End..];
    }
}
