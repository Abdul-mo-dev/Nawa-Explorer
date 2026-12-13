using System.Text.RegularExpressions;
using ProEdit.Controls.Skia;
using ProEdit.Documents;
using ProEdit.Editing;
using ProEdit.Primitives;

namespace Nawa.Documents;

/// <summary>Undoable document-wide design and reference operations used by the native ribbon.</summary>
public static class NativeWordAuthoring
{
    internal const string WatermarkName = "Nawa text watermark";
    internal sealed record Watermark(string Text, float FontPoints, string Font, DocColor Color, float Rotation, float Width = 620, float Height = 144);
    private static readonly (string Key, DocThemeColor Color)[] Colors = [("dk1", DocThemeColor.Dark1), ("lt1", DocThemeColor.Light1), ("dk2", DocThemeColor.Dark2), ("lt2", DocThemeColor.Light2), ("accent1", DocThemeColor.Accent1), ("accent2", DocThemeColor.Accent2), ("accent3", DocThemeColor.Accent3), ("accent4", DocThemeColor.Accent4), ("accent5", DocThemeColor.Accent5), ("accent6", DocThemeColor.Accent6), ("hlink", DocThemeColor.Hyperlink), ("folHlink", DocThemeColor.FollowedHyperlink)];
    public static void ApplyTheme(ProEditDocumentHost host, string presetId, bool fonts = true, bool colors = true)
    {
        var theme = OfficeThemePresets.Get(presetId);
        if (!fonts && !colors) throw new ArgumentException("Choose fonts, colors, or both.");
        NativeWordEditingActions.Run(host, session =>
        {
            if (fonts) ApplyFonts(session.Document, theme.HeadingFont, theme.BodyFont, theme.EastAsianFont);
            if (colors)
            {
                foreach (var (key, color) in Colors) session.Document.ThemeColors.Set(color, OfficeThemePresets.Color(theme.Colors[key]));
                session.Document.DefaultTextStyle.ThemeColor = DocThemeColor.Dark1;
                foreach (var style in session.Document.Styles.ParagraphStyles.Values.Where(style => style.Id.StartsWith("Heading", StringComparison.Ordinal))) { style.RunProperties.Color = null; style.RunProperties.ThemeColor = DocThemeColor.Accent1; }
            }
        });
    }
    public static void ApplyFonts(ProEditDocumentHost host, string heading, string body, string eastAsia)
    {
        foreach (var value in new[] { heading, body, eastAsia }) if (string.IsNullOrWhiteSpace(value) || value.Length > 100 || value.Any(char.IsControl)) throw new ArgumentException("Enter font family names of 1–100 characters.");
        NativeWordEditingActions.Run(host, session => ApplyFonts(session.Document, heading.Trim(), body.Trim(), eastAsia.Trim()));
    }
    private static void ApplyFonts(Document document, string heading, string body, string eastAsia)
    {
        NativeWordStyles.Ensure(document);
        foreach (var slot in new[] { DocThemeFont.MajorAscii, DocThemeFont.MajorHighAnsi }) document.Fonts.Theme.Set(slot, heading);
        foreach (var slot in new[] { DocThemeFont.MinorAscii, DocThemeFont.MinorHighAnsi }) document.Fonts.Theme.Set(slot, body);
        foreach (var slot in new[] { DocThemeFont.MajorEastAsia, DocThemeFont.MinorEastAsia }) document.Fonts.Theme.Set(slot, eastAsia);
        foreach (var slot in new[] { DocThemeFont.MajorBidi, DocThemeFont.MinorBidi }) document.Fonts.Theme.Set(slot, "Noto Naskh Arabic");
        document.DefaultTextStyle.FontFamily = document.DefaultTextStyle.FontFamilyAscii = document.DefaultTextStyle.FontFamilyHighAnsi = body; document.DefaultTextStyle.FontFamilyEastAsia = eastAsia;
        document.DefaultTextStyle.ThemeFontAscii = DocThemeFont.MinorAscii; document.DefaultTextStyle.ThemeFontHighAnsi = DocThemeFont.MinorHighAnsi; document.DefaultTextStyle.ThemeFontEastAsia = DocThemeFont.MinorEastAsia;
        foreach (var id in NativeWordStyles.Names)
        {
            var style = document.Styles.ParagraphStyles[id].RunProperties; var major = id == "Title" || id.StartsWith("Heading", StringComparison.Ordinal);
            style.FontFamily = style.FontFamilyAscii = style.FontFamilyHighAnsi = major ? heading : body; style.FontFamilyEastAsia = eastAsia; style.FontFamilyComplexScript = "Noto Naskh Arabic";
            style.ThemeFontAscii = major ? DocThemeFont.MajorAscii : DocThemeFont.MinorAscii; style.ThemeFontHighAnsi = major ? DocThemeFont.MajorHighAnsi : DocThemeFont.MinorHighAnsi; style.ThemeFontEastAsia = major ? DocThemeFont.MajorEastAsia : DocThemeFont.MinorEastAsia; style.ThemeFontComplexScript = major ? DocThemeFont.MajorBidi : DocThemeFont.MinorBidi;
        }
    }
    public static void SetPageBorder(ProEditDocumentHost host, bool enabled, DocColor color, float width = 1)
    {
        if (!float.IsFinite(width) || width is <= 0 or > 20) throw new ArgumentException("Choose a border width greater than zero and at most 20 pixels.");
        var line = new BorderLine { Color = color, Thickness = width, Spacing = 12 };
        NativeWordEditingActions.Run(host, session =>
        {
            foreach (var section in session.Document.Sections.Select(section => section.Properties).Prepend(session.Document.SectionProperties).Distinct())
                section.PageBorders = enabled ? new PageBorders { Top = line.Clone(), Bottom = line.Clone(), Left = line.Clone(), Right = line.Clone(), OffsetFrom = PageBorderOffset.Text, Display = PageBorderDisplay.AllPages, ZOrder = PageBorderZOrder.Back } : null;
        });
    }
    public static void SetWatermark(ProEditDocumentHost host, string text, bool diagonal = true, float fontPoints = 48, string color = "#C7CBD1")
    {
        if (text.Length > 200 || text.Any(char.IsControl) || !float.IsFinite(fontPoints) || fontPoints is < 8 or > 120) throw new ArgumentException("Use up to 200 watermark characters and a size of 8–120 points.");
        var shade = OfficeThemePresets.Color(color);
        NativeWordEditingActions.Run(host, session =>
        {
            var headers = session.Document.Sections.SelectMany(section => new[] { section.Header, section.FirstHeader, section.EvenHeader }).Concat([session.Document.Header, session.Document.FirstHeader, session.Document.EvenHeader]).Distinct().ToArray();
            foreach (var header in headers)
            {
                foreach (var paragraph in header.Blocks.OfType<ParagraphBlock>().ToArray())
                {
                    var removed = paragraph.FloatingObjects.RemoveAll(floating => floating.Content is ShapeInline { Name: WatermarkName });
                    if (removed > 0 && paragraph.Inlines.Count == 0 && paragraph.FloatingObjects.Count == 0 && string.IsNullOrEmpty(paragraph.Text)) header.Blocks.Remove(paragraph);
                }
                if (string.IsNullOrWhiteSpace(text)) continue;
                AttachWatermark(header, new(text, fontPoints, "Arial", shade, diagonal ? 315 : 0, 620, Math.Max(100, fontPoints * 3)));
            }
        });
    }
    internal static void AttachWatermark(HeaderFooter header, Watermark watermark)
    {
        var paragraphText = new ParagraphBlock(watermark.Text); paragraphText.Properties.Alignment = ParagraphAlignment.Center;
        paragraphText.Inlines.Add(new RunInline(watermark.Text, new TextStyleProperties { FontFamily = watermark.Font, FontSize = watermark.FontPoints * 96 / 72, Color = watermark.Color }));
        var box = new ShapeTextBox(); box.Blocks.Add(paragraphText); box.Properties.VerticalAlignment = ShapeTextVerticalAlignment.Center;
        var shape = new ShapeInline(watermark.Width, watermark.Height, new ShapeProperties { PresetGeometry = "rect", Fill = new ShapeNoFill(), Outline = new BorderLine { Thickness = 0 }, Rotation = watermark.Rotation }, box, WatermarkName);
        var floating = new FloatingObject(shape); floating.Anchor.HorizontalReference = FloatingHorizontalReference.Page; floating.Anchor.VerticalReference = FloatingVerticalReference.Page;
        floating.Anchor.HorizontalAlignment = FloatingHorizontalAlignment.Center; floating.Anchor.VerticalAlignment = FloatingVerticalAlignment.Center; floating.Anchor.WrapStyle = FloatingWrapStyle.None; floating.Anchor.BehindText = true; floating.Anchor.AllowOverlap = true;
        var paragraph = new ParagraphBlock(); paragraph.FloatingObjects.Add(floating); header.Blocks.Add(paragraph); header.IsDefined = true;
    }
    public static void SaveCitationSource(ProEditDocumentHost host, CitationSource source, bool replace = false)
    {
        if (!Regex.IsMatch(source.Tag ?? "", "^[A-Za-z][A-Za-z0-9_-]{0,79}$", RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100))) throw new ArgumentException("Source tags must start with a letter and contain at most 80 letters, numbers, underscores or hyphens.");
        if (string.IsNullOrWhiteSpace(source.GetField("Title"))) throw new ArgumentException("Enter a source title.");
        if (source.Fields.Count > 40 || source.Fields.Values.Any(value => value.Length > 4000 || value.Contains('\0'))) throw new ArgumentException("Source fields are too long.");
        var copy = source.Clone();
        NativeWordEditingActions.Run(host, session =>
        {
            var catalog = session.Document.CitationSources; var existing = catalog.FindByTag(copy.Tag);
            if (existing is not null && !replace) throw new ArgumentException("That source tag already exists. Select the source to update it.");
            if (existing is null && catalog.Sources.Count >= 1000) throw new ArgumentException("This editor supports at most 1,000 citation sources per document.");
            if (existing is not null) catalog.Sources.Remove(existing); catalog.Sources.Add(copy); session.Document.CitationStyle = "APA";
        });
    }
    public static void InsertCitation(ProEditDocumentHost host, string tag)
    {
        if (host.Document.CitationSources.FindByTag(tag) is null) throw new ArgumentException("Choose a saved source first.");
        InsertField(host, "CITATION " + tag, tag);
    }
    public static void InsertBibliography(ProEditDocumentHost host)
    {
        if (host.Document.CitationSources.Sources.Count == 0) throw new ArgumentException("Add citation sources before inserting a bibliography.");
        InsertField(host, "BIBLIOGRAPHY", "Bibliography");
    }
    public static void MarkIndexEntry(ProEditDocumentHost host, string term)
    {
        if (string.IsNullOrWhiteSpace(term) || term.Length > 200 || term.Any(char.IsControl) || term.Contains('"') || term.Contains('\\')) throw new ArgumentException("Use a nonempty index term of at most 200 characters without quotes or backslashes.");
        InsertField(host, "XE \"" + term.Trim() + "\"", "", afterSelection: true);
    }
    public static void InsertIndex(ProEditDocumentHost host)
    {
        if (!NativeWordEditingActions.Paragraphs(host.Document).SelectMany(paragraph => paragraph.Inlines).OfType<FieldStartInline>().Any(field => (field.Definition ?? FieldInstructionParser.Parse(field.Instruction))?.Kind == FieldKind.IndexEntry)) throw new ArgumentException("Mark at least one index entry before inserting the index.");
        InsertField(host, "INDEX", "Index");
    }
    public static void InsertBookmark(ProEditDocumentHost host, string name)
    {
        if (!Regex.IsMatch(name, "^[A-Za-z_][A-Za-z0-9_]{0,39}$", RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100))) throw new ArgumentException("Bookmark names need 1–40 letters, numbers or underscores, and must start with a letter or underscore.");
        var markers = NativeWordEditingActions.Paragraphs(host.Document).SelectMany(paragraph => paragraph.Inlines).OfType<BookmarkStartInline>().ToArray();
        if (markers.Any(marker => marker.Name == name)) throw new ArgumentException("That bookmark name is already used.");
        var id = checked(markers.Select(marker => marker.Id).DefaultIfEmpty(0).Max() + 1);
        NativeWordEditingActions.Run(host, session =>
        {
            var range = session.Selection.Normalize();
            // Insert zero-width boundaries at collapsed caret positions. Passing
            // the selected range to InsertInlines would replace its text.
            session.SetSelection(new(range.End, range.End)); session.InsertInlines([new BookmarkEndInline(id)]);
            session.SetSelection(new(range.Start, range.Start)); session.InsertInlines([new BookmarkStartInline(id, name)]);
        });
    }
    private static void InsertField(ProEditDocumentHost host, string instruction, string fallback, bool afterSelection = false)
    {
        NativeWordEditingActions.Run(host, session =>
        {
            if (afterSelection) { var end = session.Selection.Normalize().End; session.SetSelection(new(end, end)); }
            var field = new FieldStartInline(instruction) { Definition = FieldInstructionParser.Parse(instruction), IsDirty = true };
            session.InsertInlines([field, new FieldSeparatorInline(), new RunInline(fallback), new FieldEndInline()]); session.RefreshLayout();
            DocumentFieldUpdater.UpdateFields(session.Document, session.Layout, null, false);
        });
    }
}
