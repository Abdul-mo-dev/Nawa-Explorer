using System.Text;
using SkiaSharp;

namespace Nawa.Documents.Tests;

public sealed class UnicodePdfCreationTests
{
    [Theory]
    [InlineData("English 日本語 العربية")]
    [InlineData("العربية 日本語 English")]
    public async Task NewPdfContainsShapedVisibleSelectableUnicodeAndMetadata(string text)
    {
        var path = Path.Combine(Path.GetTempPath(), "nawa-new-unicode-" + Guid.NewGuid().ToString("N") + ".pdf");
        try
        {
            await using var session = await new DocumentEngine().CreateAsync(path, "pdf", "Native Unicode title", text);
            var bytes = await session.BytesAsync(); using var parsed = UglyToad.PdfPig.PdfDocument.Open(bytes); var page = Assert.Single(parsed.GetPages());
            var extracted = string.Concat(page.Letters.Select(letter => letter.Value)).Normalize(NormalizationForm.FormKC);
            Assert.Contains("English", extracted); Assert.Contains("日本語", extracted); Assert.All("العربية", character => Assert.Contains(character, extracted));
            Assert.Equal("Native Unicode title", parsed.Information.Title); Assert.Equal(0, page.NumberOfImages);
            using var image = Raster(bytes);
            foreach (var letter in page.Letters.Where(letter => !string.IsNullOrWhiteSpace(letter.Value)))
            {
                var bounds = letter.BoundingBox; var black = 0;
                for (var y = Math.Max(0, (int)((page.Height - bounds.Top) * 2) - 2); y < Math.Min(image.Height, (int)((page.Height - bounds.Bottom) * 2) + 3); y++)
                for (var x = Math.Max(0, (int)(bounds.Left * 2) - 2); x < Math.Min(image.Width, (int)(bounds.Right * 2) + 3); x++)
                { var color = image.GetPixel(x, y); if (color.Red < 160 && color.Green < 160 && color.Blue < 160) black++; }
                Assert.True(black > 1, "The independently rendered PDF must contain visible ink for " + letter.Value);
            }
        }
        finally { File.Delete(path); }
    }

    private static SKBitmap Raster(byte[] bytes)
    {
        if (OperatingSystem.IsWindows() || OperatingSystem.IsLinux() || OperatingSystem.IsMacOS())
            return PDFtoImage.Conversion.ToImage(bytes, 0, options: new PDFtoImage.RenderOptions(Dpi: 144));
        throw new PlatformNotSupportedException();
    }

    [Fact]
    public async Task NewUnicodePdfPaginatesActualLineWidthsBeyondOnePage()
    {
        var path = Path.Combine(Path.GetTempPath(), "nawa-new-pages-" + Guid.NewGuid().ToString("N") + ".pdf");
        try
        {
            var text = string.Join('\n', Enumerable.Range(1, 100).Select(index => $"Line {index:000} 日本語 العربية " + new string('W', 70)));
            await using var session = await new DocumentEngine().CreateAsync(path, "pdf", content: text);
            using var parsed = UglyToad.PdfPig.PdfDocument.Open(await session.BytesAsync()); Assert.True(parsed.NumberOfPages > 1);
            var pages = parsed.GetPages().ToArray(); Assert.All(pages, page => Assert.Equal(0, page.NumberOfImages));
            Assert.Contains("100", string.Concat(pages[^1].Letters.Select(letter => letter.Value)));
            Assert.All(pages.SelectMany(page => page.Letters), letter => Assert.True(letter.BoundingBox.Left >= 0 && letter.BoundingBox.Right <= 596));
        }
        finally { File.Delete(path); }
    }
}
