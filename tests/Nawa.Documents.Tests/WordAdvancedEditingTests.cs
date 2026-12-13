using System.IO.Compression;
using System.Xml.Linq;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Validation;
using Nawa.Documents;
using ProEdit.Controls.Skia;
using ProEdit.Documents;
using ProEdit.Editing;
using ProEdit.Primitives;
using SkiaSharp;

namespace Nawa.Documents.Tests;

public sealed class WordAdvancedEditingTests
{
    private static readonly XNamespace W = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";
    private static readonly XNamespace M = "http://schemas.openxmlformats.org/officeDocument/2006/math";

    [Fact]
    public async Task RibbonReferenceCommandsInsertRealNotesCaptionsAndContentsWithUndo()
    {
        using var host = Host(Paragraph("Reference target")); host.EditorSession.SetSelection(new(new(0, 16), new(0, 16)));
        NativeWordEditingActions.ApplyParagraphStyle(host, "Heading1");
        Assert.True(await host.CommandRouter.ExecuteAsync(EditorReferencesCommandIds.Notes.InsertFootnote)); Assert.Single(host.Document.Footnotes);
        Assert.True(await host.CommandRouter.ExecuteAsync(EditorHomeCommandIds.Editing.Undo)); Assert.Empty(host.Document.Footnotes);
        Assert.True(await host.CommandRouter.ExecuteAsync(EditorReferencesCommandIds.Notes.InsertEndnote)); Assert.Single(host.Document.Endnotes);
        Assert.True(await host.CommandRouter.ExecuteAsync(EditorReferencesCommandIds.Captions.InsertCaption, new EditorCaptionInsertRequest("Figure", "Native caption 日本語")));
        Assert.True(await host.CommandRouter.ExecuteAsync(EditorReferencesCommandIds.TableOfContents.Insert, new EditorTocInsertRequest(3, true, true)));
        Assert.True(await host.CommandRouter.ExecuteAsync(EditorReferencesCommandIds.TableOfContents.Update));
        var bytes = NativeWordDocumentCodec.Save(host.Document); var xml = Xml(bytes, "word/document.xml");
        Assert.Contains("Native caption 日本語", string.Concat(xml.Descendants(W + "t").Select(text => text.Value)));
        var contents = Assert.Single(xml.Descendants(W + "sdt"), control => ((string?)control.Element(W + "sdtPr")?.Element(W + "tag")?.Attribute(W + "val"))?.StartsWith("TOC;", StringComparison.Ordinal) == true);
        Assert.Contains("Reference target", string.Concat(contents.Descendants(W + "t").Select(text => text.Value)));
        AssertValid(bytes);
    }

    [Fact]
    public async Task RibbonFontSpacingAndPageColorCommandsRoundTripInsteadOfOnlyChangingTheirControls()
    {
        using var host = Host(Paragraph("Color and spacing")); host.EditorSession.SetSelection(new(new(0, 0), new(0, 5)));
        Assert.True(await host.CommandRouter.ExecuteAsync(EditorHomeCommandIds.Font.ColorSet, new DocColor(20, 60, 180)));
        Assert.True(await host.CommandRouter.ExecuteAsync(EditorHomeCommandIds.Font.HighlightSet, new DocColor(255, 245, 157)));
        Assert.True(await host.CommandRouter.ExecuteAsync(EditorHomeCommandIds.Paragraph.LineSpacingSet, EditorLineSpacingRequest.FromMultiple(1.5f)));
        Assert.True(await host.CommandRouter.ExecuteAsync(EditorHomeCommandIds.Paragraph.DialogApply, default(EditorParagraphDialogOptions) with { SpacingBefore = 6, SpacingAfter = 12 }));
        NativeWordEditingActions.Run(host, session => { session.Document.SectionProperties.PageBackgroundColor = new DocColor(240, 244, 250); foreach (var section in session.Document.Sections) section.Properties.PageBackgroundColor = new DocColor(240, 244, 250); });
        var bytes = NativeWordDocumentCodec.Save(host.Document); var xml = Xml(bytes, "word/document.xml");
        Assert.Contains(xml.Descendants(W + "color"), color => (string?)color.Attribute(W + "val") == "143CB4");
        Assert.True(xml.Descendants(W + "highlight").Any() || xml.Descendants(W + "shd").Any(), xml.ToString()); Assert.NotEmpty(xml.Descendants(W + "spacing"));
        Assert.Equal(new DocColor(240, 244, 250), NativeWordDocumentCodec.Load(bytes).SectionProperties.PageBackgroundColor);
        AssertValid(bytes); Assert.True(await host.CommandRouter.ExecuteAsync(EditorHomeCommandIds.Editing.Undo)); Assert.Null(host.Document.SectionProperties.PageBackgroundColor);
    }

    [Fact]
    public async Task NativeCommentTextReplyResolveAndDeleteAreRealRoundTrippingUndoableEdits()
    {
        using var host = Host(Paragraph("Selected text 日本語 العربية"));
        host.EditorSession.SetSelection(new(new(0, 0), new(0, 8)));
        NativeWordEditingActions.AddComment(host, "Actual comment 日本語 العربية");
        var root = Assert.Single(host.Document.Comments.Values); Assert.Equal("Actual comment 日本語 العربية", NativeWordEditingActions.CommentText(root));
        Assert.True(await host.CommandRouter.ExecuteAsync(EditorHomeCommandIds.Editing.Undo)); Assert.Empty(host.Document.Comments);
        Assert.True(await host.CommandRouter.ExecuteAsync(EditorHomeCommandIds.Editing.Redo)); root = Assert.Single(host.Document.Comments.Values);
        NativeWordEditingActions.AddComment(host, "A real reply", root.Id); Assert.Equal(2, host.Document.Comments.Count);
        var reply = Assert.Single(host.Document.Comments.Values, comment => comment.ParentId == root.Id);
        NativeWordEditingActions.ResolveComment(host, root.Id); Assert.True(root.IsResolved);
        NativeWordEditingActions.EditComment(host, reply.Id, "Edited reply");
        var bytes = NativeWordDocumentCodec.Save(host.Document); var reopened = NativeWordDocumentCodec.Load(bytes);
        Assert.Equal(2, reopened.Comments.Count); Assert.Contains(reopened.Comments.Values, comment => NativeWordEditingActions.CommentText(comment) == "Edited reply");
        Assert.Contains(Xml(bytes, "word/document.xml").Descendants(W + "commentRangeStart"), element => (string?)element.Attribute(W + "id") == root.Id.ToString()); AssertValid(bytes);
        NativeWordEditingActions.DeleteComment(host, reply.Id); Assert.Single(host.Document.Comments);
        Assert.True(await host.CommandRouter.ExecuteAsync(EditorHomeCommandIds.Editing.Undo)); Assert.Equal(2, host.Document.Comments.Count);
    }

    [Theory]
    [InlineData(ContentControlDataType.CheckBox)]
    [InlineData(ContentControlDataType.Date)]
    [InlineData(ContentControlDataType.DropDownList)]
    [InlineData(ContentControlDataType.ComboBox)]
    public async Task NativeContentControlsAreRealSdtWithPropertiesAndUndo(ContentControlDataType type)
    {
        using var host = Host(Paragraph("Form: ")); host.EditorSession.SetSelection(new(new(0, 6), new(0, 6)));
        var properties = new ContentControlProperties { Alias = "Recipient 日本語", Tag = "recipient", DataType = type, IsChecked = true, FullDate = "2026-12-12T00:00:00Z", DateFormat = "yyyy-MM-dd", SelectedValue = "Arabic" };
        properties.Items.Add(new() { Value = "Arabic", DisplayText = "العربية" }); properties.Items.Add(new() { Value = "Japanese", DisplayText = "日本語" });
        NativeWordEditingActions.InsertContentControl(host, properties, "Value");
        var control = Assert.Single(NativeWordEditingActions.ContentControls(host.Document)); Assert.Equal(type, control.DataType);
        var bytes = NativeWordDocumentCodec.Save(host.Document); var reopened = NativeWordDocumentCodec.Load(bytes);
        var imported = Assert.Single(NativeWordEditingActions.ContentControls(reopened)); Assert.Equal(type, imported.DataType); Assert.Equal("recipient", imported.Tag); AssertValid(bytes);
        Assert.True(await host.CommandRouter.ExecuteAsync(EditorHomeCommandIds.Editing.Undo)); Assert.Empty(NativeWordEditingActions.ContentControls(host.Document));
        Assert.True(await host.CommandRouter.ExecuteAsync(EditorHomeCommandIds.Editing.Redo)); Assert.Single(NativeWordEditingActions.ContentControls(host.Document));
    }

    [Fact]
    public void ClearingImportedControlPropertiesAndChangingItsTypeDoesNotResurrectOldMetadata()
    {
        using var original = Host(Paragraph("Form: ")); original.EditorSession.SetSelection(new(new(0, 6), new(0, 6)));
        NativeWordEditingActions.InsertContentControl(original, new() { Alias = "Old title", Tag = "old", Lock = "sdtLocked", DataType = ContentControlDataType.CheckBox, IsChecked = true }, "Value");
        var bytes = NativeWordDocumentCodec.Save(original.Document);
        using var host = new ProEditDocumentHost { IsReadOnly = false }; host.LoadDocument(NativeWordDocumentCodec.Load(bytes)); NativeDocumentFonts.Apply(host);
        var control = Assert.Single(NativeWordEditingActions.ContentControls(host.Document));
        NativeWordEditingActions.UpdateContentControl(host, control.Id!.Value, new() { DataType = ContentControlDataType.Date, FullDate = "2026-12-12T00:00:00Z", DateFormat = "yyyy-MM-dd" });
        var saved = NativeWordDocumentCodec.Save(host.Document); var properties = Assert.Single(Xml(saved, "word/document.xml").Descendants(W + "sdtPr"));
        Assert.Null(properties.Element(W + "alias")); Assert.Null(properties.Element(W + "tag")); Assert.Null(properties.Element(W + "lock"));
        Assert.Null(properties.Element(XName.Get("checkbox", "http://schemas.microsoft.com/office/word/2010/wordml"))); Assert.NotNull(properties.Element(W + "date")); AssertValid(saved);
    }

    [Fact]
    public async Task NativeStructuredEquationRendersAndSavesRealOmmlWithAnUndoBoundary()
    {
        using var host = Host(Paragraph("Equation: ")); host.EditorSession.SetSelection(new(new(0, 10), new(0, 10)));
        var row = new MathRow(); row.Elements.Add(new MathFraction(new MathRun { Text = "1" }, new MathRun { Text = "2" })); row.Elements.Add(new MathRun { Text = " + " }); row.Elements.Add(new MathRadical(new MathRun { Text = "9" }));
        NativeWordEditingActions.SetEquation(host, row);
        var bytes = NativeWordDocumentCodec.Save(host.Document); var xml = Xml(bytes, "word/document.xml"); Assert.Single(xml.Descendants(M + "f")); Assert.Single(xml.Descendants(M + "rad")); AssertValid(bytes);
        using var pdf = UglyToad.PdfPig.PdfDocument.Open(NativeDocumentRenderer.RenderPdf("docs", bytes, new()));
        Assert.Contains("1", pdf.GetPage(1).Text); Assert.Contains("2", pdf.GetPage(1).Text); Assert.Contains("9", pdf.GetPage(1).Text); Assert.Equal(0, pdf.GetPage(1).NumberOfImages);
        Assert.True(await host.CommandRouter.ExecuteAsync(EditorHomeCommandIds.Editing.Undo)); Assert.Empty(NativeWordEditingActions.Equations(host.Document));
    }

    [Fact]
    public void NativeEquationPaletteSavesSchemaValidStructuredMathForEveryOfferedConstruct()
    {
        using var host = Host(Paragraph("Math")); host.EditorSession.SetSelection(new(new(0, 4), new(0, 4)));
        var row = new MathRow(); row.Elements.AddRange([new MathRun { Text = "a" }, new MathRun { Text = "+b" }]);
        MathElement[] elements = [new MathRun { Text = "x" }, row, new MathFraction(new MathRun { Text = "a" }, new MathRun { Text = "b" }),
            new MathScript(new MathRun { Text = "x" }) { Superscript = new MathRun { Text = "2" } }, new MathRadical(new MathRun { Text = "9" }),
            new MathAccent(new MathRun { Text = "a" }), new MathDelimiter(new MathRow()) { BeginChar = "(", EndChar = ")" },
            new MathNary(new MathRun { Text = "x" }) { Subscript = new MathRun { Text = "i" }, Superscript = new MathRun { Text = "n" } },
            new MathMatrix(new[] { new MathElement[] { new MathRun { Text = "a" }, new MathRun { Text = "b" } }, new MathElement[] { new MathRun { Text = "c" }, new MathRun { Text = "d" } } })];
        foreach (var element in elements) NativeWordEditingActions.SetEquation(host, element);
        var bytes = NativeWordDocumentCodec.Save(host.Document); AssertValid(bytes);
        Assert.Equal(elements.Length, NativeWordEditingActions.Equations(NativeWordDocumentCodec.Load(bytes)).Count);
    }

    [Fact]
    public void SelectedTableShadingAndBordersStayInThatCellAndRender()
    {
        var table = new TableBlock(); table.Properties.Width = 400; table.Properties.ColumnWidths.AddRange([200, 200]); var row = new TableRow();
        foreach (var value in new[] { "Selected", "Unchanged" }) { var cell = new TableCell(); cell.Blocks.Add(Paragraph(value)); row.Cells.Add(cell); } table.Rows.Add(row);
        using var host = Host(table); host.EditorSession.SetSelection(new(new(0, 0), new(0, 1)));
        NativeWordEditingActions.SetTableCells(host, new DocColor(240, 180, 60), true, new BorderLine { Color = new DocColor(30, 60, 180), Thickness = 2 }, true);
        Assert.Equal(new DocColor(240, 180, 60), row.Cells[0].Properties.ShadingColor); Assert.Null(row.Cells[1].Properties.ShadingColor);
        var bytes = NativeWordDocumentCodec.Save(host.Document); var xml = Xml(bytes, "word/document.xml"); var cells = xml.Descendants(W + "tc").ToArray();
        Assert.NotNull(cells[0].Element(W + "tcPr")?.Element(W + "shd")); Assert.Null(cells[1].Element(W + "tcPr")?.Element(W + "shd")); AssertValid(bytes);
        using var bitmap = new SKBitmap(1100, 1400); using var canvas = new SKCanvas(bitmap); canvas.Clear(SKColors.White);
        host.Renderer.Render(canvas, host.Document, host.Layout, new ProEdit.Rendering.RenderOptions { ShowCaret = false, UsePictureCache = false });
        var bounds = host.Layout.Tables[0].Cells[0].Bounds; var color = bitmap.GetPixel((int)bounds.Right - 10, (int)bounds.Bottom - 5);
        Assert.True(color.Red > 200 && color.Green is > 130 and < 210 && color.Blue < 100);
    }

    [Fact]
    public async Task NativePictureCropSizeAndRotationPreserveOriginalImageBytesAndAreUndoable()
    {
        using var bitmap = new SKBitmap(10, 10); bitmap.Erase(SKColors.Red); using var encoded = bitmap.Encode(SKEncodedImageFormat.Png, 100); var source = encoded.ToArray();
        var paragraph = new ParagraphBlock(); var image = new ImageInline(source, 100, 100, "image/png"); paragraph.Inlines.Add(image); using var host = Host(paragraph);
        NativeWordEditingActions.SetImage(host, image.Id, 200, 120, 30, new(.1f, .2f, .3f, .1f));
        var bytes = NativeWordDocumentCodec.Save(host.Document); var reopened = NativeWordDocumentCodec.Load(bytes); var restored = Assert.Single(NativeWordEditingActions.Images(reopened));
        Assert.Equal(source, restored.Data); Assert.Equal(200, restored.Width); Assert.Equal(120, restored.Height); Assert.Equal(30, restored.Rotation); Assert.InRange(restored.Crop!.Left, .099f, .101f); AssertValid(bytes);
        Assert.True(await host.CommandRouter.ExecuteAsync(EditorHomeCommandIds.Editing.Undo)); Assert.Equal(100, Assert.Single(NativeWordEditingActions.Images(host.Document)).Width);
        Assert.Throws<ArgumentException>(() => NativeWordEditingActions.SetImage(host, image.Id, 100, 100, 0, new(.8f, 0, .8f, 0)));
    }
    private static ParagraphBlock Paragraph(string value) { var paragraph = new ParagraphBlock(value); paragraph.Inlines.Add(new RunInline(value)); return paragraph; }
    private static ProEditDocumentHost Host(Block block)
    { var document = new Document(); document.Blocks.Clear(); document.Blocks.Add(block); var host = new ProEditDocumentHost { IsReadOnly = false }; host.LoadDocument(document); NativeDocumentFonts.Apply(host); host.SetViewport(1100, 1400); host.EditorSession.RefreshLayout(); return host; }
    private static XDocument Xml(byte[] bytes, string path) { using var archive = new ZipArchive(new MemoryStream(bytes, false)); using var part = archive.GetEntry(path)!.Open(); return XDocument.Load(part); }
    private static void AssertValid(byte[] bytes)
    { using var package = WordprocessingDocument.Open(new MemoryStream(bytes, false), false); var errors = new OpenXmlValidator(DocumentFormat.OpenXml.FileFormatVersions.Microsoft365).Validate(package).Select(error => error.Description + " " + error.Path?.XPath).Take(8).ToArray(); Assert.True(errors.Length == 0, string.Join('\n', errors)); }
}
