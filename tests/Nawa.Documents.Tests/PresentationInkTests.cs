using System.Text.Json.Nodes;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Validation;
using SkiaSharp;

namespace Nawa.Documents.Tests;

public sealed class PresentationInkTests : IDisposable
{
    private readonly string folder = Path.Combine(Path.GetTempPath(), "nawa-slide-ink-" + Guid.NewGuid().ToString("N"));
    public PresentationInkTests() => Directory.CreateDirectory(folder);
    public void Dispose() => Directory.Delete(folder, true);
    private static JsonObject Stroke(string tool = "pen") => new() { ["slideId"] = "256", ["tool"] = tool, ["color"] = tool == "pen" ? "#0000FF" : "#FFF100", ["width"] = tool == "pen" ? 3 : 12, ["points"] = new JsonArray(new JsonObject { ["x"] = 1, ["y"] = tool == "pen" ? 1 : 3 }, new JsonObject { ["x"] = 4, ["y"] = tool == "pen" ? 1 : 3 }) };
    private static JsonObject Slide(JsonObject document) => document["structure"]!["slides"]![0]!.AsObject();
    private static JsonObject[] Ink(JsonObject slide) => slide["shapes"]!.AsArray().OfType<JsonObject>().Where(shape => shape["ink"]?.GetValue<bool>() == true).ToArray();

    [Fact]
    public async Task PenAndTranslucentHighlighterAreRealEditableVectorShapesAndExportVisiblePixels()
    {
        await using var session = await new DocumentEngine().CreateAsync(Path.Combine(folder, "ink.pptx"), "slides", "", "");
        var original = await session.BytesAsync();
        await session.ExecuteAsync("insert_ink", Stroke()); await session.ExecuteAsync("insert_ink", Stroke("highlighter"));
        var slide = Slide(await session.ReadAsync()); var ink = Ink(slide); Assert.Equal(2, ink.Length); Assert.All(ink, shape => { Assert.True(shape["editable"]!.GetValue<bool>()); Assert.Equal("custom", shape["geometry"]!.ToString()); Assert.NotEmpty(shape["paths"]!.AsArray()); });
        var bytes = await session.BytesAsync();
        using (var package = PresentationDocument.Open(new MemoryStream(bytes, false), false))
        { var errors = new OpenXmlValidator(DocumentFormat.OpenXml.FileFormatVersions.Microsoft365).Validate(package).Select(error => error.Description + " " + error.Path?.XPath).ToArray(); Assert.True(errors.Length == 0, string.Join('\n', errors)); }
        using var renderer = new SlideRenderer(); renderer.LoadImages(bytes, []); using var png = SKBitmap.Decode(renderer.Png(slide, 1280, 720));
        var pen = png.GetPixel(192, 96); Assert.True(pen.Blue > 230 && pen.Red < 20, "The actual saved pen path must render blue pixels.");
        var highlighter = png.GetPixel(192, 288); Assert.True(highlighter.Red > 240 && highlighter.Green > 220 && highlighter.Blue is > 100 and < 220, "Highlighter alpha must blend with the white slide.");
        var pdf = await NativeDocumentRenderer.RenderPdfAsync("slides", bytes); using var raster = SKBitmap.Decode(await PdfRendering.RenderPageAsync(pdf, 1, 1280));
        Assert.True(raster.Pixels.Count(pixel => pixel.Blue > 230 && pixel.Red < 40) > 500, "PDF export must retain the vector pen.");
        Assert.True(raster.Pixels.Count(pixel => pixel.Red > 240 && pixel.Green > 220 && pixel.Blue is > 100 and < 220) > 1000, "PDF export must retain translucent highlighter pixels.");
        await session.UndoAsync(); Assert.Single(Ink(Slide(await session.ReadAsync()))); await session.UndoAsync(); Assert.Equal(original, await session.BytesAsync());
        await session.UndoAsync(true); Assert.Single(Ink(Slide(await session.ReadAsync())));
    }

    [Fact]
    public async Task ErasingOnlyRemovesChosenInkAndRejectsOtherObjectsAndInvalidPointsAtomically()
    {
        await using var session = await new DocumentEngine().CreateAsync(Path.Combine(folder, "erase.pptx"), "slides", "Keep this title", "Keep this text");
        await session.ExecuteAsync("insert_ink", Stroke()); await session.ExecuteAsync("insert_ink", Stroke("highlighter")); var before = await session.BytesAsync(); var ids = Ink(Slide(await session.ReadAsync())).Select(shape => shape["id"]!.ToString()).ToArray();
        await Assert.ThrowsAsync<ArgumentException>(() => session.ExecuteAsync("erase_ink", new() { ["slideId"] = "256", ["shapeIds"] = new JsonArray(ids[0], "2") })); Assert.Equal(before, await session.BytesAsync());
        var invalid = Stroke(); invalid["points"] = new JsonArray(new JsonObject { ["x"] = 1000, ["y"] = 0 }); await Assert.ThrowsAsync<ArgumentException>(() => session.ExecuteAsync("insert_ink", invalid)); Assert.Equal(before, await session.BytesAsync());
        await session.ExecuteAsync("erase_ink", new() { ["slideId"] = "256", ["shapeIds"] = new JsonArray(ids[0]) }); Assert.Single(Ink(Slide(await session.ReadAsync()))); Assert.Contains("Keep this title", (await session.ReadAsync())["text"]!.ToString());
        await session.ExecuteAsync("erase_ink", new() { ["slideId"] = "256", ["all"] = true }); Assert.Empty(Ink(Slide(await session.ReadAsync()))); Assert.Contains("Keep this text", (await session.ReadAsync())["text"]!.ToString());
        await session.UndoAsync(); Assert.Single(Ink(Slide(await session.ReadAsync()))); await session.UndoAsync(); Assert.Equal(before, await session.BytesAsync());
    }
}
