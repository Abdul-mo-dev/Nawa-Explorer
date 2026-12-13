using HtmlAgilityPack;

namespace Nawa.Documents;

public sealed record HtmlSourceElement(int Start, int Length, int InnerStart, int InnerLength, string Tag, string Label, string Source, string InnerHtml, string Text, string Style);

/// <summary>Exact source-span HTML edits used by the native preview inspector.</summary>
public static class HtmlElementEditing
{
    public static IReadOnlyList<HtmlSourceElement> Read(string source)
    {
        if (source.Length > 2_000_000) throw new ArgumentException("HTML editing is limited to two million characters.");
        var document = Parse(source); var elements = document.DocumentNode.Descendants().Where(node => node.NodeType == HtmlNodeType.Element).Take(20_001).ToArray();
        if (elements.Length > 20_000) throw new ArgumentException("HTML editing is limited to 20,000 elements.");
        var result = new List<HtmlSourceElement>();
        foreach (var node in elements)
        {
            var start = node.StreamPosition; var outer = node.OuterHtml;
            if (start < 0 || start + outer.Length > source.Length || !source.AsSpan(start, outer.Length).SequenceEqual(outer.AsSpan())) continue;
            var inner = node.InnerStartIndex; var length = node.InnerLength;
            if (inner < start || inner + length > start + outer.Length) { inner = start + outer.Length; length = 0; }
            var text = HtmlEntity.DeEntitize(node.InnerText); var label = node.Name + (node.Id.Length > 0 ? "#" + node.Id : "") + " · " + (text.Length > 70 ? text[..70] + "…" : text);
            result.Add(new(start, outer.Length, inner, length, node.Name, label.Replace('\n', ' ').Replace('\r', ' '), outer,
                source.Substring(inner, length), text, node.GetAttributeValue("style", "")));
        }
        return result;
    }
    public static string SetInnerHtml(string source, HtmlSourceElement element, string html)
    {
        Validate(source, element);
        if (element.Tag is "img" or "input" or "meta" or "link" or "br" or "hr" or "source" or "area" or "embed" or "wbr")
            throw new ArgumentException("This is an empty HTML element. Edit its attributes in Source.");
        return Bounded(source[..element.InnerStart] + html + source[(element.InnerStart + element.InnerLength)..]);
    }
    public static string SetStyle(string source, HtmlSourceElement element, string css)
    {
        Validate(source, element); var document = Parse(element.Source); var node = document.DocumentNode.ChildNodes.First(item => item.NodeType == HtmlNodeType.Element);
        if (css.Length > 32000) throw new ArgumentException("An element's style is limited to 32,000 characters.");
        if (string.IsNullOrWhiteSpace(css)) node.Attributes.Remove("style"); else node.SetAttributeValue("style", css);
        return Bounded(source[..element.Start] + node.OuterHtml + source[(element.Start + element.Length)..]);
    }
    public static string InsertAfter(string source, HtmlSourceElement element, string html)
    {
        Validate(source, element); return Bounded(source[..(element.Start + element.Length)] + html + source[(element.Start + element.Length)..]);
    }
    private static void Validate(string source, HtmlSourceElement element)
    {
        if (element.Start < 0 || element.Length < 0 || element.Start + element.Length > source.Length || !source.AsSpan(element.Start, element.Length).SequenceEqual(element.Source.AsSpan()))
            throw new InvalidOperationException("The HTML element changed. Select the current element before applying this edit.");
    }
    private static string Bounded(string source) => source.Length <= 2_000_000 ? source : throw new ArgumentException("HTML editing is limited to two million characters.");
    private static HtmlDocument Parse(string source) { var document = new HtmlDocument { OptionMaxNestedChildNodes = 128, OptionReadEncoding = false }; document.LoadHtml(source); return document; }
}
