using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using MiPdf;
using PigDocument = UglyToad.PdfPig.PdfDocument;

namespace Nawa.Documents.Tests;

public sealed class WindowsOcrContractsTests
{
    [Theory]
    [InlineData("eng", "en")]
    [InlineData("jpn", "ja")]
    [InlineData("ara", "ar")]
    [InlineData("en-US", "en-US")]
    [InlineData("ja", "ja")]
    [InlineData("auto", "auto")]
    public void LanguageTagsRetainExplicitSelectionAndMigrateSingleLegacyAliases(string input, string expected) => Assert.Equal(expected, OcrProtocol.NormalizeLanguage(input));

    [Theory]
    [InlineData("eng+jpn")]
    [InlineData("../models")]
    [InlineData("en\n-US")]
    public void CombinedOrPathLanguageIdentifiersAreRejected(string language) => Assert.Throws<ArgumentException>(() => OcrProtocol.NormalizeLanguage(language));

    [Fact]
    public void LargeImagesAreCoveredByBoundedOverlappingTilesWithSingleWordOwnership()
    {
        var tiles = OcrGeometry.PlanTiles(6000, 5000, 2600); Assert.True(tiles.Count > 1);
        Assert.All(tiles, tile => { Assert.InRange(tile.Width, 1, 2600); Assert.InRange(tile.Height, 1, 2600); Assert.InRange(tile.X + tile.Width, 1, 6000); Assert.InRange(tile.Y + tile.Height, 1, 5000); });
        for (var y = 10; y < 4990; y += 17) for (var x = 10; x < 5990; x += 19)
        {
            var word = new OcrWord("a", x - 1, y - 1, 2, 2); var owner = Assert.Single(tiles, tile => tile.Owns(word)); Assert.InRange(x, owner.X, owner.X + owner.Width); Assert.InRange(y, owner.Y, owner.Y + owner.Height);
        }
        Assert.Throws<InvalidDataException>(() => OcrGeometry.PlanTiles(12001, 10, 2600));
        Assert.Throws<InvalidDataException>(() => OcrGeometry.PlanTiles(9000, 9000, 2600));
    }

    [Fact]
    public void WindowsClockwiseAngleIsAppliedAroundTileCenterBeforeOriginalImageTranslation()
    {
        var tile = new OcrTile(100, 200, 400, 200, 100, 200, 500, 400);
        var word = Assert.IsType<OcrWord>(OcrGeometry.FromWindowsBounds("text", 180, 80, 60, 20, 90, tile, 800, 600, 3));
        Assert.Equal(300, word.X, 6); Assert.Equal(280, word.Y, 6); Assert.Equal(20, word.Width, 6); Assert.Equal(60, word.Height, 6);
        Assert.Equal(new OcrPoint(320, 280), word.Corners![0]); Assert.Equal(3, word.Line); Assert.Null(word.Confidence);
        OcrProtocol.ValidateResult(new("text", null, 800, 600, [word], "en-US"));
    }

    [Theory]
    [InlineData(0, 110, 400, 120, 80, 0)]
    [InlineData(90, 230, 160, 80, 120, 90)]
    [InlineData(180, 590, 240, 120, 80, 180)]
    [InlineData(270, 470, 480, 80, 120, -90)]
    public void PdfMappingPreservesCropOffsetAndPageRotation(int rotation, double x, double y, double width, double height, double angle)
    {
        var word = new OcrWord("test", 100, 50, 200, 100, Corners: [new(100, 50), new(300, 50), new(300, 150), new(100, 150)]);
        var mapped = OcrGeometry.ToPdf(word, 1000, 500, 50, 120, 600, 400, rotation);
        Assert.Equal(x, mapped.X, 6); Assert.Equal(y, mapped.Y, 6); Assert.Equal(width, mapped.Width, 6); Assert.Equal(height, mapped.Height, 6); Assert.Equal(angle, mapped.Rotation, 6);
    }

    [Fact]
    public async Task ProtocolRejectsUnboundedAndInventedConfidenceOutputs()
    {
        await Assert.ThrowsAsync<InvalidDataException>(() => OcrProtocol.ReadBoundedAsync(new StringReader(new string('x', 101)), 100, CancellationToken.None));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<OcrProtocol.Request>("{\"protocol\":1,\"operation\":\"status\",\"executable\":\"other.exe\"}", OcrProtocol.Json));
        var word = new OcrWord("text", 10, 10, 40, 20, Corners: [new(10, 10), new(50, 10), new(50, 30), new(10, 30)]);
        var result = new OcrResult("text", null, 200, 100, [word], "en-US"); OcrProtocol.ValidateResult(result);
        Assert.Throws<InvalidDataException>(() => OcrProtocol.ValidateResult(result with { Confidence = 100 }));
        Assert.Throws<InvalidDataException>(() => OcrProtocol.ValidateResult(result with { Words = [word with { Corners = [new(-1, 0), new(50, 10), new(50, 30), new(10, 30)] }] }));
    }

    [Fact]
    public async Task SearchableLayerAcceptsRotatedPageAndBundledJapaneseArabicFontsWithoutChangingAppearance()
    {
        using var pdf = PdfDocument.Create(); var page = pdf.AddPage(); page.Rotation = 90; page.CropBox = new(20, 20, 550, 800);
        var directory = Path.Combine(Path.GetTempPath(), "nawa-windows-ocr-test-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(directory);
        try
        {
            var path = Path.Combine(directory, "scan.pdf"); await File.WriteAllBytesAsync(path, pdf.ToArray()); await using var session = await new DocumentEngine().OpenAsync(path);
            var before = await PdfRendering.RenderPageAsync(await session.BytesAsync(), 1, 500);
            var words = new JsonArray(new JsonObject { ["text"] = "NAWA", ["x"] = 100, ["y"] = 100, ["width"] = 100, ["height"] = 20, ["rotation"] = 90 }, new JsonObject { ["text"] = "日本語", ["x"] = 200, ["y"] = 100, ["width"] = 100, ["height"] = 20, ["rotation"] = 90 }, new JsonObject { ["text"] = "العربية", ["x"] = 300, ["y"] = 100, ["width"] = 100, ["height"] = 20, ["rotation"] = 90 });
            await session.ExecuteAsync("add_ocr_text", new() { ["page"] = 1, ["words"] = words }); var bytes = await session.BytesAsync();
            using var independent = PigDocument.Open(bytes, new UglyToad.PdfPig.ParsingOptions { UseActualText = true }); var text = independent.GetPage(1).Text.Normalize(NormalizationForm.FormKC); Assert.Contains("NAWA", text); Assert.Contains("日本語", text); Assert.Contains("العربية", text);
            Assert.Contains("العربية", (await session.ReadAsync())["text"]!.GetValue<string>().Normalize(NormalizationForm.FormKC));
            Assert.Equal(before, await PdfRendering.RenderPageAsync(bytes, 1, 500));
        }
        finally { Directory.Delete(directory, true); }
    }
}
