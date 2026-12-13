using HtmlAgilityPack;
using Markdig;
using Markdig.Renderers.Html;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;
using MarkView.Avalonia;

namespace Nawa.Desktop.Controls;

/// <summary>
/// Rich editing is an explicitly enabled, simple-content mode. Unknown constructs stay in the
/// source editor instead of being erased by HTML-to-Markdown or rich document conversion.
/// </summary>
public static class SourceFormattingPolicy
{
    private static readonly MarkdownPipeline InspectionPipeline = new MarkdownPipelineBuilder()
        .UseAdvancedExtensions().UseMathematics().UseMathBracketDelimiters().UseYamlFrontMatter().Build();
    private static readonly HashSet<string> MarkdownNodes = new(StringComparer.Ordinal)
    {
        "MarkdownDocument", "ParagraphBlock", "HeadingBlock", "QuoteBlock", "ListBlock", "ListItemBlock",
        "ThematicBreakBlock", "LiteralInline", "EmphasisInline", "CodeInline", "LinkInline", "LineBreakInline",
        "ContainerInline", "Table", "TableRow", "TableCell"
    };
    private static readonly HashSet<string> BodyTags = new(StringComparer.OrdinalIgnoreCase)
    { "p", "br", "strong", "b", "em", "i", "h1", "h2", "h3", "h4", "h5", "h6", "ul", "ol", "li", "blockquote", "hr", "a", "table", "thead", "tbody", "tr", "th", "td" };

    /// <returns>Null for simple content, or a stable reason code for a source-only document.</returns>
    public static string? Restriction(string kind, string source)
    {
        if (source.Length > 500_000) return "size";
        if (kind == "markdown")
        {
            // These extensions carry source data that RichEditor/ReverseMarkdown cannot round-trip.
            // Check before parsing because some metadata may intentionally produce no visible AST node.
            if (source.Contains("<!--", StringComparison.Ordinal) || source.Contains("{: ", StringComparison.Ordinal) ||
                System.Text.RegularExpressions.Regex.IsMatch(source, @"(?m)^\s{0,3}\[[^\]\r\n]+\]:", System.Text.RegularExpressions.RegexOptions.None, TimeSpan.FromMilliseconds(250))) return "source";
            var document = Markdown.Parse(source, InspectionPipeline);
            foreach (var item in document.Descendants())
            {
                if (!MarkdownNodes.Contains(item.GetType().Name)) return "source";
                if (item is LinkInline link && (link.IsImage || link.Reference is not null || link.Title is not null || !SafeLink(link.Url))) return "source";
                if (item is EmphasisInline emphasis && emphasis.DelimiterChar is not ('*' or '_')) return "source";
                // Generic attributes (classes/IDs/styles) are intentionally source-only.
                if (item.TryGetAttributes() is { } attributes && (attributes.Classes is { Count: > 0 } || attributes.Properties is { Count: > 0 })) return "source";
            }
            // Aligned tables and metadata attributes are beyond the simple editor's contract.
            if (System.Text.RegularExpressions.Regex.IsMatch(source, @"(?m)^\s*\|?\s*:?-{3,}:.*\||\{[#.][^}\r\n]+\}", System.Text.RegularExpressions.RegexOptions.None, TimeSpan.FromMilliseconds(250))) return "source";
            return null;
        }
        if (kind != "html") return "source";
        var html = ParseHtml(source);
        var nodes = html.DocumentNode.Descendants().ToArray();
        if (nodes.Length > 20_000) return "size";
        if (html.ParseErrors.Any()) return "source";
        foreach (var node in nodes)
        {
            if (node.NodeType == HtmlNodeType.Text) continue;
            if (node.NodeType == HtmlNodeType.Comment && node.OuterHtml.StartsWith("<!DOCTYPE", StringComparison.OrdinalIgnoreCase)) continue;
            if (node.NodeType != HtmlNodeType.Element) return "source";
            if (node.Name is "html" or "head" or "body" or "title" or "meta")
            {
                if (node.Name == "meta" && (node.Attributes.Count != 1 || node.Attributes["charset"] is null)) return "source";
                if (node.Name is "head" or "title" or "body" && node.Attributes.Count != 0) return "source";
                if (node.Name == "html" && node.Attributes.Any(attribute => attribute.Name is not ("lang" or "dir"))) return "source";
                continue;
            }
            if (!BodyTags.Contains(node.Name)) return "source";
            if (node.Attributes.Any(attribute => node.Name != "a" || attribute.Name != "href" || !SafeLink(HtmlEntity.DeEntitize(attribute.Value)))) return "source";
        }
        return null;
    }

    /// <summary>Replace only the original body's exact source span, retaining the document envelope byte-for-character.</summary>
    public static string ReplaceSimpleBody(string original, string editedHtml)
    {
        if (Restriction("html", original) is not null) throw new InvalidOperationException("This HTML document must be edited in Source to preserve its structure.");
        var document = ParseHtml(original); var generated = ParseHtml(editedHtml);
        var replacement = generated.DocumentNode.SelectSingleNode("//body")?.InnerHtml ?? editedHtml;
        var body = document.DocumentNode.SelectSingleNode("//body");
        if (body is null) return replacement;
        var start = body.InnerStartIndex; var end = checked(start + body.InnerLength);
        if (start < 0 || end > original.Length) throw new InvalidDataException("The HTML body source span is invalid.");
        return original[..start] + replacement + original[end..];
    }

    private static HtmlDocument ParseHtml(string source)
    {
        var document = new HtmlDocument { OptionMaxNestedChildNodes = 128, OptionReadEncoding = false };
        document.LoadHtml(source); return document;
    }
    private static bool SafeLink(string? address) => string.IsNullOrEmpty(address) || address.StartsWith('#') ||
        Uri.TryCreate(address, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https" or "mailto";
}
