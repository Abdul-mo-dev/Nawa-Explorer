using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using ProEdit.Controls.Skia;
using ProEdit.Documents;
using ProEdit.Editing;
using ProEdit.Html;
using ProEdit.Primitives;

namespace Nawa.Documents;

/// <summary>Document-preserving operations shared by the native Word ribbon and story editors.</summary>
public static partial class NativeWordExperience
{
    public sealed record TablePreset(string Name, string? HeaderFill, string? Band1Fill, string? Band2Fill, string BorderColor);
    public static IReadOnlyList<TablePreset> TablePresets { get; } = [
        new("Grid", null, null, null, "808080"), new("Blue Header", "D9EAF7", null, null, "5B9BD5"),
        new("Blue Banded", "BDD7EE", "DDEBF7", "FFFFFF", "9DC3E6"), new("Gray Banded", "D9E1F2", "E7E6E6", "FFFFFF", "A5A5A5"),
        new("Green Header", "E2F0D9", null, null, "70AD47")];
    public const float DipsPerPoint = 96f / 72f;
    public static float PointsToDips(float points) => points * DipsPerPoint;
    public static float DipsToPoints(float dips) => dips / DipsPerPoint;

    /// <summary>Decode Windows CF_HTML offsets as UTF-8 byte offsets, not UTF-16 character indexes.</summary>
    public static string ClipboardHtml(string value)
    {
        if (value.Length > 8_000_000) throw new ArgumentException("Clipboard HTML exceeds 8 MB.");
        var start = Offset(value, "StartFragment"); var end = Offset(value, "EndFragment");
        if (start >= 0 && end > start)
        {
            var bytes = Encoding.UTF8.GetBytes(value);
            if (end <= bytes.Length) return Encoding.UTF8.GetString(bytes.AsSpan(start, end - start));
        }
        var marker = value.IndexOf("<!--StartFragment-->", StringComparison.OrdinalIgnoreCase);
        var last = value.IndexOf("<!--EndFragment-->", StringComparison.OrdinalIgnoreCase);
        if (marker >= 0 && last > marker) return value[(marker + 20)..last];
        var html = value.IndexOf('<'); return html < 0 ? value : value[html..];
    }
    /// <summary>Keep the HTML head because Office puts referenced clipboard style rules outside the selected fragment.</summary>
    public static string ClipboardDocumentHtml(string value)
    {
        if (value.Length > 8_000_000) throw new ArgumentException("Clipboard HTML exceeds 8 MB.");
        var start = Offset(value, "StartHTML"); var end = Offset(value, "EndHTML");
        if (start >= 0 && end > start)
        {
            var bytes = Encoding.UTF8.GetBytes(value);
            if (end <= bytes.Length) return Encoding.UTF8.GetString(bytes.AsSpan(start, end - start));
        }
        if (Offset(value, "StartFragment") >= 0) return ClipboardHtml(value);
        var html = value.IndexOf('<'); return html < 0 ? value : value[html..];
    }
    private static int Offset(string html, string key)
    {
        var match = Regex.Match(html[..Math.Min(html.Length, 1024)], @"(?m)^" + key + @":\s*(\d+)", RegexOptions.CultureInvariant);
        return match.Success && int.TryParse(match.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var value) ? value : -1;
    }
    public static string WindowsClipboardHtml(string fragment)
    {
        const string prefix = "<html><body><!--StartFragment-->";
        const string suffix = "<!--EndFragment--></body></html>";
        const string template = "Version:1.0\r\nStartHTML:{0:D10}\r\nEndHTML:{1:D10}\r\nStartFragment:{2:D10}\r\nEndFragment:{3:D10}\r\n";
        var headerBytes = Encoding.UTF8.GetByteCount(string.Format(CultureInfo.InvariantCulture, template, 0, 0, 0, 0));
        var start = headerBytes + Encoding.UTF8.GetByteCount(prefix);
        var end = start + Encoding.UTF8.GetByteCount(fragment);
        return string.Format(CultureInfo.InvariantCulture, template, headerBytes, end + Encoding.UTF8.GetByteCount(suffix), start, end) + prefix + fragment + suffix;
    }

    public static ClipboardContent ImportClipboardHtml(string html)
    {
        var fragment = ClipboardDocumentHtml(html);
        // The converter is offline. Strip active content and external resource URLs before parsing;
        // embedded data images remain available without reading arbitrary local paths.
        var source = new HtmlAgilityPack.HtmlDocument(); source.LoadHtml(fragment);
        foreach (var node in source.DocumentNode.SelectNodes("//script|//iframe|//object|//embed|//link|//meta|//base")?.ToArray() ?? []) node.Remove();
        foreach (var node in source.DocumentNode.Descendants().ToArray())
        {
            foreach (var attribute in node.Attributes.Where(a => a.Name.StartsWith("on", StringComparison.OrdinalIgnoreCase)).ToArray()) node.Attributes.Remove(attribute);
            if (node.Name.Equals("img", StringComparison.OrdinalIgnoreCase) && !node.GetAttributeValue("src", "").StartsWith("data:image/", StringComparison.OrdinalIgnoreCase)) node.Remove();
        }
        // ProEdit's HTML text/script segmentation drops ordinary spaces between
        // Latin and CJK text inside one run. Carry those already-collapsed HTML
        // spaces through import as text, then restore them on the same rich runs.
        // Keep CSS and preformatted text untouched; neither uses HTML collapsing.
        var spaceToken = "NawaClipboardSpace" + Guid.NewGuid().ToString("N");
        foreach (var text in source.DocumentNode.Descendants().OfType<HtmlAgilityPack.HtmlTextNode>())
        {
            if (text.Ancestors().Any(node => node.Name.Equals("style", StringComparison.OrdinalIgnoreCase) || node.Name.Equals("pre", StringComparison.OrdinalIgnoreCase))) continue;
            text.Text = Regex.Replace(text.Text, @"(?<=\S)[ \t\r\n]+(?=\S)", spaceToken, RegexOptions.CultureInvariant);
        }
        var document = HtmlDocumentConverter.FromHtml(source.DocumentNode.OuterHtml.AsSpan(), new HtmlOptions { AllowScripts = false, AllowStyles = true });
        foreach (var run in NativeWordEditingActions.Paragraphs(document).SelectMany(paragraph => paragraph.Inlines).OfType<RunInline>())
        {
            var text = run.GetText(); if (!text.Contains(spaceToken, StringComparison.Ordinal)) continue;
            run.Text.Delete(0, run.Text.Length); run.Text.Insert(0, text.Replace(spaceToken, " ", StringComparison.Ordinal));
        }
        return ClipboardDocumentConverter.FromDocument(document);
    }
    public static string ExportClipboardHtml(ClipboardContent content) => HtmlDocumentConverter.ToHtml(ClipboardDocumentConverter.ToDocument(content), new HtmlOptions { AllowScripts = false, AllowStyles = true });

    public static Document CreateStoryDocument(Document source, IReadOnlyList<Block> blocks)
    {
        var result = DocumentClone.Clone(source);
        result.Blocks.Clear();
        foreach (var block in blocks) result.Blocks.Add(DocumentClone.CloneBlock(block));
        if (result.Blocks.Count == 0) result.Blocks.Add(new ParagraphBlock());
        foreach (var story in new[] { result.Header, result.Footer, result.FirstHeader, result.FirstFooter, result.EvenHeader, result.EvenFooter }
            .Concat(result.Sections.SelectMany(section => new[] { section.Header, section.Footer, section.FirstHeader, section.FirstFooter, section.EvenHeader, section.EvenFooter })))
        { story.Blocks.Clear(); story.IsDefined = false; }
        result.SectionProperties.MarginLeft = result.SectionProperties.MarginRight = 8;
        result.SectionProperties.MarginTop = result.SectionProperties.MarginBottom = 4;
        result.SectionProperties.HeaderOffset = result.SectionProperties.FooterOffset = 0;
        return result;
    }

    /// <summary>Keep the definitions referenced by rich header, footer and shape content with its owning document.</summary>
    public static void CopyStoryResources(Document source, Document target)
    {
        var styles = DocumentClone.CloneStyles(source.Styles);
        foreach (var pair in styles.ParagraphStyles) target.Styles.ParagraphStyles[pair.Key] = pair.Value;
        foreach (var pair in styles.CharacterStyles) target.Styles.CharacterStyles[pair.Key] = pair.Value;
        foreach (var pair in styles.TableStyles) target.Styles.TableStyles[pair.Key] = pair.Value;
        foreach (var pair in source.ListDefinitions) target.ListDefinitions[pair.Key] = pair.Value.Clone();
        foreach (var pair in source.Footnotes) target.Footnotes[pair.Key] = DocumentClone.CloneFootnoteDefinition(pair.Value);
        foreach (var pair in source.Endnotes) target.Endnotes[pair.Key] = DocumentClone.CloneEndnoteDefinition(pair.Value);
        foreach (var pair in source.Comments) target.Comments[pair.Key] = DocumentClone.CloneCommentDefinition(pair.Value);
        foreach (var pair in DocumentClone.CloneFonts(source.Fonts).FontTable) target.Fonts.FontTable[pair.Key] = pair.Value;
        foreach (var citation in source.CitationSources.Sources)
        {
            var existing = target.CitationSources.Sources.FindIndex(item => item.Tag == citation.Tag);
            if (existing >= 0) target.CitationSources.Sources[existing] = citation.Clone();
            else target.CitationSources.Sources.Add(citation.Clone());
        }
    }

    public static void ApplyList(ProEditDocumentHost host, ListKind kind, string marker, ListNumberFormat format = ListNumberFormat.Decimal, int start = 1, bool multilevel = false)
    {
        if (start < 1 || start > 32767) throw new ArgumentOutOfRangeException(nameof(start));
        NativeWordEditingActions.Run(host, session =>
        {
            var id = session.Document.ListDefinitions.Count == 0 ? 1 : session.Document.ListDefinitions.Keys.Max() + 1;
            var definition = new ListDefinition(id);
            for (var level = 0; level < (multilevel ? 9 : 1); level++)
                definition.Levels[level] = new ListLevelDefinition(level)
                {
                    Format = kind == ListKind.Bullet ? ListNumberFormat.Bullet : format,
                    BulletSymbol = kind == ListKind.Bullet ? marker : null,
                    LevelText = kind == ListKind.Bullet ? marker : multilevel ? string.Join(".", Enumerable.Range(1, level + 1).Select(n => "%" + n)) + "." : marker,
                    StartAt = start, LeftIndent = 24 * (level + 1), HangingIndent = 18, TabStop = 24 * (level + 1)
                };
            if (kind != ListKind.None) session.Document.ListDefinitions[id] = definition;
            var selected = session.Selection.Normalize();
            var first = selected.IsEmpty ? session.Caret.ParagraphIndex : selected.Start.ParagraphIndex;
            var last = selected.IsEmpty ? first : selected.End.ParagraphIndex;
            if (!selected.IsEmpty && selected.End.Offset == 0 && last > first) last--;
            for (var i = first; i <= last && i < session.Document.ParagraphCount; i++)
            {
                var paragraph = session.Document.GetParagraph(i);
                paragraph.ListInfo = kind == ListKind.None ? null : new ListInfo(kind, multilevel ? paragraph.ListInfo?.Level ?? 0 : 0, id);
            }
        });
    }

    public static FloatingObject? SelectedFloating(ProEditDocumentHost host)
    {
        var id = host.EditorSession.SelectedFloatingObjectId;
        return id is null ? null : NativeWordEditingActions.Paragraphs(host.Document).SelectMany(p => p.FloatingObjects).FirstOrDefault(item => item.Id == id);
    }
    public static void ApplyTablePreset(ProEditDocumentHost host, TablePreset preset)
    {
        NativeWordEditingActions.Run(host, session =>
        {
            var table = session.Document.GetParagraphLocation(session.Caret.ParagraphIndex).Table ?? throw new InvalidOperationException("Place the caret in a table first.");
            table.StyleId = null;
            var border = new BorderLine { Color = OfficeThemePresets.Color(preset.BorderColor), Style = DocBorderStyle.Single, Thickness = PointsToDips(.5f) };
            for (var row = 0; row < table.Rows.Count; row++)
                foreach (var cell in table.Rows[row].Cells)
                {
                    var fill = row == 0 ? preset.HeaderFill : row % 2 == 0 ? preset.Band2Fill : preset.Band1Fill;
                    cell.Properties.ShadingColor = fill is null ? null : OfficeThemePresets.Color(fill);
                    cell.Properties.Borders.Top = border.Clone(); cell.Properties.Borders.Bottom = border.Clone(); cell.Properties.Borders.Left = border.Clone(); cell.Properties.Borders.Right = border.Clone();
                }
        });
    }
    public static Inline? SelectedInline(ProEditDocumentHost host)
    {
        if (SelectedFloating(host) is { } floating) return floating.Content;
        var range = host.EditorSession.Selection.Normalize();
        if (range.IsEmpty || range.Start.ParagraphIndex != range.End.ParagraphIndex || range.End.Offset - range.Start.Offset != 1) return null;
        var paragraph = host.Document.GetParagraph(range.Start.ParagraphIndex); var offset = 0;
        foreach (var item in paragraph.Inlines)
        {
            var length = item is RunInline run ? run.Text.Length : 1;
            if (offset == range.Start.Offset && length == 1) return item is ImageInline or ShapeInline or ChartInline ? item : null;
            offset += length;
        }
        return null;
    }
}
