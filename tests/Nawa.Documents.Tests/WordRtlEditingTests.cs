using System.Text;
using Nawa.Documents;
using ProEdit.Controls.Skia;
using ProEdit.Documents;
using ProEdit.Editing;
using ProEdit.Primitives;
using ProEdit.Rendering;
using SkiaSharp;
using UglyToad.PdfPig.Content;

namespace Nawa.Documents.Tests;

public sealed class WordRtlEditingTests
{
    [Theory]
    [InlineData("العربية English 日本語", false, false)]
    [InlineData("العربية 日本語 English", false, false)]
    [InlineData("العربية English 日本語", true, false)]
    [InlineData("العربية 日本語 English", true, false)]
    [InlineData("العربية English 日本語", true, true)]
    [InlineData("العربية 日本語 English", true, true)]
    public void NativePdfPreservesBaseRtlVisualOrderAndRealGlyphs(string text, bool explicitRtl, bool table)
    {
        using var host = CreateHost(text, explicitRtl ? true : null, table);
        using var pdf = UglyToad.PdfPig.PdfDocument.Open(RenderPdf(host));
        var page = Assert.Single(pdf.GetPages());
        var arabic = page.Letters.Where(letter => letter.Value.EnumerateRunes().Any(IsArabic)).ToArray();
        var english = page.Letters.Where(letter => letter.Value.Any(char.IsAsciiLetter)).ToArray();
        var japanese = page.Letters.Where(letter => letter.Value.Normalize(NormalizationForm.FormKC).Any(c => "日本語".Contains(c))).ToArray();
        Assert.NotEmpty(arabic); Assert.Equal(7, english.Length); Assert.Equal(3, japanese.Length);
        Assert.True(arabic.Max(letter => letter.BoundingBox.Width) > 2);
        Assert.True(arabic.Min(letter => letter.BoundingBox.Left) >= Math.Max(Right(english), Right(japanese)) - .5,
            "The initial Arabic run belongs at the right edge of the RTL paragraph.");
        if (text.IndexOf("English", StringComparison.Ordinal) < text.IndexOf("日本語", StringComparison.Ordinal))
            Assert.True(Right(english) <= Left(japanese) + .5, "The embedded LTR sequence must retain English then Japanese order.");
        else Assert.True(Right(japanese) <= Left(english) + .5);
        Assert.Equal(0, page.NumberOfImages);
    }

    [Theory]
    [InlineData("العربية English 日本語", false)]
    [InlineData("العربية 日本語 English", false)]
    [InlineData("English 日本語 العربية", false)]
    [InlineData("العربية English 日本語", true)]
    public void NativeKeyboardArrowsAndMouseHitTestingFollowPhysicalCaretPositions(string text, bool table)
    {
        using var host = CreateHost(text, null, table);
        var line = Assert.Single(host.Layout.Lines);
        Click(host, line.X + line.Width + 30, line.Y + line.LineHeight / 2);
        var visited = new HashSet<int> { host.EditorSession.Caret.Offset };
        var previous = Caret(host).X;
        for (var step = 0; step < text.Length + 4; step++)
        {
            var before = host.EditorSession.Caret;
            Assert.True(host.HandleKey(EditorKey.Left, EditorKeyEventKind.Down, EditorModifiers.None));
            var point = Caret(host);
            Assert.True(point.X <= previous + .02f, $"Left moved right at offset {before.Offset}: {previous} -> {point.X}.");
            previous = point.X;
            if (host.EditorSession.Caret.Equals(before)) break;
            Assert.True(visited.Add(host.EditorSession.Caret.Offset), "Arrow movement must not loop at a bidi boundary.");
        }
        Assert.Equal(text.Length + 1, visited.Count);
        var left = host.EditorSession.Caret;
        host.HandleKey(EditorKey.Left, EditorKeyEventKind.Down, EditorModifiers.None);
        Assert.Equal(left, host.EditorSession.Caret);
        for (var step = 0; step < text.Length + 3; step++)
        {
            var before = host.EditorSession.Caret;
            host.HandleKey(EditorKey.Right, EditorKeyEventKind.Down, EditorModifiers.None);
            var point = Caret(host);
            Assert.True(point.X >= previous - .02f);
            previous = point.X;
            if (host.EditorSession.Caret.Equals(before)) break;
        }
        Assert.True(previous > line.X + line.Width - 1);

        // Pointer coordinates are the same document coordinates used by the actual
        // native editor input router. Reinsert at a non-boundary character position.
        host.EditorSession.SetSelection(new TextRange(new TextPosition(0, 3), new TextPosition(0, 3)));
        var target = Caret(host); Click(host, target.X, target.Y + line.LineHeight / 2);
        Assert.Equal(3, host.EditorSession.Caret.Offset);
        host.InsertText("X"); host.EditorSession.RefreshLayout();
        Assert.Equal(text.Insert(3, "X"), host.Layout.Lines[0].Text);
    }

    [Fact]
    public void PureRtlHomeEndShiftSelectionAndCaretPaintingAgree()
    {
        const string text = "العربية";
        using var host = CreateHost(text, true);
        var line = Assert.Single(host.Layout.Lines);
        host.HandleKey(EditorKey.Home, EditorKeyEventKind.Down, EditorModifiers.None);
        Assert.Equal(0, host.EditorSession.Caret.Offset);
        Assert.True(Caret(host).X > line.X + line.Width - .1f);
        using (var image = RenderBitmap(host, new RenderOptions { ShowCaret = true, Caret = host.EditorSession.Caret,
                   CaretColor = new DocColor(250, 0, 0), CaretThickness = 3, UsePictureCache = false }))
        {
            var point = Caret(host);
            Assert.True(Enumerable.Range((int)point.X - 1, 5).Any(x => image.GetPixel(x, (int)line.Y + 3).Red > 220
                && image.GetPixel(x, (int)line.Y + 3).Green < 40), "Painted caret must match native hit testing at logical offset zero.");
        }
        host.HandleKey(EditorKey.Left, EditorKeyEventKind.Down, EditorModifiers.Shift);
        Assert.Equal(1, host.EditorSession.Caret.Offset);
        Assert.Equal(new TextRange(new TextPosition(0, 0), new TextPosition(0, 1)), host.EditorSession.Selection.Normalize());
        host.HandleKey(EditorKey.Right, EditorKeyEventKind.Down, EditorModifiers.None);
        Assert.True(host.EditorSession.Selection.IsEmpty); Assert.Equal(0, host.EditorSession.Caret.Offset);
        host.HandleKey(EditorKey.End, EditorKeyEventKind.Down, EditorModifiers.None);
        Assert.Equal(text.Length, host.EditorSession.Caret.Offset);
        Assert.InRange(Caret(host).X, line.X - .1f, line.X + .1f);
    }

    [Fact]
    public void MixedLogicalSelectionPaintsOnlyItsDisjointVisualSpans()
    {
        const string text = "العربية 日本語 English";
        using var host = CreateHost(text, true);
        var line = Assert.Single(host.Layout.Lines);
        using var pdf = UglyToad.PdfPig.PdfDocument.Open(RenderPdf(host));
        var letters = pdf.GetPage(1).Letters;
        var page = Assert.Single(host.Layout.Pages);
        var selected = new TextRange(new TextPosition(0, 0), new TextPosition(0, "العربية 日本語".Length));
        using var bitmap = RenderBitmap(host, new RenderOptions { Selection = selected, SelectionColor = new DocColor(0, 230, 30), ShowCaret = false, UsePictureCache = false });
        bool Green(Letter letter)
        {
            var x = (int)((letter.BoundingBox.Left + letter.BoundingBox.Right) / 1.5 + page.Bounds.X);
            // Glyph outlines can cover any one sampled scanline. The opaque selection
            // background must occur along the column, while unselected English has none.
            return Enumerable.Range((int)line.Y, (int)line.LineHeight).Any(y =>
            {
                var color = bitmap.GetPixel(x, y);
                return color.Green > 180 && color.Red < 50 && color.Blue < 80;
            });
        }
        Assert.All(letters.Where(letter => letter.Value.EnumerateRunes().Any(IsArabic)), letter => Assert.True(Green(letter)));
        Assert.All(letters.Where(letter => letter.Value.Normalize(NormalizationForm.FormKC).Any(c => "日本語".Contains(c))), letter => Assert.True(Green(letter)));
        Assert.All(letters.Where(letter => letter.Value.Any(char.IsAsciiLetter)), letter => Assert.False(Green(letter)));
    }

    [Fact]
    public void HorizontalRtlNavigationCrossesParagraphsInReadingDirection()
    {
        using var host = CreateHost("العربية", true);
        var second = new ParagraphBlock("مرحبا"); second.Properties.Bidi = true; second.Inlines.Add(new RunInline(second.Text));
        host.Document.Blocks.Add(second); host.EditorSession.RefreshLayout();
        host.EditorSession.SetSelection(new TextRange(new TextPosition(0, 7), new TextPosition(0, 7)));
        host.HandleKey(EditorKey.Left, EditorKeyEventKind.Down, EditorModifiers.None);
        Assert.Equal(new TextPosition(1, 0), host.EditorSession.Caret);
        host.HandleKey(EditorKey.Right, EditorKeyEventKind.Down, EditorModifiers.None);
        Assert.Equal(new TextPosition(0, 7), host.EditorSession.Caret);
    }

    private static ProEditDocumentHost CreateHost(string text, bool? explicitRtl, bool table = false)
    {
        var document = new Document(); document.Blocks.Clear(); document.DefaultTextStyle.FontSize = 22;
        var paragraph = new ParagraphBlock(text); paragraph.Inlines.Add(new RunInline(text));
        paragraph.Properties.Bidi = explicitRtl;
        if (table)
        {
            var grid = new TableBlock(); grid.Properties.Width = 600; grid.Properties.ColumnWidths.Add(600); var row = new TableRow(); var cell = new TableCell();
            cell.Blocks.Add(paragraph); row.Cells.Add(cell); grid.Rows.Add(row); document.Blocks.Add(grid);
        }
        else document.Blocks.Add(paragraph);
        var host = new ProEditDocumentHost { IsReadOnly = false }; host.LoadDocument(document); NativeDocumentFonts.Apply(host);
        host.SetViewport(1000, 1400); host.EditorSession.RefreshLayout(); return host;
    }
    private static DocPoint Caret(ProEditDocumentHost host)
    { Assert.True(host.EditorSession.TryGetCaretPoint(out var point, out _)); return point; }
    private static void Click(ProEditDocumentHost host, float x, float y)
    {
        Assert.True(host.HandlePointer(new EditorPointerEvent(EditorPointerKind.Down, x, y, EditorPointerButton.Primary, EditorModifiers.None, 1)));
        host.HandlePointer(new EditorPointerEvent(EditorPointerKind.Up, x, y, EditorPointerButton.Primary, EditorModifiers.None, 1));
    }
    private static SKBitmap RenderBitmap(ProEditDocumentHost host, RenderOptions options)
    {
        var bitmap = new SKBitmap(1600, 2000); using var canvas = new SKCanvas(bitmap); canvas.Clear(SKColors.White);
        host.Renderer.Render(canvas, host.Document, host.Layout, options); return bitmap;
    }
    private static byte[] RenderPdf(ProEditDocumentHost host)
    {
        using var output = new MemoryStream(); using var pdf = SKDocument.CreatePdf(output);
        foreach (var page in host.Layout.Pages)
        {
            var canvas = pdf.BeginPage(page.Bounds.Width * .75f, page.Bounds.Height * .75f); canvas.Scale(.75f);
            canvas.Translate(-page.Bounds.X, -page.Bounds.Y);
            host.Renderer.Render(canvas, host.Document, host.Layout, new RenderOptions { ShowCaret = false, UsePictureCache = false, VisibleBounds = page.Bounds }); pdf.EndPage();
        }
        pdf.Close(); return output.ToArray();
    }
    private static double Left(IEnumerable<Letter> letters) => letters.Min(letter => letter.BoundingBox.Left);
    private static double Right(IEnumerable<Letter> letters) => letters.Max(letter => letter.BoundingBox.Right);
    private static bool IsArabic(Rune rune) => rune.Value is >= 0x0600 and <= 0x08ff or >= 0xfb50 and <= 0xfdff or >= 0xfe70 and <= 0xfeff;
}
