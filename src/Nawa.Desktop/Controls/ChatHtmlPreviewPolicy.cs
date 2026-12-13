using System.Text;
using System.Text.RegularExpressions;
using HtmlAgilityPack;
using Markdig;
using Markdig.Syntax;

namespace Nawa.Desktop.Controls;

/// <summary>Static model-produced HTML. Parsing has no browser context or filesystem access.</summary>
public static class ChatHtmlPreviewPolicy
{
    public const int MaximumCharacters = 180_000;
    private static readonly HashSet<string> Elements = new("a abbr address article aside b bdi bdo blockquote br button caption cite code col colgroup data dd del details dfn div dl dt em fieldset figcaption figure footer h1 h2 h3 h4 h5 h6 header hr i img input ins kbd label legend li main mark meter nav ol option output p pre progress q s samp section select small span strong style sub summary sup table tbody td textarea tfoot th thead time tr u ul var wbr".Split(' '), StringComparer.OrdinalIgnoreCase);
    private static readonly HashSet<string> Attributes = new("alt checked class colspan datetime disabled dir height id label lang max maxlength min open placeholder readonly role rowspan selected span start step title type value width style".Split(' '), StringComparer.OrdinalIgnoreCase);
    private static readonly TimeSpan Deadline = TimeSpan.FromMilliseconds(250);
    private const string Policy = "default-src 'none'; script-src 'none'; connect-src 'none'; style-src 'unsafe-inline'; img-src data:; font-src 'none'; media-src 'none'; frame-src 'none'; child-src 'none'; worker-src 'none'; object-src 'none'; base-uri 'none'; form-action 'none'";

    public static string Prepare(string source, string css = "", bool dark = false, string language = "en", string? previewId = null)
    {
        if (source.Length + css.Length > MaximumCharacters) throw new InvalidDataException("The static preview exceeds 180,000 characters. Its source remains available.");
        var input = new HtmlDocument { OptionMaxNestedChildNodes = 70, OptionReadEncoding = false };
        try { input.LoadHtml(source); }
        catch (Exception error) when (error is not OutOfMemoryException)
        { throw new InvalidDataException("The static preview could not be parsed within its document limits.", error); }
        if (input.DocumentNode.Descendants().Take(4501).Count() > 4500) throw new InvalidDataException("The static preview contains too many elements.");
        var output = new HtmlDocument(); var html = output.CreateElement("html"); var head = output.CreateElement("head"); var body = output.CreateElement("body");
        output.DocumentNode.AppendChild(html); html.AppendChild(head); html.AppendChild(body);
        var policy = output.CreateElement("meta"); policy.SetAttributeValue("http-equiv", "Content-Security-Policy"); policy.SetAttributeValue("content", Policy); head.AppendChild(policy);
        var encoding = output.CreateElement("meta"); encoding.SetAttributeValue("charset", "utf-8"); head.AppendChild(encoding);
        var referrer = output.CreateElement("meta"); referrer.SetAttributeValue("name", "referrer"); referrer.SetAttributeValue("content", "no-referrer"); head.AppendChild(referrer);
        var baseStyle = output.CreateElement("style"); baseStyle.InnerHtml = ":root{color-scheme:" + (dark ? "dark" : "light") + "}body{margin:0;padding:12px;font:14px/1.5 system-ui,sans-serif;color:CanvasText;background:Canvas}img{max-width:100%;height:auto}"; head.AppendChild(baseStyle);
        void CopyAttributes(HtmlNode from, HtmlNode to)
        {
            foreach (var attribute in from.Attributes)
                if (Attributes.Contains(attribute.Name) || attribute.Name.StartsWith("aria-", StringComparison.OrdinalIgnoreCase) || attribute.Name.StartsWith("data-", StringComparison.OrdinalIgnoreCase))
                    to.SetAttributeValue(attribute.Name, System.Net.WebUtility.HtmlEncode(HtmlEntity.DeEntitize(attribute.Value)));
            if (from.Name.Equals("img", StringComparison.OrdinalIgnoreCase))
            {
                var address = HtmlEntity.DeEntitize(from.GetAttributeValue("src", ""));
                if (Regex.IsMatch(address, @"\Adata:image/(?:png|jpeg|gif|webp|avif);base64,[a-z0-9+/=\s]+\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, Deadline)) to.SetAttributeValue("src", address);
            }
        }
        var count = 0;
        void CopyChildren(HtmlNode from, HtmlNode to, int depth)
        {
            if (depth > 70) throw new InvalidDataException("The static preview is nested too deeply.");
            foreach (var child in from.ChildNodes)
            {
                if (++count > 4500) throw new InvalidDataException("The static preview contains too many elements.");
                if (child.NodeType == HtmlNodeType.Text) { to.AppendChild(output.CreateTextNode(child.InnerText)); continue; }
                if (child.NodeType != HtmlNodeType.Element) continue;
                var tag = child.Name.ToLowerInvariant();
                if (tag == "svg")
                {
                    // SVG is embedded only as an image. Strip active and external references as well.
                    var svg = child.CloneNode(true);
                    foreach (var node in svg.Descendants().Where(node => node.Name.ToLowerInvariant() is "script" or "foreignobject" or "iframe" or "object" or "embed" or "animate" or "animatetransform" or "set").ToArray()) node.Remove();
                    foreach (var node in svg.DescendantsAndSelf())
                        foreach (var attribute in node.Attributes.ToArray())
                            if (attribute.Name.StartsWith("on", StringComparison.OrdinalIgnoreCase) || attribute.Name is "href" or "xlink:href" && !attribute.Value.StartsWith('#')) node.Attributes.Remove(attribute);
                    svg.SetAttributeValue("xmlns", "http://www.w3.org/2000/svg");
                    var image = output.CreateElement("img"); image.SetAttributeValue("alt", System.Net.WebUtility.HtmlEncode(HtmlEntity.DeEntitize(child.GetAttributeValue("aria-label", "")))); image.SetAttributeValue("src", "data:image/svg+xml;base64," + Convert.ToBase64String(Encoding.UTF8.GetBytes(svg.OuterHtml)));
                    foreach (var key in new[] { "class", "style", "width", "height" }) if (child.Attributes[key] is { } value) image.SetAttributeValue(key, System.Net.WebUtility.HtmlEncode(HtmlEntity.DeEntitize(value.Value)));
                    to.AppendChild(image); continue;
                }
                if (!Elements.Contains(tag)) continue;
                var clean = output.CreateElement(tag); CopyAttributes(child, clean);
                if (tag is "button" or "input" or "select" or "textarea") clean.SetAttributeValue("disabled", "disabled");
                if (tag == "style") clean.InnerHtml = EscapeCss(child.InnerText);
                else CopyChildren(child, clean, depth + 1);
                to.AppendChild(clean);
            }
        }
        var inputHtml = input.DocumentNode.SelectSingleNode("//html"); var inputBody = input.DocumentNode.SelectSingleNode("//body"); var inputHead = input.DocumentNode.SelectSingleNode("//head");
        if (inputHtml is not null) CopyAttributes(inputHtml, html);
        if (inputBody is not null) CopyAttributes(inputBody, body);
        if (inputHead is not null) CopyChildren(inputHead, head, 0);
        CopyChildren(inputBody ?? inputHtml ?? input.DocumentNode, body, 0);
        if (css.Length > 0) { var style = output.CreateElement("style"); style.InnerHtml = EscapeCss(css); body.AppendChild(style); }
        html.SetAttributeValue("lang", language is "ar" or "ja" ? language : "en");
        if (html.GetAttributeValue("dir", "") is not ("ltr" or "rtl" or "auto")) html.SetAttributeValue("dir", language == "ar" ? "rtl" : "ltr");
        html.SetAttributeValue("data-nawa-preview-id", previewId ?? Guid.NewGuid().ToString("N"));
        return "<!doctype html>\n" + html.OuterHtml;
    }
    private static string EscapeCss(string css) => css.Replace("<", "\\3c ", StringComparison.Ordinal);
}

public sealed record ChatResponsePart(string Kind, string Content, string Css = "")
{
    public string HtmlDocument => Css.Length == 0 ? Content : Content + "\n<style>\n" + Css.Replace("<", "\\3c ", StringComparison.Ordinal) + "\n</style>";
}

public static class ChatResponseParts
{
    private static readonly MarkdownPipeline Pipeline = new MarkdownPipelineBuilder().UseAdvancedExtensions().DisableHtml().Build();
    public static IReadOnlyList<ChatResponsePart> Parse(string text)
    {
        if (text.Length > 2_000_000) text = text[..2_000_000];
        var result = new List<ChatResponsePart>(); var document = Markdown.Parse(text, Pipeline); var cursor = 0; var previews = 0;
        for (var i = 0; i < document.Count && previews < 12; i++)
        {
            if (document[i] is not FencedCodeBlock block || block.ClosingFencedCharCount == 0 || !string.Equals(block.Info, "html", StringComparison.OrdinalIgnoreCase)) continue;
            var start = block.Span.Start; var end = Math.Min(text.Length, block.Span.End + 1); var source = block.Lines.ToString(); var css = "";
            if (i + 1 < document.Count && document[i + 1] is FencedCodeBlock next && next.ClosingFencedCharCount > 0 && string.Equals(next.Info, "css", StringComparison.OrdinalIgnoreCase) && string.IsNullOrWhiteSpace(text[end..next.Span.Start]))
            { css = next.Lines.ToString(); end = Math.Min(text.Length, next.Span.End + 1); i++; }
            if (source.Length + css.Length > ChatHtmlPreviewPolicy.MaximumCharacters) continue;
            if (start > cursor) result.Add(new("markdown", text[cursor..start]));
            result.Add(new("html", source, css)); cursor = end; previews++;
        }
        if (cursor < text.Length || result.Count == 0) result.Add(new("markdown", text[cursor..]));
        return result;
    }
}
