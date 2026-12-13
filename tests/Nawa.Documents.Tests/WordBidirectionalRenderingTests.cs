using System.Text;
using Nawa.Documents;
using ProEdit.Controls.Skia;
using ProEdit.Documents;
using ProEdit.Rendering;
using ProEdit.Rendering.Skia;
using SkiaSharp;

namespace Nawa.Documents.Tests;

public sealed class WordBidirectionalRenderingTests
{
    private const string MixedText = "LEFT日本語العربيةRIGHT";

    [Fact]
    public async Task NativeDocxExportKeepsArabicBetweenAdjacentJapaneseAndEnglishGlyphs()
    {
        var folder = Path.Combine(Path.GetTempPath(), "nawa-word-bidi-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            await using var session = await new DocumentEngine().CreateAsync(Path.Combine(folder, "mixed.docx"), "docs", content: MixedText);
            var source = await session.BytesAsync();
            var pdf = await NativeDocumentRenderer.RenderPdfAsync("docs", source);
            AssertBetweenAdjacentRuns(pdf);
            Assert.Equal(source, await session.BytesAsync());
        }
        finally { Directory.Delete(folder, true); }
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void NativeRendererKeepsDirectAndFallbackArabicInsideItsVisualRunInBodyAndShapes(bool insideShape, bool arabicPrimary)
    {
        var document = new Document(); document.Blocks.Clear(); document.DefaultTextStyle.FontSize = 20;
        var paragraph = new ParagraphBlock(MixedText); paragraph.Inlines.Add(new RunInline(MixedText));
        if (insideShape)
        {
            var box = new ShapeTextBox(); box.Blocks.Add(paragraph);
            var outer = new ParagraphBlock(); outer.Inlines.Add(new ShapeInline(450, 90) { TextBox = box });
            document.Blocks.Add(outer);
        }
        else document.Blocks.Add(paragraph);

        using var resolver = new BundledTestResolver(arabicPrimary);
        Assert.Equal(arabicPrimary, resolver.ResolveTypeface(document.DefaultTextStyle).ContainsGlyphs("العربية"));
        using var host = new ProEditDocumentHost(); host.LoadDocument(document);
        host.TextMeasurer.TypefaceResolver = resolver; host.Renderer.TypefaceResolver = resolver;
        host.SetViewport(1000, 1400); host.EditorSession.RefreshLayout();
        using var output = new MemoryStream();
        using (var pdf = SKDocument.CreatePdf(output))
        {
            foreach (var page in host.Layout.Pages)
            {
                var canvas = pdf.BeginPage(page.Bounds.Width * .75f, page.Bounds.Height * .75f);
                canvas.Scale(.75f); canvas.Translate(-page.Bounds.X, -page.Bounds.Y);
                host.Renderer.Render(canvas, host.Document, host.Layout, new RenderOptions { ShowCaret = false, UsePictureCache = false, VisibleBounds = page.Bounds });
                pdf.EndPage();
            }
            pdf.Close();
        }
        AssertBetweenAdjacentRuns(output.ToArray());
    }

    private static void AssertBetweenAdjacentRuns(byte[] pdf)
    {
        using var parsed = UglyToad.PdfPig.PdfDocument.Open(pdf);
        var letters = Assert.Single(parsed.GetPages()).Letters;
        var arabic = letters.Where(letter => letter.Value.EnumerateRunes().Any(IsArabic)).ToArray();
        var japanese = letters.Where(letter => letter.Value.Contains('日') || letter.Value.Contains('本') || letter.Value.Contains('語')).ToArray();
        var following = letters.Where(letter => letter.Value.Contains('R')).ToArray();
        Assert.NotEmpty(arabic); Assert.NotEmpty(japanese); var firstEnglish = Assert.Single(following);
        var arabicLeft = arabic.Min(letter => letter.BoundingBox.Left);
        var arabicRight = arabic.Max(letter => letter.BoundingBox.Right);
        var japaneseRight = japanese.Max(letter => letter.BoundingBox.Right);
        // Bounds come from an independent PDF parser, not the renderer's layout boxes.
        // A tiny outline overhang is permitted; an entire shifted Arabic run is not.
        Assert.True(arabicLeft >= japaneseRight - .5, $"Arabic overlaps preceding Japanese: left={arabicLeft:F3}; Japanese right={japaneseRight:F3}.");
        Assert.True(arabicRight <= firstEnglish.BoundingBox.Left + .5, $"Arabic overlaps following English: right={arabicRight:F3}; English left={firstEnglish.BoundingBox.Left:F3}.");
        Assert.True(arabicRight - arabicLeft > 5, "Arabic must be visible glyphs, not an empty or omitted run.");
        Assert.Contains(letters, letter => letter.Value.Contains('L'));
        Assert.Contains(letters, letter => letter.Value.Contains('T'));
    }

    private static bool IsArabic(Rune rune) => rune.Value is >= 0x0600 and <= 0x08ff or >= 0xfb50 and <= 0xfdff or >= 0xfe70 and <= 0xfeff;

    private sealed class BundledTestResolver(bool arabicPrimary) : ISkiaTypefaceFallbackResolver, IDisposable
    {
        private readonly SKTypeface latin = Load("NotoSans-Regular.ttf");
        private readonly SKTypeface arabic = Load("NotoNaskhArabic-Regular.ttf");
        private readonly SKTypeface japanese = Load("NotoSansCJK-Regular.ttc");
        public SKTypeface ResolveTypeface(TextStyle style) => arabicPrimary ? arabic : latin;
        public SKTypeface? ResolveFallbackTypeface(TextStyle style, ReadOnlySpan<char> text)
        {
            var value = text.ToString();
            return new[] { arabic, japanese, latin }.FirstOrDefault(face => face.ContainsGlyphs(value));
        }
        private static SKTypeface Load(string name)
        {
            using var stream = typeof(NativeDocumentFonts).Assembly.GetManifestResourceStream("Nawa.Documents.Fonts." + name)!;
            return SKTypeface.FromStream(stream);
        }
        public void Dispose() { latin.Dispose(); arabic.Dispose(); japanese.Dispose(); }
    }
}
