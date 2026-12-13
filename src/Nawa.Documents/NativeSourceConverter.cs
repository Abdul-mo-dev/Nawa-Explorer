using System.Globalization;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using HtmlAgilityPack;
using Markdig;
using SkiaSharp;

namespace Nawa.Documents;

/// <summary>Editable source/Word conversion without a browser, script execution, or network access.</summary>
public static class NativeSourceConverter
{
    public sealed record Result(byte[] Bytes, IReadOnlyList<string> Warnings);
    private static readonly MarkdownPipeline MarkdownPipeline = new MarkdownPipelineBuilder().UsePipeTables().UseEmphasisExtras().UseTaskLists().UseAutoLinks().DisableHtml().Build();
    private static readonly XNamespace W = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";
    private static readonly XNamespace R = ArchivePackage.RelationshipIds;
    private static readonly XNamespace A = "http://schemas.openxmlformats.org/drawingml/2006/main";
    private static readonly HashSet<string> Hidden = new(StringComparer.OrdinalIgnoreCase) { "script", "style", "head", "iframe", "object", "embed", "template", "noscript", "svg", "canvas", "video", "audio" };
    private static readonly HashSet<string> Blocks = new(StringComparer.OrdinalIgnoreCase) { "p", "div", "section", "article", "main", "header", "footer", "aside", "blockquote", "h1", "h2", "h3", "h4", "h5", "h6", "pre", "ul", "ol", "li", "table", "hr" };

    public static bool Supports(string kind, string target) => kind switch
    { "markdown" => target is "docx" or "html", "html" => target == "docx", "docs" => target is "md" or "html", _ => false };

    public static Task<Result> ConvertAsync(string kind, byte[] bytes, string target, string sourcePath = "", bool allowLocalImages = false, CancellationToken ct = default)
        => Task.Run(() => ConvertCore(kind, bytes, target, sourcePath, allowLocalImages, ct), ct);

    private static Result ConvertCore(string kind, byte[] bytes, string target, string sourcePath, bool allowLocalImages, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (!Supports(kind, target)) throw new DocumentOperationException("UNSUPPORTED_EXPORT", "This source conversion is not supported.");
        if (kind == "docs") return ExportWord(bytes, target, ct);
        var text = new TextDocumentFormat(kind).Read(bytes).Text;
        var html = kind == "markdown" ? Markdown.ToHtml(text, MarkdownPipeline) : text;
        if (target == "html") return new(Encoding.UTF8.GetBytes(HtmlPage(html)), ["Converted Markdown to static HTML. Embedded HTML is treated as text. Scripts are disabled; external images and styles are not downloaded."]);
        var builder = new WordBuilder(sourcePath, allowLocalImages, ct);
        var result = builder.Build(html);
        return kind == "markdown" ? result with { Warnings = result.Warnings.Concat(["Diagram and mathematical source is retained as text in DOCX. Use the native PDF export when the rendered diagram or equation appearance is required."]).ToArray() } : result;
    }

    private static string HtmlPage(string body) => "<!doctype html>\n<html><head><meta charset=\"utf-8\"><meta http-equiv=\"Content-Security-Policy\" content=\"default-src 'none'; img-src data:; style-src 'unsafe-inline'\"><title>Converted document</title><style>body{max-width:60rem;margin:2rem auto;padding:0 1rem;font-family:system-ui,sans-serif;line-height:1.5}table{border-collapse:collapse}td,th{border:1px solid #999;padding:.4rem}pre{white-space:pre-wrap}img{max-width:100%}</style></head><body>\n" + body + "\n</body></html>\n";

    private sealed class WordBuilder(string sourcePath, bool allowLocalImages, CancellationToken ct)
    {
        private readonly ArchivePackage package = CreatePackage();
        private readonly List<string> warnings = ["Converted to editable Word paragraphs, lists, tables, links and supported images. Browser layout, external stylesheets, scripts and interactive content are not reproduced; review the result before sharing."];
        private int nextId = 1, nodeCount;
        private string main = "";
        private readonly XElement numbering = new(W + "numbering");
        private readonly record struct Style(bool Bold = false, bool Italic = false, bool Underline = false, bool Strike = false, bool Code = false, string? Color = null, string? Size = null, string? Font = null, string? Vertical = null);
        private static ArchivePackage CreatePackage()
        { var package = new ArchivePackage(new WordDocumentFormat().Create("Converted document", "")); NativeWordStyles.AddTo(package); return package; }

        internal Result Build(string html)
        {
            if (html.Length > 16 * 1024 * 1024) throw new InvalidDataException("The HTML conversion is limited to 16 MiB of source.");
            var document = new HtmlDocument { OptionMaxNestedChildNodes = 96, OptionReadEncoding = false }; document.LoadHtml(html);
            main = package.MainPart(); var xml = package.Xml(main); var body = xml.Root!.Element(W + "body")!;
            var section = body.Element(W + "sectPr"); section?.Remove(); body.RemoveNodes();
            AppendBlocks(body, (document.DocumentNode.SelectSingleNode("//body") ?? document.DocumentNode).ChildNodes, new(), 0, null, 0);
            if (!body.HasElements) body.Add(new XElement(W + "p"));
            body.Add(section); package.SetXml(main, xml);
            if (numbering.HasElements)
            {
                package.SetXml("word/numbering.xml", new(numbering)); package.AddRelationship(main, "sourceNumbering", R.NamespaceName + "/numbering", "numbering.xml");
                package.AddContentType("word/numbering.xml", "application/vnd.openxmlformats-officedocument.wordprocessingml.numbering+xml");
            }
            var output = package.Build(); _ = new WordDocumentFormat().Read(output);
            return new(output, warnings.Distinct(StringComparer.Ordinal).ToArray());
        }
        private void Check(int depth)
        { ct.ThrowIfCancellationRequested(); if (++nodeCount > 200_000 || depth > 96) throw new InvalidDataException("The source exceeds the conversion complexity limit."); }
        private void Warn(string warning) { if (!warnings.Contains(warning, StringComparer.Ordinal)) warnings.Add(warning); }
        private static string Attribute(HtmlNode node, string name) => HtmlEntity.DeEntitize(node.GetAttributeValue(name, ""));
        private static string Text(HtmlNode node) => HtmlEntity.DeEntitize(node.InnerText).Replace('\u00a0', ' ');
        private static Dictionary<string, string> Css(HtmlNode node) => Attribute(node, "style").Split(';', StringSplitOptions.RemoveEmptyEntries).Select(part => part.Split(':', 2)).Where(parts => parts.Length == 2).GroupBy(parts => parts[0].Trim().ToLowerInvariant()).ToDictionary(group => group.Key, group => group.Last()[1].Trim(), StringComparer.Ordinal);
        private static Style NodeStyle(HtmlNode node, Style style)
        {
            var css = Css(node); var name = node.Name.ToLowerInvariant();
            string? color = css.GetValueOrDefault("color")?.TrimStart('#');
            if (color is not null && !Regex.IsMatch(color, "^[a-fA-F0-9]{6}$", RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100))) color = null;
            var size = css.GetValueOrDefault("font-size"); string? halfPoints = null;
            if (size is not null && (size.EndsWith("pt", StringComparison.Ordinal) || size.EndsWith("px", StringComparison.Ordinal)) && double.TryParse(size[..^2], NumberStyles.Float, CultureInfo.InvariantCulture, out var value) && double.IsFinite(value)) halfPoints = Math.Clamp((int)Math.Round(value * (size.EndsWith("px", StringComparison.Ordinal) ? 1.5 : 2)), 2, 800).ToString(CultureInfo.InvariantCulture);
            return style with { Bold = style.Bold || name is "b" or "strong" or "th" || css.GetValueOrDefault("font-weight") is "bold" or "700" or "800" or "900", Italic = style.Italic || name is "i" or "em" || css.GetValueOrDefault("font-style") == "italic", Underline = style.Underline || name == "u" || css.GetValueOrDefault("text-decoration")?.Contains("underline", StringComparison.Ordinal) == true, Strike = style.Strike || name is "s" or "del" or "strike", Code = style.Code || name is "code" or "pre", Color = color ?? style.Color, Size = halfPoints ?? style.Size, Font = css.GetValueOrDefault("font-family")?.Split(',')[0].Trim(' ', '\'', '"') ?? style.Font, Vertical = name == "sup" ? "superscript" : name == "sub" ? "subscript" : style.Vertical };
        }
        private void AppendBlocks(XElement parent, IEnumerable<HtmlNode> nodes, Style inherited, int depth, int? list, int level)
        {
            XElement? pending = null;
            foreach (var node in nodes)
            {
                Check(depth); if (node.NodeType == HtmlNodeType.Comment || Hidden.Contains(node.Name) || node.Attributes["hidden"] is not null || Css(node).GetValueOrDefault("display") == "none") continue;
                var style = NodeStyle(node, inherited);
                if (node.Name is "ul" or "ol")
                {
                    pending = null; var id = NewNumbering(node.Name == "ol", int.TryParse(Attribute(node, "start"), out var start) ? Math.Clamp(start, 1, 100000) : 1);
                    AppendBlocks(parent, node.ChildNodes, style, depth + 1, id, Math.Min(8, list is null ? level : level + 1)); continue;
                }
                if (node.Name == "table") { pending = null; parent.Add(Table(node, style, depth + 1)); continue; }
                if (node.Name == "hr") { pending = null; parent.Add(new XElement(W + "p", new XElement(W + "pPr", new XElement(W + "pBdr", new XElement(W + "bottom", new XAttribute(W + "val", "single"), new XAttribute(W + "sz", 6), new XAttribute(W + "color", "B8C0CC")))))); continue; }
                if (node.Name == "li")
                {
                    pending = null; var item = new XElement(W + "body");
                    AppendBlocks(item, node.ChildNodes.Where(child => child.Name is not ("ul" or "ol")), style, depth + 1, null, level);
                    var first = item.Elements(W + "p").FirstOrDefault(); if (first is null) { first = new XElement(W + "p"); item.AddFirst(first); }
                    if (list is not null)
                    {
                        var properties = first.Element(W + "pPr"); if (properties is null) { properties = new XElement(W + "pPr"); first.AddFirst(properties); }
                        properties.AddFirst(new XElement(W + "numPr", new XElement(W + "ilvl", new XAttribute(W + "val", level)), new XElement(W + "numId", new XAttribute(W + "val", list))));
                    }
                    parent.Add(item.Elements().ToArray());
                    foreach (var nested in node.ChildNodes.Where(child => child.Name is "ul" or "ol")) AppendBlocks(parent, [nested], style, depth + 1, list, level);
                    continue;
                }
                if (Blocks.Contains(node.Name))
                {
                    pending = null;
                    if (node.Name is "div" or "section" or "article" or "main" or "header" or "footer" or "aside" || node.ChildNodes.Any(child => Blocks.Contains(child.Name) && child.Name is not ("ul" or "ol")))
                    { AppendBlocks(parent, node.ChildNodes, style, depth + 1, list, level); continue; }
                    var paragraph = Paragraph(node, list, level);
                    if (node.Name.Length == 2 && node.Name[0] == 'h' && char.IsAsciiDigit(node.Name[1])) style = style with { Bold = true, Size = ((28 - (node.Name[1] - '1') * 2) * 2).ToString(CultureInfo.InvariantCulture) };
                    Inline(paragraph, node.ChildNodes.Where(child => child.Name is not ("ul" or "ol")), style, depth + 1, node.Name == "pre"); parent.Add(paragraph);
                    foreach (var nested in node.ChildNodes.Where(child => child.Name is "ul" or "ol")) AppendBlocks(parent, [nested], style, depth + 1, list, level);
                }
                else
                {
                    if (node.NodeType == HtmlNodeType.Text && string.IsNullOrWhiteSpace(Text(node)) && pending is null) continue;
                    if (pending is null) { pending = new XElement(W + "p"); parent.Add(pending); }
                    Inline(pending, [node], style, depth + 1, false);
                }
            }
        }
        private XElement Paragraph(HtmlNode node, int? list, int level)
        {
            var properties = new XElement(W + "pPr"); var css = Css(node);
            if (node.Name.Length == 2 && node.Name[0] == 'h' && node.Name[1] is >= '1' and <= '6') properties.Add(new XElement(W + "pStyle", new XAttribute(W + "val", "Heading" + node.Name[1])));
            if (node.Name == "li" && list is not null) properties.Add(new XElement(W + "numPr", new XElement(W + "ilvl", new XAttribute(W + "val", level)), new XElement(W + "numId", new XAttribute(W + "val", list))));
            if (Attribute(node, "dir") == "rtl" || css.GetValueOrDefault("direction") == "rtl") properties.Add(new XElement(W + "bidi"));
            properties.Add(new XElement(W + "spacing", new XAttribute(W + "after", 120)));
            if (node.Name == "blockquote") properties.Add(new XElement(W + "ind", new XAttribute(W + "left", 720)));
            var align = css.GetValueOrDefault("text-align") ?? Attribute(node, "align"); if (align is "left" or "center" or "right" or "justify") properties.Add(new XElement(W + "jc", new XAttribute(W + "val", align == "justify" ? "both" : align)));
            if (node.Name.Length == 2 && node.Name[0] == 'h' && node.Name[1] is >= '1' and <= '6') properties.Add(new XElement(W + "outlineLvl", new XAttribute(W + "val", node.Name[1] - '1')));
            return new XElement(W + "p", properties);
        }
        private void Inline(XElement parent, IEnumerable<HtmlNode> nodes, Style inherited, int depth, bool preserve)
        {
            foreach (var node in nodes)
            {
                Check(depth); if (node.NodeType == HtmlNodeType.Comment || Hidden.Contains(node.Name) || node.Attributes["hidden"] is not null || Css(node).GetValueOrDefault("display") == "none") continue;
                var style = NodeStyle(node, inherited);
                if (node.NodeType == HtmlNodeType.Text)
                {
                    var text = Text(node); if (!preserve) text = Regex.Replace(text, "[\\t\\r\\n ]+", " ", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
                    if (text.Length > 0) parent.Add(Run(text, style));
                }
                else if (node.Name == "br") parent.Add(new XElement(W + "r", new XElement(W + "br")));
                else if (node.Name == "img") AddImage(parent, node);
                else if (node.Name == "a" && Uri.TryCreate(Attribute(node, "href"), UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https" or "mailto")
                {
                    var id = "sourceLink" + nextId++; package.AddRelationship(main, id, R.NamespaceName + "/hyperlink", uri.ToString());
                    var relPath = ArchivePackage.RelationshipsPart(main); var rels = package.Xml(relPath); rels.Root!.Elements().Single(element => element.Attribute("Id")?.Value == id).SetAttributeValue("TargetMode", "External"); package.SetXml(relPath, rels);
                    var link = new XElement(W + "hyperlink", new XAttribute(R + "id", id)); Inline(link, node.ChildNodes, style with { Underline = true, Color = "2563EB" }, depth + 1, preserve); parent.Add(link);
                }
                else if (node.Name == "input" && Attribute(node, "type") == "checkbox") parent.Add(Run(node.Attributes["checked"] is null ? "☐ " : "☑ ", style));
                else Inline(parent, node.ChildNodes, style, depth + 1, preserve || node.Name == "pre");
            }
        }
        private static XElement Run(string text, Style style)
        {
            var properties = new XElement(W + "rPr"); var font = style.Font ?? (style.Code ? "Consolas" : "Calibri");
            properties.Add(new XElement(W + "rFonts", new XAttribute(W + "ascii", font), new XAttribute(W + "hAnsi", font), new XAttribute(W + "eastAsia", "Yu Gothic"), new XAttribute(W + "cs", "Noto Naskh Arabic")));
            if (style.Bold) properties.Add(new XElement(W + "b")); if (style.Italic) properties.Add(new XElement(W + "i")); if (style.Strike) properties.Add(new XElement(W + "strike"));
            if (style.Color is not null) properties.Add(new XElement(W + "color", new XAttribute(W + "val", style.Color)));
            properties.Add(new XElement(W + "sz", new XAttribute(W + "val", style.Size ?? "22")));
            if (style.Underline) properties.Add(new XElement(W + "u", new XAttribute(W + "val", "single"))); if (style.Vertical is not null) properties.Add(new XElement(W + "vertAlign", new XAttribute(W + "val", style.Vertical)));
            var run = new XElement(W + "r", properties); var lines = text.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
            for (var index = 0; index < lines.Length; index++) { if (index > 0) run.Add(new XElement(W + "br")); run.Add(new XElement(W + "t", new XAttribute(XNamespace.Xml + "space", "preserve"), lines[index])); }
            return run;
        }
        private int NewNumbering(bool ordered, int start)
        {
            var id = nextId++; var definition = new XElement(W + "abstractNum", new XAttribute(W + "abstractNumId", id), new XElement(W + "multiLevelType", new XAttribute(W + "val", "multilevel")));
            for (var level = 0; level <= 8; level++) definition.Add(new XElement(W + "lvl", new XAttribute(W + "ilvl", level), new XElement(W + "start", new XAttribute(W + "val", start)), new XElement(W + "numFmt", new XAttribute(W + "val", ordered ? "decimal" : "bullet")), new XElement(W + "lvlText", new XAttribute(W + "val", ordered ? "%" + (level + 1) + "." : "•")), new XElement(W + "lvlJc", new XAttribute(W + "val", "left")), new XElement(W + "pPr", new XElement(W + "ind", new XAttribute(W + "left", 720 * (level + 1)), new XAttribute(W + "hanging", 360)))));
            var firstNum = numbering.Element(W + "num"); if (firstNum is null) numbering.Add(definition); else firstNum.AddBeforeSelf(definition);
            numbering.Add(new XElement(W + "num", new XAttribute(W + "numId", id), new XElement(W + "abstractNumId", new XAttribute(W + "val", id)))); return id;
        }
        private XElement Table(HtmlNode node, Style style, int depth)
        {
            var rows = node.Descendants("tr").Where(row => row.Ancestors("table").FirstOrDefault() == node).ToArray();
            if (rows.Length > 2000) throw new InvalidDataException("Convert at most 2,000 rows per HTML table.");
            int Span(HtmlNode cell) => int.TryParse(Attribute(cell, "colspan"), out var span) ? Math.Clamp(span, 1, 100) : 1;
            var columns = Math.Max(1, rows.Select(row => row.ChildNodes.Where(cell => cell.Name is "td" or "th").Sum(Span)).DefaultIfEmpty(1).Max());
            if (columns > 100) throw new InvalidDataException("Convert at most 100 columns per HTML table.");
            var width = Math.Max(100, 9000 / columns);
            var table = new XElement(W + "tbl", new XElement(W + "tblPr", new XElement(W + "tblW", new XAttribute(W + "w", 0), new XAttribute(W + "type", "auto")), new XElement(W + "tblBorders", new[] { "top", "left", "bottom", "right", "insideH", "insideV" }.Select(name => new XElement(W + name, new XAttribute(W + "val", "single"), new XAttribute(W + "sz", 4), new XAttribute(W + "color", "B8C0CC"))))), new XElement(W + "tblGrid", Enumerable.Range(0, columns).Select(_ => new XElement(W + "gridCol", new XAttribute(W + "w", width)))));
            foreach (var row in rows)
            {
                Check(depth); var target = new XElement(W + "tr"); var count = 0;
                foreach (var cell in row.ChildNodes.Where(cell => cell.Name is "td" or "th"))
                {
                    var span = Span(cell); count += span; var properties = new XElement(W + "tcPr", new XElement(W + "tcW", new XAttribute(W + "w", width * span), new XAttribute(W + "type", "dxa")));
                    if (span > 1) properties.Add(new XElement(W + "gridSpan", new XAttribute(W + "val", span)));
                    if (Attribute(cell, "rowspan") is not ("" or "1")) Warn("HTML table row spans were flattened; review merged table cells.");
                    var output = new XElement(W + "tc", properties); AppendBlocks(output, cell.ChildNodes, NodeStyle(cell, style), depth + 1, null, 0);
                    if (output.Elements().LastOrDefault()?.Name != W + "p") output.Add(new XElement(W + "p")); target.Add(output);
                }
                for (; count < columns; count++) target.Add(new XElement(W + "tc", new XElement(W + "p")));
                table.Add(target);
            }
            if (rows.Length == 0) table.Add(new XElement(W + "tr", new XElement(W + "tc", new XElement(W + "p")))); return table;
        }
        private void AddImage(XElement parent, HtmlNode node)
        {
            var source = Attribute(node, "src"); byte[]? bytes = null;
            try
            {
                if (source.StartsWith("data:image/", StringComparison.OrdinalIgnoreCase))
                {
                    var split = source.IndexOf(','); if (split < 0 || !source[..split].EndsWith(";base64", StringComparison.OrdinalIgnoreCase) || source.Length > 12 * 1024 * 1024) throw new InvalidDataException("Only bounded base64 bitmap data images are supported.");
                    bytes = Convert.FromBase64String(source[(split + 1)..]);
                }
                else if (allowLocalImages && sourcePath.Length > 0 && !Uri.TryCreate(source, UriKind.Absolute, out _) && !Path.IsPathRooted(source) && !source.StartsWith("//", StringComparison.Ordinal))
                {
                    var root = DocumentRecoveryStore.ResolvePhysicalPath(Path.GetDirectoryName(Path.GetFullPath(sourcePath))!);
                    var path = DocumentRecoveryStore.ResolvePhysicalPath(Path.GetFullPath(Path.Combine(root, Uri.UnescapeDataString(source))));
                    if (!path.StartsWith(Path.TrimEndingDirectorySeparator(root) + Path.DirectorySeparatorChar, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal)) throw new IOException("Image path is outside the source folder.");
                    var length = new FileInfo(path).Length; if (length > 8 * 1024 * 1024) throw new IOException("Image is larger than 8 MiB.");
                    using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read); using var output = new MemoryStream(); var buffer = new byte[65536]; int count;
                    while ((count = input.Read(buffer)) > 0) { ct.ThrowIfCancellationRequested(); if (output.Length + count > 8 * 1024 * 1024) throw new IOException("Image is larger than 8 MiB."); output.Write(buffer, 0, count); } bytes = output.ToArray();
                }
                if (bytes is null) { Warn("Some images were omitted. Remote resources are never downloaded; local relative images require the explicit source-folder option."); parent.Add(Run("[" + (Attribute(node, "alt") is { Length: > 0 } alt ? alt : "Image") + "]", new())); return; }
                using var data = SKData.CreateCopy(bytes); using var codec = SKCodec.Create(data) ?? throw new InvalidDataException("Image is not a supported bitmap.");
                if (codec.Info.Width <= 0 || codec.Info.Height <= 0 || (long)codec.Info.Width * codec.Info.Height > 25_000_000) throw new InvalidDataException("Image dimensions exceed the conversion limit.");
                using var bitmap = SKBitmap.Decode(codec); using var image = SKImage.FromBitmap(bitmap); using var png = image.Encode(SKEncodedImageFormat.Png, 100);
                var id = nextId++; var part = "word/media/source-" + id + ".png"; var rid = "sourceImage" + id; package.SetBytes(part, png.ToArray()); package.AddContentType(part, "image/png"); package.AddRelationship(main, rid, R.NamespaceName + "/image", "/" + part);
                var scale = Math.Min(1d, 600d / codec.Info.Width); var width = Math.Max(1, (long)(codec.Info.Width * scale * 9525)); var height = Math.Max(1, (long)(codec.Info.Height * scale * 9525));
                XNamespace wp = "http://schemas.openxmlformats.org/drawingml/2006/wordprocessingDrawing", pic = "http://schemas.openxmlformats.org/drawingml/2006/picture";
                var picture = new XElement(pic + "pic",
                    new XElement(pic + "nvPicPr", new XElement(pic + "cNvPr", new XAttribute("id", id), new XAttribute("name", "Image " + id)), new XElement(pic + "cNvPicPr")),
                    new XElement(pic + "blipFill", new XElement(A + "blip", new XAttribute(R + "embed", rid)), new XElement(A + "stretch", new XElement(A + "fillRect"))),
                    new XElement(pic + "spPr", new XElement(A + "xfrm", new XElement(A + "off", new XAttribute("x", 0), new XAttribute("y", 0)), new XElement(A + "ext", new XAttribute("cx", width), new XAttribute("cy", height))), new XElement(A + "prstGeom", new XAttribute("prst", "rect"), new XElement(A + "avLst"))));
                var inline = new XElement(wp + "inline", new XElement(wp + "extent", new XAttribute("cx", width), new XAttribute("cy", height)),
                    new XElement(wp + "docPr", new XAttribute("id", id), new XAttribute("name", "Image " + id), new XAttribute("descr", Attribute(node, "alt"))),
                    new XElement(A + "graphic", new XElement(A + "graphicData", new XAttribute("uri", pic.NamespaceName), picture)));
                parent.Add(new XElement(W + "r", new XElement(W + "drawing", inline)));
            }
            catch (Exception error) when (error is IOException or ArgumentException or FormatException)
            { Warn("An image could not be embedded: " + error.Message); parent.Add(Run("[" + Attribute(node, "alt") + "]", new())); }
        }
    }

    private static Result ExportWord(byte[] bytes, string target, CancellationToken ct)
    {
        var package = new ArchivePackage(bytes); var main = package.MainPart(); var body = package.Xml(main).Root!.Element(W + "body")!;
        var output = new StringBuilder(); var warnings = new List<string> { "Exported supported main-body Word paragraphs and tables as editable text. Page layout, headers, footers, fields, content controls, comments, tracked-change metadata, hyperlink destinations, detailed list numbering, merged-cell structure and drawings are not reproduced. Review the result." };
        string Escape(string value) => target == "html" ? WebUtility.HtmlEncode(value) : Regex.Replace(value, @"([\\`*_{}\[\]<>|])", @"\$1", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
        string Inline(XElement paragraph)
        {
            var value = new StringBuilder();
            foreach (var run in paragraph.Descendants(W + "r").Where(run => !run.Ancestors(W + "del").Any()))
            {
                var text = Escape(XmlText.ParagraphText(run, W)); var properties = run.Element(W + "rPr");
                if (properties?.Element(W + "b") is { } b && (string?)b.Attribute(W + "val") is not ("0" or "false")) text = target == "html" ? "<strong>" + text + "</strong>" : "**" + text + "**";
                if (properties?.Element(W + "i") is { } i && (string?)i.Attribute(W + "val") is not ("0" or "false")) text = target == "html" ? "<em>" + text + "</em>" : "*" + text + "*";
                value.Append(text);
            }
            return value.ToString();
        }
        foreach (var block in body.Elements())
        {
            ct.ThrowIfCancellationRequested();
            if (block.Name == W + "p")
            {
                var properties = block.Element(W + "pPr"); var style = (string?)properties?.Element(W + "pStyle")?.Attribute(W + "val") ?? "";
                var level = int.TryParse((string?)properties?.Element(W + "outlineLvl")?.Attribute(W + "val"), out var outline) ? outline + 1 : style.StartsWith("Heading", StringComparison.OrdinalIgnoreCase) && int.TryParse(style[7..], out var heading) ? heading : 0;
                var numbered = properties?.Element(W + "numPr") is not null; var text = Inline(block);
                if (target == "html") { var tag = level is >= 1 and <= 6 ? "h" + level : "p"; output.Append('<').Append(tag).Append('>').Append(numbered ? "• " : "").Append(text).Append("</").Append(tag).AppendLine(">"); }
                else output.Append(level is >= 1 and <= 6 ? new string('#', level) + " " : numbered ? "- " : "").Append(text).Append("\n\n");
            }
            else if (block.Name == W + "tbl")
            {
                var rows = block.Elements(W + "tr").Select(row => row.Elements(W + "tc").Select(cell => string.Join(target == "html" ? "<br>" : " ", cell.Elements(W + "p").Select(Inline))).ToArray()).ToArray();
                if (target == "html") { output.AppendLine("<table>"); foreach (var row in rows) output.Append("<tr>").Append(string.Concat(row.Select(cell => "<td>" + cell + "</td>"))).AppendLine("</tr>"); output.AppendLine("</table>"); }
                else for (var index = 0; index < rows.Length; index++) { output.Append("| ").Append(string.Join(" | ", rows[index])).AppendLine(" |"); if (index == 0) output.Append("| ").Append(string.Join(" | ", rows[index].Select(_ => "---"))).AppendLine(" |"); }
                output.AppendLine();
            }
        }
        return new(Encoding.UTF8.GetBytes(target == "html" ? HtmlPage(output.ToString()) : output.ToString()), warnings);
    }
}
