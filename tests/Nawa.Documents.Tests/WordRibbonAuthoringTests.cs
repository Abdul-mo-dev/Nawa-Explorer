using System.IO.Compression;
using System.Xml.Linq;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Validation;
using ProEdit.Controls.Skia;
using ProEdit.Documents;
using ProEdit.Editing;
using ProEdit.Primitives;

namespace Nawa.Documents.Tests;

public sealed class WordRibbonAuthoringTests
{
    private static readonly XNamespace W = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";

    [Fact]
    public async Task ThemeFontsColorsAndBuiltInStylesRoundTripAsRealUndoableDocumentProperties()
    {
        using var host = Host("Report"); var originalTheme = host.Document.Fonts.Theme.HasValues;
        NativeWordAuthoring.ApplyTheme(host, "ion");
        Assert.Equal("Century Gothic", host.Document.Fonts.Theme.Get(DocThemeFont.MinorAscii));
        Assert.Equal(OfficeThemePresets.Color("#4E8542"), host.Document.ThemeColors.Get(DocThemeColor.Accent1));
        Assert.Equal(DocThemeFont.MajorAscii, host.Document.Styles.ParagraphStyles["Heading1"].RunProperties.ThemeFontAscii);
        var bytes = NativeWordDocumentCodec.Save(host.Document); AssertValid(bytes);
        var restored = NativeWordDocumentCodec.Load(bytes);
        Assert.Equal("Century Gothic", restored.Fonts.Theme.Get(DocThemeFont.MinorAscii));
        Assert.Equal(OfficeThemePresets.Color("#4E8542"), restored.ThemeColors.Get(DocThemeColor.Accent1));
        Assert.True(await host.CommandRouter.ExecuteAsync(EditorHomeCommandIds.Editing.Undo)); Assert.Equal(originalTheme, host.Document.Fonts.Theme.HasValues);
        NativeWordAuthoring.ApplyFonts(host, "Times New Roman", "Arial", "Yu Gothic");
        Assert.Equal("Arial", host.Document.Fonts.Theme.Get(DocThemeFont.MinorAscii)); Assert.Equal("Times New Roman", host.Document.Fonts.Theme.Get(DocThemeFont.MajorAscii));
    }

    [Fact]
    public async Task WatermarkAndPageBordersPersistRenderAndRemoveWithoutRemovingOtherHeaderContent()
    {
        using var host = Host("Body report"); host.Document.Header.IsDefined = true; host.Document.Header.Blocks.Add(Paragraph("Original header"));
        NativeWordAuthoring.SetWatermark(host, "DRAFT 日本語", diagonal: false, fontPoints: 36);
        NativeWordAuthoring.SetPageBorder(host, true, new DocColor(30, 80, 150), 2);
        var bytes = NativeWordDocumentCodec.Save(host.Document); AssertValid(bytes);
        var restored = NativeWordDocumentCodec.Load(bytes); Assert.True(restored.SectionProperties.PageBorders?.HasAny == true);
        using (var archive = new ZipArchive(new MemoryStream(bytes, false)))
        {
            var headers = archive.Entries.Where(entry => entry.FullName.StartsWith("word/header", StringComparison.Ordinal) && entry.FullName.EndsWith(".xml", StringComparison.Ordinal)).Select(entry => { using var stream = entry.Open(); return XDocument.Load(stream); }).ToArray();
            Assert.Contains(headers, header => header.Descendants(W + "t").Any(text => text.Value.Contains("DRAFT", StringComparison.Ordinal)));
            Assert.Contains(headers, header => header.Descendants(W + "t").Any(text => text.Value == "Original header"));
        }
        using var pdf = UglyToad.PdfPig.PdfDocument.Open(NativeDocumentRenderer.RenderPdf("docs", bytes, new()));
        Assert.Contains("Body report", pdf.GetPage(1).Text); Assert.Contains("DRAFT", pdf.GetPage(1).Text);
        NativeWordAuthoring.SetWatermark(host, "");
        Assert.Contains(host.Document.Header.Blocks.OfType<ParagraphBlock>(), paragraph => paragraph.Text == "Original header");
        Assert.DoesNotContain(NativeWordEditingActions.Paragraphs(host.Document).SelectMany(paragraph => paragraph.FloatingObjects), floating => floating.Content is ShapeInline { Name: "Nawa text watermark" });
        Assert.True(await host.CommandRouter.ExecuteAsync(EditorHomeCommandIds.Editing.Undo));
        Assert.Contains(NativeWordEditingActions.Paragraphs(host.Document).SelectMany(paragraph => paragraph.FloatingObjects), floating => floating.Content is ShapeInline { Name: "Nawa text watermark" });
    }

    [Fact]
    public async Task CitationCatalogBibliographyAndIndexAreRealFieldsWithSourceMetadataAndUndo()
    {
        using var host = Host("Subject"); host.EditorSession.SetSelection(new(new(0, 0), new(0, 7)));
        NativeWordAuthoring.MarkIndexEntry(host, "Subject"); Assert.StartsWith("Subject", host.Document.GetParagraph(0).Text);
        var source = new CitationSource { Tag = "Study2026", SourceType = "Report", Guid = Guid.NewGuid().ToString("B") };
        source.SetField("Author", "Research Team"); source.SetField("Title", "Native document study"); source.SetField("Year", "2026"); source.SetField("Publisher", "Independent Press"); source.SetField("URL", "https://example.com/study");
        NativeWordAuthoring.SaveCitationSource(host, source); NativeWordAuthoring.InsertCitation(host, source.Tag);
        host.EditorSession.InsertParagraphBreak(); NativeWordAuthoring.InsertBibliography(host); host.EditorSession.InsertParagraphBreak(); NativeWordAuthoring.InsertIndex(host);
        var bytes = NativeWordDocumentCodec.Save(host.Document); AssertValid(bytes);
        var restored = NativeWordDocumentCodec.Load(bytes); var savedSource = restored.CitationSources.FindByTag("Study2026"); Assert.NotNull(savedSource); Assert.Equal("Native document study", savedSource.GetField("Title"));
        var paragraphs = NativeWordEditingActions.Paragraphs(restored).ToArray(); var fields = paragraphs.SelectMany(paragraph => paragraph.Inlines).OfType<FieldStartInline>().Select(field => field.Instruction).ToArray();
        Assert.Contains(fields, instruction => instruction.StartsWith("CITATION Study2026", StringComparison.Ordinal)); Assert.Contains("BIBLIOGRAPHY", fields); Assert.Contains("INDEX", fields); Assert.Contains(fields, instruction => instruction.StartsWith("XE", StringComparison.Ordinal));
        var text = string.Join('\n', paragraphs.Select(paragraph => paragraph.Text)); Assert.Contains("Native document study", text); Assert.Contains("Independent Press", text); Assert.Contains("Subject", text);
        Assert.True(await host.CommandRouter.ExecuteAsync(EditorHomeCommandIds.Editing.Undo)); Assert.DoesNotContain(NativeWordEditingActions.Paragraphs(host.Document).SelectMany(paragraph => paragraph.Inlines).OfType<FieldStartInline>(), field => field.Instruction == "INDEX");
    }

    [Fact]
    public async Task BookmarkAndCrossReferenceCommandsProduceStoredReferenceFields()
    {
        using var host = Host("Bookmark target"); host.EditorSession.SetSelection(new(new(0, 0), new(0, 8)));
        NativeWordAuthoring.InsertBookmark(host, "Target"); Assert.Equal("Bookmark target", host.Document.GetParagraph(0).Text);
        host.EditorSession.MoveDocumentEnd(false); host.EditorSession.InsertParagraphBreak();
        Assert.True(await host.CommandRouter.ExecuteAsync(EditorInsertCommandIds.Links.CrossReference, new EditorCrossReferenceInsertRequest("Target", false, true)));
        var bytes = NativeWordDocumentCodec.Save(host.Document); AssertValid(bytes);
        using var archive = new ZipArchive(new MemoryStream(bytes, false)); using var stream = archive.GetEntry("word/document.xml")!.Open(); var xml = XDocument.Load(stream);
        Assert.Contains(xml.Descendants(W + "bookmarkStart"), bookmark => (string?)bookmark.Attribute(W + "name") == "Target");
        Assert.Contains(xml.Descendants(W + "fldSimple"), field => ((string?)field.Attribute(W + "instr"))?.Contains("REF \"Target\"", StringComparison.Ordinal) == true);
    }

    private static ParagraphBlock Paragraph(string text) { var paragraph = new ParagraphBlock(text); paragraph.Inlines.Add(new RunInline(text)); return paragraph; }
    private static ProEditDocumentHost Host(string text)
    {
        var document = new Document(); document.Blocks.Clear(); document.Blocks.Add(Paragraph(text)); var host = new ProEditDocumentHost { IsReadOnly = false }; host.LoadDocument(document); NativeDocumentFonts.Apply(host); host.SetViewport(1100, 1400); host.EditorSession.RefreshLayout(); return host;
    }
    private static void AssertValid(byte[] bytes)
    {
        using var package = WordprocessingDocument.Open(new MemoryStream(bytes, false), false); var errors = new OpenXmlValidator(DocumentFormat.OpenXml.FileFormatVersions.Microsoft365).Validate(package).Select(error => error.Description + " " + error.Path?.XPath).Take(12).ToArray(); Assert.True(errors.Length == 0, string.Join('\n', errors));
    }
}
