using System.Text;
using System.Text.Json.Nodes;
using Nawa.Documents;
using SkiaSharp;
using UglyToad.PdfPig.Content;

namespace Nawa.Documents.Tests;

public sealed class SlideMultilingualRenderingTests
{
    [Theory]
    [InlineData("English 日本語 العربية", false)]
    [InlineData("English العربية 日本語", false)]
    [InlineData("العربية 日本語 English", false)]
    [InlineData("English 日本語 العربية", true)]
    [InlineData("English العربية 日本語", true)]
    [InlineData("العربية 日本語 English", true)]
    public void CanvasAndPdfRenderAllScriptsWithRealDistinctGlyphsAndCorrectEnglishOrder(string text, bool table)
    {
        var shape = Shape(text, table); var slide = new JsonObject { ["background"] = "#F5F0E8", ["shapes"] = new JsonArray(shape) };
        using var renderer = new SlideRenderer();
        using var canvas = SKBitmap.Decode(renderer.Png(slide, 960, 540, 1.5f));
        var pdf = renderer.Pdf([slide], 960, 540);
        using var parsed = UglyToad.PdfPig.PdfDocument.Open(pdf); var page = Assert.Single(parsed.GetPages());
        Assert.Empty(page.GetImages()); // Text remains vector/searchable, not a bitmap workaround.
        Assert.Contains("English", page.Text.Normalize(NormalizationForm.FormKC), StringComparison.Ordinal);
        Assert.DoesNotContain("hsilgnE", page.Text, StringComparison.Ordinal);
        Assert.DoesNotContain(page.Letters, letter => letter.Value.Contains('\0') || letter.Value.Contains('\ufffd'));
        var japanese = page.Letters.Where(letter => Normalized(letter).Any(c => "日本語".Contains(c))).ToArray();
        var arabic = page.Letters.Where(letter => Normalized(letter).EnumerateRunes().Any(IsArabic)).ToArray();
        Assert.Equal(3, japanese.Length); Assert.Equal(7, arabic.Length);
        using var independent = Raster(pdf);
        foreach (var letter in page.Letters.Where(letter => !string.IsNullOrWhiteSpace(letter.Value)))
        {
            Assert.True(Ink(canvas, page, letter) > 1, "Canvas glyph has no visible outline: " + Normalized(letter));
            Assert.True(Ink(independent, page, letter) > 1, "Independent PDFium glyph has no visible outline: " + Normalized(letter));
        }
        Assert.Equal(3, japanese.Select(letter => Signature(independent, page, letter)).Distinct(StringComparer.Ordinal).Count());
        var english = "English".Select(character => Assert.Single(page.Letters, letter => Normalized(letter) == character.ToString())).ToArray();
        Assert.True(english.Zip(english.Skip(1)).All(pair => pair.First.BoundingBox.Left < pair.Second.BoundingBox.Left), "English glyphs must not be reversed inside an Arabic paragraph.");
        var englishLeft = english.Min(letter => letter.BoundingBox.Left); var englishRight = english.Max(letter => letter.BoundingBox.Right);
        var japaneseLeft = japanese.Min(letter => letter.BoundingBox.Left); var japaneseRight = japanese.Max(letter => letter.BoundingBox.Right);
        var arabicLeft = arabic.Min(letter => letter.BoundingBox.Left); var arabicRight = arabic.Max(letter => letter.BoundingBox.Right);
        if (text.StartsWith("العربية", StringComparison.Ordinal))
            Assert.True(japaneseRight < englishLeft && englishRight < arabicLeft, "RTL paragraph visual order must be Japanese, English, Arabic from left to right.");
        else if (text.IndexOf("日本語", StringComparison.Ordinal) < text.IndexOf("العربية", StringComparison.Ordinal))
            Assert.True(englishRight < japaneseLeft && japaneseRight < arabicLeft, "LTR paragraph visual order must be English, Japanese, Arabic.");
        else Assert.True(englishRight < arabicLeft && arabicRight < japaneseLeft, "LTR paragraph visual order must be English, Arabic, Japanese.");
        // A table without a cell style retains the actual enclosing fill; no invented blue header.
        var expectedFill = SKColor.Parse("#D9F2EB");
        Assert.Equal(expectedFill, canvas.GetPixel((int)((.6 + 8.4) * 96 * 1.5 - 3), (int)((.6 + 1.3) * 96 * 1.5 - 3)));
        Assert.Equal(SKColor.Parse("#F5F0E8"), canvas.GetPixel(3, 3));
    }

    [Fact]
    public void MixedScriptRunStylesWrapAndRotateWithoutClearingTheSlideBackground()
    {
        const string text = "English 日本語 العربية"; var shape = Shape(text, false);
        shape["width"] = 3.5; shape["height"] = 2.6; shape["rotation"] = 8;
        shape["paragraphs"] = new JsonArray(new JsonObject { ["text"] = text, ["alignment"] = "ctr", ["runs"] = new JsonArray(
            new JsonObject { ["text"] = "English ", ["fontFamily"] = "Aptos", ["fontSize"] = 28, ["bold"] = true, ["color"] = "#D02020" },
            new JsonObject { ["text"] = "日本語 ", ["fontFamily"] = "Aptos", ["fontSize"] = 28, ["underline"] = true, ["color"] = "#2020D0" },
            new JsonObject { ["text"] = "العربية", ["fontFamily"] = "Aptos", ["fontSize"] = 28, ["color"] = "#202020" }) });
        var slide = new JsonObject { ["background"] = "#F5F0E8", ["shapes"] = new JsonArray(shape) };
        using var renderer = new SlideRenderer(); var pdf = renderer.Pdf([slide], 960, 540);
        using var parsed = UglyToad.PdfPig.PdfDocument.Open(pdf); var page = parsed.GetPage(1);
        Assert.Contains("English", page.Text, StringComparison.Ordinal);
        Assert.Equal(3, page.Letters.Count(letter => Normalized(letter).Any(c => "日本語".Contains(c))));
        Assert.Equal(7, page.Letters.Count(letter => Normalized(letter).EnumerateRunes().Any(IsArabic)));
        Assert.Empty(page.GetImages());
        using var bitmap = Raster(pdf);
        var pixels = bitmap.Pixels;
        Assert.True(pixels.Count(pixel => pixel.Red > 120 && pixel.Red > pixel.Blue * 1.8 && pixel.Green < 100) > 20, "Latin bold red run must remain red.");
        Assert.True(pixels.Count(pixel => pixel.Blue > 120 && pixel.Blue > pixel.Red * 1.8 && pixel.Green < 100) > 20, "Japanese blue run and underline must remain blue.");
        Assert.Equal(SKColor.Parse("#F5F0E8"), bitmap.GetPixel(3, 3));
    }

    private static SKBitmap Raster(byte[] pdf)
    {
        if (OperatingSystem.IsLinux() || OperatingSystem.IsWindows() || OperatingSystem.IsMacOS())
            return PDFtoImage.Conversion.ToImage(pdf, 0, options: new PDFtoImage.RenderOptions(Dpi: 144));
        throw new PlatformNotSupportedException("Native desktop PDF raster validation requires a supported desktop platform.");
    }
    private static JsonObject Shape(string text, bool table) => new()
    {
        ["kind"] = table ? "table" : "text", ["text"] = text, ["x"] = .6, ["y"] = .6, ["width"] = 8.4, ["height"] = 1.3,
        ["fill"] = "#D9F2EB", ["rows"] = table ? new JsonArray(new JsonArray(text)) : null,
        ["paragraphs"] = new JsonArray(new JsonObject { ["text"] = text, ["runs"] = new JsonArray(new JsonObject { ["text"] = text, ["fontFamily"] = "Aptos", ["fontSize"] = 28 }) })
    };
    private static string Normalized(Letter letter) => letter.Value.Normalize(NormalizationForm.FormKC);
    private static bool IsArabic(Rune rune) => rune.Value is >= 0x0600 and <= 0x08ff;
    private static (int Left, int Top, int Right, int Bottom) Bounds(SKBitmap bitmap, Page page, Letter letter)
    {
        var box = letter.BoundingBox; var scaleX = bitmap.Width / page.Width; var scaleY = bitmap.Height / page.Height;
        return (Math.Clamp((int)Math.Floor(box.Left * scaleX), 0, bitmap.Width - 1), Math.Clamp((int)Math.Floor((page.Height - box.Top) * scaleY), 0, bitmap.Height - 1),
            Math.Clamp((int)Math.Ceiling(box.Right * scaleX), 1, bitmap.Width), Math.Clamp((int)Math.Ceiling((page.Height - box.Bottom) * scaleY), 1, bitmap.Height));
    }
    private static int Ink(SKBitmap bitmap, Page page, Letter letter)
    {
        var box = Bounds(bitmap, page, letter); var count = 0;
        for (var y = box.Top; y < box.Bottom; y++) for (var x = box.Left; x < box.Right; x++) { var pixel = bitmap.GetPixel(x, y); if (pixel.Red < 130 && pixel.Green < 130 && pixel.Blue < 130) count++; }
        return count;
    }
    private static string Signature(SKBitmap bitmap, Page page, Letter letter)
    {
        var box = Bounds(bitmap, page, letter); var result = new StringBuilder(256);
        for (var y = 0; y < 16; y++) for (var x = 0; x < 16; x++)
        {
            var pixel = bitmap.GetPixel(Math.Min(bitmap.Width - 1, box.Left + x * Math.Max(1, box.Right - box.Left) / 16), Math.Min(bitmap.Height - 1, box.Top + y * Math.Max(1, box.Bottom - box.Top) / 16));
            result.Append(pixel.Red < 130 && pixel.Green < 130 && pixel.Blue < 130 ? '1' : '0');
        }
        return result.ToString();
    }
}
