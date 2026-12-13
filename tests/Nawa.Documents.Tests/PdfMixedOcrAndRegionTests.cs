using System.Text.Json.Nodes;
using MiPdf;
using MiPdf.Fonts;
using MiPdf.Graphics;
using MiPdf.Images;
using SkiaSharp;

namespace Nawa.Documents.Tests;

public sealed class PdfMixedOcrAndRegionTests : IDisposable
{
    private readonly string directory = Path.Combine(Path.GetTempPath(), "nawa-pdf-region-test-" + Guid.NewGuid().ToString("N"));
    public PdfMixedOcrAndRegionTests() => Directory.CreateDirectory(directory);
    public void Dispose() => Directory.Delete(directory, true);

    private static byte[] PixelImage()
    {
        using var bitmap = new SKBitmap(400, 80); using var canvas = new SKCanvas(bitmap); canvas.Clear(SKColors.White);
        using var paint = new SKPaint { Color = SKColors.Black }; canvas.DrawRect(new SKRect(20, 20, 300, 60), paint);
        using var image = SKImage.FromBitmap(bitmap); using var encoded = image.Encode(SKEncodedImageFormat.Png, 100); return encoded.ToArray();
    }
    private static byte[] MixedPage()
    {
        using var document = PdfDocument.Create(); var page = document.AddPage();
        using (var canvas = page.GetCanvas()) { canvas.DrawText("Header native", PdfStandardFont.Helvetica, 18, 50, 750); canvas.DrawImage(PdfImage.FromBytes(PixelImage()), 50, 500, 450, 90); }
        return document.ToArray();
    }
    private static OcrWord FromPageWord(string text, PdfOcrBounds bounds, PdfOcrPageAnalysis analysis, int line)
    {
        const int width = 1000, height = 1400;
        var points = new[] { new OcrPoint(bounds.X, bounds.Top), new OcrPoint(bounds.Right, bounds.Top), new OcrPoint(bounds.Right, bounds.Y), new OcrPoint(bounds.X, bounds.Y) }.Select(point => OcrGeometry.PdfToImagePoint(point, width, height, analysis.Crop, analysis.Rotation)).ToArray();
        var x = points.Min(point => point.X); var y = points.Min(point => point.Y);
        return new(text, x, y, points.Max(point => point.X) - x, points.Max(point => point.Y) - y, Corners: points, Line: line);
    }

    [Fact]
    public void MixedAnalysisDetectsActualImagesAndFiltersSameLocationNativeTextWithoutDroppingRepeatedTextElsewhere()
    {
        var analysis = PdfOcrExtraction.Analyze(MixedPage(), 1); Assert.True(analysis.NeedsOcr); Assert.Equal("mixed-page", analysis.Mode); Assert.Single(analysis.Images); Assert.Equal(2, analysis.NativeWords.Count);
        var header = Assert.Single(analysis.NativeWords, word => word.Text == "Header");
        var duplicate = FromPageWord("Header", header.Bounds, analysis, 0);
        var rasterText = FromPageWord("SCANNED42", new(100, 530, 140, 24), analysis, 1);
        var sameTextDifferentPlace = FromPageWord("Header", new(270, 530, 100, 24), analysis, 1);
        var outside = FromPageWord("not-an-image", new(50, 100, 140, 24), analysis, 2);
        var recognized = new OcrResult("Header\nSCANNED42 Header\nnot-an-image", null, 1000, 1400, [duplicate, rasterText, sameTextDifferentPlace, outside], "en-US");
        var supplement = PdfOcrExtraction.AdditionalWords(analysis, recognized);
        Assert.Equal(1, supplement.DuplicateWordsRemoved); Assert.Equal(1, supplement.OutsideImageWordsRemoved); Assert.Equal("SCANNED42 Header", supplement.Result.Text); Assert.Equal(2, supplement.Result.Words.Count);
    }

    [Fact]
    public async Task MixedSearchableLayerKeepsNativeTextOnceAndAddsOnlyUnrepresentedWords()
    {
        var bytes = MixedPage(); var analysis = PdfOcrExtraction.Analyze(bytes, 1); var header = Assert.Single(analysis.NativeWords, word => word.Text == "Header");
        var path = Path.Combine(directory, "mixed.pdf"); await File.WriteAllBytesAsync(path, bytes); await using var session = await new DocumentEngine().OpenAsync(path);
        var before = await PdfRendering.RenderPageAsync(bytes, 1, 500);
        var words = new JsonArray(new JsonObject { ["text"] = "Header", ["x"] = header.Bounds.X, ["y"] = header.Bounds.Y, ["width"] = header.Bounds.Width, ["height"] = header.Bounds.Height }, new JsonObject { ["text"] = "SCANNED42", ["x"] = 100, ["y"] = 530, ["width"] = 140, ["height"] = 24 });
        await session.ExecuteAsync("add_ocr_text", new() { ["page"] = 1, ["words"] = words });
        var read = await session.ReadAsync(); var text = read["text"]!.GetValue<string>(); Assert.Contains("SCANNED42", text); Assert.Equal(1, text.Split("Header", StringSplitOptions.None).Length - 1);
        Assert.Equal(before, await PdfRendering.RenderPageAsync(await session.BytesAsync(), 1, 500));
        await Assert.ThrowsAsync<ArgumentException>(() => session.ExecuteAsync("add_ocr_text", new() { ["page"] = 1, ["words"] = words.DeepClone() }));
    }

    [Fact]
    public async Task MixedPageWithoutAvailableWindowsOcrRetainsNativeTextAndReportsPartialRasterExtraction()
    {
        if ((await NativeOcr.AvailabilityAsync()).Available) return; // Actual OS recognition is covered by the packaged Windows acceptance runner.
        var path = Path.Combine(directory, "mixed-unavailable.pdf"); await File.WriteAllBytesAsync(path, MixedPage());
        var extracted = await new DocumentEngine().ExtractAsync(path); Assert.Contains("Header native", extracted["text"]!.GetValue<string>()); Assert.True(extracted["metadata"]!["partial"]!.GetValue<bool>());
        var block = Assert.Single(extracted["blocks"]!.AsArray()); Assert.Equal("text", block!["type"]!.GetValue<string>()); Assert.True(block["ocrUnavailable"]!.GetValue<bool>()); Assert.NotEmpty(extracted["metadata"]!["warnings"]!.AsArray());
    }

    [Fact]
    public async Task RegionWithNativeTextCapturesOnlyIntersectingGlyphsWithoutPictureOrOutsideText()
    {
        using var document = PdfDocument.Create(); var page = document.AddPage();
        using (var canvas = page.GetCanvas()) { canvas.DrawText("Selected evidence", PdfStandardFont.Helvetica, 18, 70, 600); canvas.DrawText("Outside private phrase", PdfStandardFont.Helvetica, 18, 70, 680); }
        var region = await PdfRegionCapture.CaptureAsync(document.ToArray(), 1, new(60, 590, 230, 35));
        Assert.Contains("Selected evidence", region.Text); Assert.DoesNotContain("Outside", region.Text); Assert.Null(region.Image); Assert.Equal(1, region.Page);
        await Assert.ThrowsAsync<ArgumentException>(() => PdfRegionCapture.CaptureAsync(document.ToArray(), 1, new(-10, 100, 200, 50)));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(90)]
    [InlineData(180)]
    [InlineData(270)]
    public async Task RegionPictureClipsToExactCropCoordinatesUnderEveryPageRotation(int rotation)
    {
        using var document = PdfDocument.Create(); var page = document.AddPage(); page.CropBox = new(20, 30, 520, 730); page.Rotation = rotation;
        using (var canvas = page.GetCanvas())
        {
            canvas.SetFillColor(PdfColor.Blue); canvas.Rectangle(20, 30, 500, 700).Fill();
            canvas.SetFillColor(PdfColor.Red); canvas.Rectangle(70, 150, 100, 80).Fill();
        }
        var region = await PdfRegionCapture.CaptureAsync(document.ToArray(), 1, new(80, 160, 80, 60)); Assert.NotNull(region.Image); Assert.Empty(region.Text);
        using var bitmap = SKBitmap.Decode(region.Image); Assert.InRange(bitmap.Width, 1, 1600); Assert.InRange(bitmap.Height, 1, 1600);
        var center = bitmap.GetPixel(bitmap.Width / 2, bitmap.Height / 2); Assert.True(center.Red > 240 && center.Blue < 10 && center.Green < 10, $"Unexpected region color: {center}");
        var corner = bitmap.GetPixel(2, 2); Assert.True(corner.Red > 240 && corner.Blue < 10, $"The captured picture included pixels outside the chosen region: {corner}");
    }
}
