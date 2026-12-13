using System.Text;
using System.Xml.Linq;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Validation;
using ProEdit.Controls.Skia;
using ProEdit.Documents;
using ProEdit.Editing;
using ProEdit.Primitives;
using ProEdit.Rendering;
using SkiaSharp;

namespace Nawa.Documents.Tests;

public sealed class WordInkTests
{
    [Fact]
    public async Task SavedPenAndHighlighterRemainVectorInkWithFallbackAndVisiblePdfPixels()
    {
        using var host = Host("Keep the document text 日本語 العربية");
        var page = host.Layout.Pages[0]; var x = page.Bounds.X + 150; var y = page.Bounds.Y + 200;
        NativeWordInk.Add(host, [new(x, y), new(x + 250, y)], NativeWordInkTool.Pen, "#0000FF", 3);
        NativeWordInk.Add(host, [new(x, y + 70), new(x + 250, y + 70)], NativeWordInkTool.Highlighter, "#FFF100", 12);
        Assert.Equal(2, NativeWordInk.Strokes(host.Document).Count);
        using (var bitmap = Bitmap(host))
        {
            var pen = bitmap.GetPixel((int)x + 100, (int)y); Assert.True(pen.Blue > 230 && pen.Red < 30, $"Saved native vector ink must render blue: {pen}.");
            var highlight = bitmap.GetPixel((int)x + 100, (int)y + 70); Assert.True(highlight.Red > 240 && highlight.Green > 220 && highlight.Blue is > 100 and < 220, $"Native highlighter must be translucent: {highlight}.");
        }
        var version = host.EditorSession.DirtyVersion; var original = host.Document;
        var bytes = NativeWordDocumentCodec.Save(host.Document);
        Assert.Same(original, host.Document); Assert.Equal(version, host.EditorSession.DirtyVersion);
        using (var package = WordprocessingDocument.Open(new MemoryStream(bytes, false), false))
        {
            var errors = new OpenXmlValidator(DocumentFormat.OpenXml.FileFormatVersions.Microsoft365).Validate(package).Select(error => error.Description + " " + error.Path?.XPath).ToArray();
            Assert.True(errors.Length == 0, string.Join('\n', errors));
            Assert.Equal(2, package.MainDocumentPart!.ImageParts.Count(part => part.ContentType == "image/svg+xml"));
            Assert.Equal(2, package.MainDocumentPart.ImageParts.Count(part => part.ContentType == "image/png"));
            Assert.Equal(2, package.MainDocumentPart!.Document!.Descendants().Count(element => element.LocalName == "svgBlip"));
        }
        using var reopened = Host(NativeWordDocumentCodec.Load(bytes));
        Assert.Equal(2, NativeWordInk.Strokes(reopened.Document).Count);
        Assert.All(NativeWordInk.Strokes(reopened.Document), item => Assert.Equal(2, item.Stroke.Points.Count));
        using var pdfImage = SKBitmap.Decode(await PdfRendering.RenderPageAsync(await NativeDocumentRenderer.RenderPdfAsync("docs", bytes), 1, 1000));
        Assert.True(pdfImage.Pixels.Count(pixel => pixel.Blue > 230 && pixel.Red < 30) > 500, "PDF export must contain the saved vector pen.");
        Assert.True(pdfImage.Pixels.Count(pixel => pixel.Red > 240 && pixel.Green > 220 && pixel.Blue is > 100 and < 220) > 1000, "PDF export must retain translucent highlighter pixels.");
        await host.CommandRouter.ExecuteAsync(EditorHomeCommandIds.Editing.Undo); Assert.Single(NativeWordInk.Strokes(host.Document));
        await host.CommandRouter.ExecuteAsync(EditorHomeCommandIds.Editing.Undo); Assert.Empty(NativeWordInk.Strokes(host.Document));
        Assert.Contains("Keep the document text", host.Layout.Lines[0].Text);
        await host.CommandRouter.ExecuteAsync(EditorHomeCommandIds.Editing.Redo); Assert.Single(NativeWordInk.Strokes(host.Document));
    }

    [Fact]
    public async Task AnchorInSecondPageOfLongParagraphSurvivesRepeatedDocxSaveAndReopen()
    {
        using var host = Host(string.Join(' ', Enumerable.Repeat("Paragraph text follows ink through pages.", 500)));
        Assert.True(host.Layout.Pages.Count > 2);
        var lineIndex = Enumerable.Range(0, host.Layout.Lines.Count).First(index => host.Layout.LineIndex.GetPageForLine(index) == 1);
        var line = host.Layout.Lines[lineIndex]; var x = line.X + 80; var y = line.Y + 8;
        var floating = NativeWordInk.Add(host, [new(x, y), new(x + 120, y + 30)], NativeWordInkTool.Pen, "#1234EF", 2);
        var expected = host.Layout.FloatingObjects.Single(value => ReferenceEquals(value.Object, floating));
        Assert.Equal(1, expected.PageIndex); Assert.True(floating.Anchor.AnchorOffset > 0);
        var bytes = NativeWordDocumentCodec.Save(host.Document);
        for (var round = 0; round < 2; round++)
        {
            using var reopened = Host(NativeWordDocumentCodec.Load(bytes));
            var actual = reopened.Layout.FloatingObjects.Single(value => NativeWordInk.TryRead(value.Object.Content as ImageInline, out _));
            Assert.Equal(expected.PageIndex, actual.PageIndex);
            Assert.InRange(Math.Abs(actual.Bounds.X - expected.Bounds.X), 0, .2f);
            Assert.InRange(Math.Abs(actual.Bounds.Y - expected.Bounds.Y), 0, .2f);
            Assert.Equal(floating.Anchor.AnchorOffset, actual.Object.Anchor.AnchorOffset);
            bytes = NativeWordDocumentCodec.Save(reopened.Document);
        }
        // A preceding paragraph moves this paragraph and its attached ink as a unit.
        var old = host.Layout.FloatingObjects.Single().Bounds.Y;
        NativeWordEditingActions.Run(host, session => session.Document.Blocks.Insert(0, Paragraph("New text above the anchored paragraph.")));
        Assert.NotEqual(old, host.Layout.FloatingObjects.Single().Bounds.Y);
        await host.CommandRouter.ExecuteAsync(EditorHomeCommandIds.Editing.Undo);
        Assert.InRange(Math.Abs(host.Layout.FloatingObjects.Single().Bounds.Y - old), 0, .01f);
    }

    [Fact]
    public async Task EraserUsesStrokeGeometryAndNeverRemovesOtherPicturesOrStaleObjects()
    {
        using var host = Host("Ordinary picture and document text stay."); var page = host.Layout.Pages[0]; var x = page.Bounds.X + 150; var y = page.Bounds.Y + 200;
        var paragraph = host.Document.Blocks.OfType<ParagraphBlock>().First();
        var ordinary = new FloatingObject(new ImageInline(Encoding.UTF8.GetBytes("<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"30\" height=\"30\"><rect width=\"30\" height=\"30\" fill=\"red\"/></svg>"), 30, 30, "image/svg+xml"));
        paragraph.FloatingObjects.Add(ordinary); host.EditorSession.RefreshLayout();
        var pen = NativeWordInk.Add(host, [new(x, y), new(x + 100, y + 100)], NativeWordInkTool.Pen, "#0000FF", 3);
        Assert.Same(pen, NativeWordInk.HitTest(host, new(x + 50, y + 50)));
        Assert.Null(NativeWordInk.HitTest(host, new(x, y + 100), 2));
        Assert.Throws<ArgumentException>(() => NativeWordInk.Erase(host, [pen, ordinary])); Assert.Single(NativeWordInk.Strokes(host.Document));
        NativeWordInk.Erase(host, [pen]); Assert.Empty(NativeWordInk.Strokes(host.Document)); Assert.Contains(ordinary, paragraph.FloatingObjects);
        await host.CommandRouter.ExecuteAsync(EditorHomeCommandIds.Editing.Undo); Assert.Single(NativeWordInk.Strokes(host.Document));
        Assert.Throws<ArgumentException>(() => NativeWordInk.Erase(host, [pen])); // Undo replaced the native object identity.
        NativeWordInk.Clear(host); Assert.Empty(NativeWordInk.Strokes(host.Document));
        Assert.Single(NativeWordEditingActions.Images(host.Document));
        await host.CommandRouter.ExecuteAsync(EditorHomeCommandIds.Editing.Undo); Assert.Single(NativeWordInk.Strokes(host.Document));
        Assert.Contains("Ordinary picture", host.Layout.Lines[0].Text);
    }

    [Fact]
    public void InvalidPointsReadOnlyTrackChangesAndForeignSvgFailWithoutMutation()
    {
        using var host = Host("Boundary checks"); var page = host.Layout.Pages[0]; var point = new DocPoint(page.Bounds.X + 120, page.Bounds.Y + 160);
        var version = host.EditorSession.DirtyVersion;
        Assert.Throws<ArgumentException>(() => NativeWordInk.Add(host, [new(float.NaN, 10)], NativeWordInkTool.Pen, "#000000", 2));
        Assert.Throws<ArgumentException>(() => NativeWordInk.Add(host, [point, new(point.X, page.Bounds.Bottom + 1)], NativeWordInkTool.Pen, "#000000", 2));
        Assert.Throws<ArgumentException>(() => NativeWordInk.Add(host, Enumerable.Repeat(point, NativeWordInk.MaximumPoints + 1).ToArray(), NativeWordInkTool.Pen, "#000000", 2));
        Assert.Throws<ArgumentException>(() => NativeWordInk.Add(host, [point], NativeWordInkTool.Pen, "red", 2));
        host.Document.TrackChangesEnabled = true; Assert.Throws<InvalidOperationException>(() => NativeWordInk.Add(host, [point], NativeWordInkTool.Pen, "#000000", 2));
        host.Document.TrackChangesEnabled = false; host.IsReadOnly = true;
        Assert.Throws<DocumentOperationException>(() => NativeWordInk.Add(host, [point], NativeWordInkTool.Pen, "#000000", 2));
        host.IsReadOnly = false; Assert.Empty(NativeWordInk.Strokes(host.Document)); Assert.Equal(version, host.EditorSession.DirtyVersion);
        var dot = NativeWordInk.Add(host, [point], NativeWordInkTool.Pen, "#0000FF", .25f);
        Assert.True(NativeWordInk.TryRead((ImageInline)dot.Content, out var stroke)); Assert.Equal(2, stroke!.Points.Count);
        var data = Encoding.UTF8.GetString(((ImageInline)dot.Content).Data).Replace("<path", "<image href=\"https://example.invalid/image.png\"/><path", StringComparison.Ordinal);
        Assert.False(NativeWordInk.TryRead(new ImageInline(Encoding.UTF8.GetBytes(data), 10, 10, "image/svg+xml"), out _));
        var dtd = "<!DOCTYPE svg [<!ENTITY x SYSTEM 'file:///etc/passwd'>]>" + Encoding.UTF8.GetString(((ImageInline)dot.Content).Data);
        Assert.False(NativeWordInk.TryRead(new ImageInline(Encoding.UTF8.GetBytes(dtd), 10, 10, "image/svg+xml"), out _));
    }
    [Fact]
    public void InkExportClonePreservesZoteroFieldsAndUnrelatedTypedCustomProperties()
    {
        using var source = Host("Citation stays: ");
        var paragraph = source.Document.Blocks.OfType<ParagraphBlock>().Single();
        paragraph.Inlines.AddRange([new FieldStartInline("ADDIN ZOTERO_ITEM CSL_CITATION {\"citationID\":\"kept\"}"), new FieldSeparatorInline(), new RunInline("(Author, 2026)"), new FieldEndInline()]);
        source.Document.Properties.SetCustomProperty("ZOTERO_PREF_1", "<data>日本語 العربية</data>");
        source.Document.Properties.SetCustomProperty("ReviewedCount", "42");
        using var input = new MemoryStream(); input.Write(NativeWordDocumentCodec.Save(source.Document)); input.Position = 0;
        XNamespace custom = "http://schemas.openxmlformats.org/officeDocument/2006/custom-properties";
        XNamespace vt = "http://schemas.openxmlformats.org/officeDocument/2006/docPropsVTypes";
        using (var package = WordprocessingDocument.Open(input, true))
        {
            var part = package.CustomFilePropertiesPart!; XDocument xml; using (var data = part.GetStream()) xml = XDocument.Load(data);
            xml.Descendants(custom + "property").Single(value => (string?)value.Attribute("name") == "ReviewedCount").ReplaceNodes(new XElement(vt + "i4", "42"));
            using var output = part.GetStream(FileMode.Create, FileAccess.Write); xml.Save(output);
        }
        using var host = Host(NativeWordDocumentCodec.Load(input.ToArray()));
        var expected = host.Document.GetParagraph(0).Inlines.OfType<FieldStartInline>().Single().Instruction;
        var page = host.Layout.Pages[0]; NativeWordInk.Add(host, [new(page.Bounds.X + 150, page.Bounds.Y + 250), new(page.Bounds.X + 220, page.Bounds.Y + 250)], NativeWordInkTool.Pen, "#0000FF", 2);
        var saved = NativeWordDocumentCodec.Save(host.Document); var restored = NativeWordDocumentCodec.Load(saved);
        Assert.Equal(expected, restored.GetParagraph(0).Inlines.OfType<FieldStartInline>().Single().Instruction);
        Assert.Equal("<data>日本語 العربية</data>", restored.Properties.CustomProperties["ZOTERO_PREF_1"]);
        using var checkedPackage = WordprocessingDocument.Open(new MemoryStream(saved, false), false);
        using var checkedPart = checkedPackage.CustomFilePropertiesPart!.GetStream(); var checkedXml = XDocument.Load(checkedPart);
        Assert.Equal("42", checkedXml.Descendants(custom + "property").Single(value => (string?)value.Attribute("name") == "ReviewedCount").Element(vt + "i4")!.Value);
        Assert.Single(NativeWordInk.Strokes(restored));
    }
    private static ParagraphBlock Paragraph(string text) { var result = new ParagraphBlock(text); result.Inlines.Add(new RunInline(text)); return result; }
    private static ProEditDocumentHost Host(string text) { var document = new Document(); document.Blocks.Clear(); document.Blocks.Add(Paragraph(text)); return Host(document); }
    private static ProEditDocumentHost Host(Document document)
    { var host = new ProEditDocumentHost { IsReadOnly = false }; host.LoadDocument(document); NativeDocumentFonts.Apply(host); host.SetViewport(1100, 1400); host.EditorSession.RefreshLayout(); return host; }
    private static SKBitmap Bitmap(ProEditDocumentHost host)
    { var image = new SKBitmap(1400, 1600); using var canvas = new SKCanvas(image); canvas.Clear(SKColors.White); host.Renderer.Render(canvas, host.Document, host.Layout, new RenderOptions { ShowCaret = false, UsePictureCache = false }); return image; }
}
