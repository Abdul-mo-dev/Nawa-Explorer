using System.IO.Compression;
using System.Xml.Linq;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Validation;
using Nawa.Documents;
using ProEdit.Controls.Skia;
using ProEdit.Documents;
using ProEdit.Editing;
using ProEdit.OpenXml;
using ProEdit.Primitives;
using ProEdit.Rendering;
using SkiaSharp;

namespace Nawa.Documents.Tests;

/// <summary>Native equivalents of the December 2026 GenOffice paragraph-revision and editor-input regressions.</summary>
public sealed class WordLatestParityTests
{
    private static readonly XNamespace W = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";
    private static readonly XNamespace DateUtc = "http://schemas.microsoft.com/office/word/2023/wordml/word16du";

    [Fact]
    public void WholePictureParagraphRevisionsKeepCanonicalMarkupAndBothImagesOnSave()
    {
        var source = PictureReplacement(); var document = NativeWordDocumentCodec.Load(source);
        Assert.Equal(2, document.Blocks.OfType<RevisionStartBlock>().Count());
        var saved = NativeWordDocumentCodec.Save(document); var xml = ReadXml(saved);
        Assert.Equal(2, xml.Descendants(W + "drawing").Count());
        foreach (var kind in new[] { "del", "ins" })
        {
            var paragraph = Assert.Single(xml.Descendants(W + "p"), p => p.Element(W + kind) is not null);
            var wrapper = paragraph.Element(W + kind)!;
            Assert.Equal("Nawa reviewer", (string?)wrapper.Attribute(W + "author"));
            Assert.Equal("2026-12-11T10:00:00Z", (string?)wrapper.Attribute(DateUtc + "dateUtc"));
            Assert.Equal(kind == "del" ? "91" : "92", (string?)paragraph.Element(W + "pPr")?.Element(W + "rPr")?.Element(W + kind)?.Attribute(W + "id"));
            Assert.Empty(wrapper.Elements(W + "p"));
        }
        AssertValid(saved);
        Assert.Equal(2, NativeWordDocumentCodec.Load(saved).Blocks.OfType<RevisionStartBlock>().Count());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AcceptOrRejectWholeFigureReplacementKeepsOnlyTheChosenFigureAndParagraph(bool accept)
    {
        using var host = Host(NativeWordDocumentCodec.Load(PictureReplacement()));
        Assert.True(await host.CommandRouter.ExecuteAsync(accept ? EditorReviewCommandIds.Changes.AcceptAll : EditorReviewCommandIds.Changes.RejectAll));
        var saved = NativeWordDocumentCodec.Save(host.Document); var xml = ReadXml(saved);
        Assert.Single(xml.Descendants(W + "drawing"));
        Assert.Equal(2, xml.Descendants(W + "body").Single().Elements(W + "p").Count());
        Assert.Empty(xml.Descendants(W + "del")); Assert.Empty(xml.Descendants(W + "ins"));
        var image = host.Document.Blocks.OfType<ParagraphBlock>().SelectMany(p => p.Inlines.OfType<ImageInline>()).Single();
        using var bitmap = SKBitmap.Decode(image.Data);
        Assert.Equal(accept ? SKColors.Blue : SKColors.Red, bitmap.GetPixel(0, 0));
        Assert.Contains("Unchanged paragraph", xml.ToString()); AssertValid(saved);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task DeletedTocParagraphInsideContentControlIsPreservedAndReviewedAsAWhole(bool accept)
    {
        var source = CreateDocument(Paragraph("Old contents entry"), Paragraph("Following text"));
        source = EditXml(source, xml =>
        {
            var paragraph = xml.Descendants(W + "p").First(); MarkParagraph(paragraph, "del", 21, 121);
            paragraph.ReplaceWith(new XElement(W + "sdt", new XElement(W + "sdtPr", new XElement(W + "alias", new XAttribute(W + "val", "Contents")),
                new XElement(W + "id", new XAttribute(W + "val", "321")), new XElement(W + "docPartObj", new XElement(W + "docPartGallery", new XAttribute(W + "val", "Table of Contents")))),
                new XElement(W + "sdtContent", new XElement(paragraph))));
        });
        using var host = Host(NativeWordDocumentCodec.Load(source));
        Assert.Single(host.Document.Blocks.OfType<RevisionStartBlock>());
        var roundTrip = ReadXml(NativeWordDocumentCodec.Save(host.Document));
        Assert.Contains(roundTrip.Descendants(W + "sdt"), sdt => sdt.Descendants(W + "delText").Any(t => t.Value == "Old contents entry"));
        Assert.True(await host.CommandRouter.ExecuteAsync(accept ? EditorReviewCommandIds.Changes.AcceptAll : EditorReviewCommandIds.Changes.RejectAll));
        var saved = NativeWordDocumentCodec.Save(host.Document); var reviewed = ReadXml(saved);
        Assert.Equal(!accept, reviewed.Descendants(W + "t").Any(t => t.Value == "Old contents entry"));
        Assert.Contains(reviewed.Descendants(W + "t"), t => t.Value == "Following text");
        Assert.Empty(reviewed.Descendants(W + "del")); AssertValid(saved);
    }

    [Fact]
    public void PartialParagraphDeletionIsNeverPromotedToAWholeParagraphDeletion()
    {
        var source = CreateDocument(Paragraph("Deleted fragment"));
        source = EditXml(source, xml =>
        {
            var paragraph = xml.Descendants(W + "p").First(); MarkParagraph(paragraph, "del", 41, 141);
            paragraph.Add(new XElement(W + "r", new XElement(W + "t", "Visible text outside the deletion")));
        });
        var document = NativeWordDocumentCodec.Load(source);
        Assert.Empty(document.Blocks.OfType<RevisionStartBlock>());
        Assert.Contains("Visible text outside the deletion", ReadXml(NativeWordDocumentCodec.Save(document)).ToString());
    }

    [Fact]
    public void SecondaryPointerInsideSelectedTableCellsKeepsTheSelectionAndOutsideCollapsesIt()
    {
        var document = new Document(); document.Blocks.Clear(); var table = new TableBlock(); table.Properties.Width = 600;
        table.Properties.ColumnWidths.AddRange([200, 200, 200]); var row = new TableRow();
        foreach (var text in new[] { "First", "Second", "Third" }) { var cell = new TableCell(); cell.Blocks.Add(Paragraph(text)); row.Cells.Add(cell); }
        table.Rows.Add(row); document.Blocks.Add(table);
        using var host = Host(document); var selection = new TextRange(new TextPosition(0, 0), new TextPosition(1, 6));
        host.EditorSession.SetSelection(selection); Assert.Single(host.EditorSession.TableSelections);
        var cells = Assert.Single(host.Layout.Tables).Cells;
        foreach (var cell in cells.Take(2))
        {
            host.HandlePointer(new EditorPointerEvent(EditorPointerKind.Down, cell.Bounds.X + 20, cell.Bounds.Y + 10, EditorPointerButton.Secondary, EditorModifiers.None, 1));
            Assert.Equal(selection, host.EditorSession.Selection);
        }
        var outside = cells[2];
        host.HandlePointer(new EditorPointerEvent(EditorPointerKind.Down, outside.Bounds.X + 20, outside.Bounds.Y + 10, EditorPointerButton.Secondary, EditorModifiers.None, 1));
        Assert.True(host.EditorSession.Selection.IsEmpty); Assert.Equal(2, host.EditorSession.Caret.ParagraphIndex);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void FormattingMarksDistinguishNbspAndTabsWithoutChangingContentOrAdvances(bool rtl)
    {
        const string text = "A B\u00a0C\tD";
        var paragraph = Paragraph(text); paragraph.Properties.Bidi = rtl;
        var document = new Document(); document.Blocks.Clear(); document.DefaultTextStyle.FontSize = 26; document.Blocks.Add(paragraph);
        using var host = Host(document); var line = Assert.Single(host.Layout.Lines); var width = line.Width;
        using var bitmap = new SKBitmap(1200, 1500); using var canvas = new SKCanvas(bitmap); canvas.Clear(SKColors.White);
        host.Renderer.Render(canvas, host.Document, host.Layout, new RenderOptions { ShowCaret = false, ShowInvisibles = true, InvisiblesColor = new DocColor(255, 0, 0), UsePictureCache = false });
        float At(int offset) { host.EditorSession.SetSelection(new TextRange(new TextPosition(0, offset), new TextPosition(0, offset))); Assert.True(host.EditorSession.TryGetCaretPoint(out var point, out _)); return point.X; }
        var spaceX = (At(1) + At(2)) / 2; var nbspX = (At(3) + At(4)) / 2;
        List<int> RedRows(float x) => Enumerable.Range((int)line.Y, (int)Math.Ceiling(line.LineHeight)).Where(y => Enumerable.Range((int)x - 3, 7).Any(px =>
        { var color = bitmap.GetPixel(px, y); return color.Red > 180 && color.Green < 100 && color.Blue < 100; })).ToList();
        var normal = RedRows(spaceX); var nonbreaking = RedRows(nbspX);
        Assert.NotEmpty(normal); Assert.NotEmpty(nonbreaking);
        Assert.True(nonbreaking.Average() < normal.Average() - 3, "NBSP uses the raised degree mark; ordinary spaces use a low dot.");
        var tabStart = At(5); var tabEnd = At(6); var tabLeft = (int)Math.Min(tabStart, tabEnd); var tabRight = (int)Math.Max(tabStart, tabEnd);
        Assert.True(tabRight - tabLeft > 10);
        Assert.True(Enumerable.Range(tabLeft + 2, tabRight - tabLeft - 4).Count(x => RedRows(x).Count > 0) > 6, "A tab arrow is visible across the tab advance.");
        Assert.Equal(text, host.Layout.Lines[0].Text); Assert.Equal(width, host.Layout.Lines[0].Width);
        var saved = ReadXml(NativeWordDocumentCodec.Save(host.Document));
        Assert.Contains('\u00a0', string.Concat(saved.Descendants(W + "t").Select(t => t.Value))); Assert.Single(saved.Descendants(W + "tab"));
        Assert.DoesNotContain('°', string.Concat(saved.Descendants(W + "t").Select(t => t.Value)));
    }

    private static ParagraphBlock Paragraph(string text) { var paragraph = new ParagraphBlock(text); paragraph.Inlines.Add(new RunInline(text)); return paragraph; }
    private static ProEditDocumentHost Host(Document document)
    { var host = new ProEditDocumentHost { IsReadOnly = false }; host.LoadDocument(document); NativeDocumentFonts.Apply(host); host.SetViewport(1200, 1500); host.EditorSession.RefreshLayout(); return host; }
    private static byte[] CreateDocument(params ParagraphBlock[] paragraphs)
    { var document = new Document(); document.Blocks.Clear(); document.Blocks.AddRange(paragraphs); using var stream = new MemoryStream(); new DocxExporter().Save(document, stream); return stream.ToArray(); }
    private static byte[] PictureReplacement()
    {
        ParagraphBlock Figure(SKColor color) { using var bitmap = new SKBitmap(20, 20); bitmap.Erase(color); using var data = bitmap.Encode(SKEncodedImageFormat.Png, 100); var p = new ParagraphBlock(); p.Inlines.Add(new ImageInline(data.ToArray(), 80, 80, "image/png")); return p; }
        return EditXml(CreateDocument(Figure(SKColors.Red), Figure(SKColors.Blue), Paragraph("Unchanged paragraph")), xml =>
        {
            var paragraphs = xml.Descendants(W + "body").Single().Elements(W + "p").ToArray();
            MarkParagraph(paragraphs[0], "del", 11, 91); MarkParagraph(paragraphs[1], "ins", 12, 92);
        });
    }
    private static void MarkParagraph(XElement paragraph, string kind, int id, int markId)
    {
        var properties = paragraph.Element(W + "pPr"); if (properties is null) { properties = new XElement(W + "pPr"); paragraph.AddFirst(properties); }
        var runProperties = properties.Element(W + "rPr"); if (runProperties is null) { runProperties = new XElement(W + "rPr"); properties.Add(runProperties); }
        XAttribute[] Attributes(int identifier) => [new(W + "id", identifier), new(W + "author", "Nawa reviewer"), new(W + "date", "2026-12-11T10:00:00Z"), new(DateUtc + "dateUtc", "2026-12-11T10:00:00Z")];
        runProperties.Add(new XElement(W + kind, Attributes(markId)));
        var contents = paragraph.Elements().Where(element => element.Name != W + "pPr").ToArray(); foreach (var item in contents) item.Remove();
        var wrapper = new XElement(W + kind, Attributes(id), contents);
        if (kind == "del") foreach (var text in wrapper.Descendants(W + "t").ToArray()) text.Name = W + "delText";
        paragraph.Add(wrapper);
    }
    private static XDocument ReadXml(byte[] bytes) { using var input = new MemoryStream(bytes, false); using var archive = new ZipArchive(input); using var part = archive.GetEntry("word/document.xml")!.Open(); return XDocument.Load(part); }
    private static byte[] EditXml(byte[] bytes, Action<XDocument> edit)
    {
        using var input = new MemoryStream(bytes, false); using var archive = new ZipArchive(input); using var output = new MemoryStream();
        using (var result = new ZipArchive(output, ZipArchiveMode.Create, true)) foreach (var entry in archive.Entries)
        {
            using var source = entry.Open(); using var target = result.CreateEntry(entry.FullName).Open();
            if (entry.FullName == "word/document.xml") { var xml = XDocument.Load(source); edit(xml); xml.Save(target); } else source.CopyTo(target);
        }
        return output.ToArray();
    }
    private static void AssertValid(byte[] bytes)
    {
        using var stream = new MemoryStream(bytes, false); using var package = WordprocessingDocument.Open(stream, false);
        var errors = new OpenXmlValidator(DocumentFormat.OpenXml.FileFormatVersions.Microsoft365).Validate(package).Select(error => error.Description + " " + error.Path?.XPath).Take(8).ToArray();
        Assert.True(errors.Length == 0, string.Join('\n', errors));
    }
}
