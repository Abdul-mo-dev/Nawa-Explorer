using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json.Nodes;
using MiPdf;
using MiPdf.Fonts;
using MiPdf.Graphics;
using MiPdf.Images;
using Nawa.Core.Contracts;
using SkiaSharp;
using PigDocument = UglyToad.PdfPig.PdfDocument;

namespace Nawa.Documents.Tests;

public sealed class PdfNativeObjectTests : IDisposable
{
    private readonly string directory = Path.Combine(Path.GetTempPath(), "nawa-pdf-object-test-" + Guid.NewGuid().ToString("N"));
    public PdfNativeObjectTests() => Directory.CreateDirectory(directory);
    public void Dispose() => Directory.Delete(directory, true);
    private async Task<DocumentSession> OpenAsync(byte[] bytes)
    {
        var path = Path.Combine(directory, Guid.NewGuid().ToString("N") + ".pdf"); await File.WriteAllBytesAsync(path, bytes); return await new DocumentEngine().OpenAsync(path);
    }
    private static byte[] Fixture(int rotation = 0)
    {
        using var document = PdfDocument.Create(); var page = document.AddPage(); page.CropBox = new(20, 30, 560, 800); page.Rotation = rotation;
        using (var canvas = page.GetCanvas())
        {
            canvas.DrawText("First movable line", PdfStandardFont.Helvetica, 18, 70, 720);
            canvas.DrawText("Indented second line", PdfStandardFont.Helvetica, 18, 90, 690);
            canvas.DrawText("Unchanged reference", PdfStandardFont.Helvetica, 16, 70, 600);
            canvas.SetFillColor(PdfColor.Red); canvas.Rectangle(50, 100, 100, 100).Fill();
            canvas.SetFillColor(PdfColor.Blue); canvas.Rectangle(100, 150, 100, 100).Fill();
            using var bitmap = new SKBitmap(40, 40); using var raster = new SKCanvas(bitmap); raster.Clear(SKColors.Green);
            using var image = SKImage.FromBitmap(bitmap); using var encoded = image.Encode(SKEncodedImageFormat.Png, 100);
            canvas.DrawImage(PdfImage.FromBytes(encoded.ToArray()), 300, 300, 80, 80);
        }
        return document.ToArray();
    }
    private static JsonObject Select(PdfNativeObjectPage page, params PdfNativeObject[] objects) => new()
    {
        ["page"] = page.Page, ["objectIds"] = new JsonArray(objects.Select(item => (JsonNode?)JsonValue.Create(item.Id)).ToArray())
    };
    private static JsonObject Transform(PdfNativeObjectPage page, PdfOcrBounds target, params PdfNativeObject[] objects)
    {
        var args = Select(page, objects); args["x"] = target.X; args["y"] = target.Y; args["width"] = target.Width; args["height"] = target.Height; return args;
    }
    private static PdfNativeObject Text(PdfNativeObjectPage page, string phrase) => Assert.Single(page.Objects, item => item.Kind == "text" && item.Text.Contains(phrase, StringComparison.Ordinal));
    private static void Close(double expected, double actual) => Assert.InRange(Math.Abs(expected - actual), 0, .02);

    [Fact]
    public void InventoryReturnsActualTextImageAndVectorObjectsWithHashBoundIds()
    {
        var bytes = Fixture(); var inventory = PdfNativeObjects.Read(bytes, 1);
        Assert.Equal(1, inventory.Page); Assert.Equal(0, inventory.Rotation); Assert.Equal(20, inventory.CropBox.X); Assert.Equal(30, inventory.CropBox.Y);
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(bytes)), inventory.SourceHash);
        Assert.Equal(6, inventory.Objects.Count); Assert.Equal(3, inventory.Objects.Count(item => item.Kind == "text")); Assert.Equal(2, inventory.Objects.Count(item => item.Kind == "path")); Assert.Single(inventory.Objects, item => item.Kind == "image");
        Assert.All(inventory.Objects, item => { Assert.Contains(inventory.SourceHash, item.Id); Assert.Equal(6, item.Matrix.Length); Assert.True(item.Visible); });
        Assert.Contains("First movable line", Text(inventory, "First").Text);
        Assert.Throws<ArgumentException>(() => PdfNativeObjects.Read(bytes, 0));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(90)]
    [InlineData(180)]
    [InlineData(270)]
    public async Task MovePreservesActualGlyphsFontsIndentsAndPageRotation(int rotation)
    {
        var bytes = Fixture(rotation); await using var session = await OpenAsync(bytes);
        var before = PdfNativeObjects.Read(bytes, 1); var first = Text(before, "First"); var second = Text(before, "Indented"); var untouched = Text(before, "Unchanged");
        var union = PdfNativeObjects.Union([first.Bounds, second.Bounds]); var target = union with { X = union.X + 35, Y = union.Y - 70 };
        await session.ExecuteAsync("transform_objects", Transform(before, target, first, second), 0);
        var changed = await session.BytesAsync(); var after = PdfNativeObjects.Read(changed, 1); var newFirst = Text(after, "First"); var newSecond = Text(after, "Indented");
        Close(first.Bounds.X + 35, newFirst.Bounds.X); Close(first.Bounds.Y - 70, newFirst.Bounds.Y); Close(first.Bounds.Width, newFirst.Bounds.Width); Close(first.Bounds.Height, newFirst.Bounds.Height);
        Close(second.Bounds.X - first.Bounds.X, newSecond.Bounds.X - newFirst.Bounds.X); Close(second.Bounds.Y - first.Bounds.Y, newSecond.Bounds.Y - newFirst.Bounds.Y);
        Assert.Equal(untouched.Bounds, Text(after, "Unchanged").Bounds); Assert.Equal(rotation, after.Rotation);
        using var independent = PigDocument.Open(changed); Assert.Contains("First movable line", independent.GetPage(1).Text); Assert.Contains("Indented second line", independent.GetPage(1).Text);
        Assert.Equal(bytes, await File.ReadAllBytesAsync(session.Path)); await session.UndoAsync(); Assert.Equal(bytes, await session.BytesAsync());
    }

    [Fact]
    public async Task ImageResizeChangesTheRealImageTransformAndKeepsRasterPixels()
    {
        await using var session = await OpenAsync(Fixture()); var before = PdfNativeObjects.Read(await session.BytesAsync(), 1); var image = Assert.Single(before.Objects, item => item.Kind == "image");
        await session.ExecuteAsync("transform_objects", Transform(before, new(260, 280, 160, 120), image), 0);
        var changed = await session.BytesAsync(); var resized = Assert.Single(PdfNativeObjects.Read(changed, 1).Objects, item => item.Kind == "image");
        Close(260, resized.Bounds.X); Close(280, resized.Bounds.Y); Close(160, resized.Bounds.Width); Close(120, resized.Bounds.Height);
        using var png = SKBitmap.Decode(await PdfRegionCapture.RenderRegionAsync(changed, 1, new(280, 300, 80, 60), 200));
        var pixel = png.GetPixel(png.Width / 2, png.Height / 2); Assert.True(pixel.Green > 100 && pixel.Red < 5 && pixel.Blue < 5);
    }

    [Fact]
    public async Task StackingChangesRealOverlapAndDeleteRemovesContentWithUndo()
    {
        await using var session = await OpenAsync(Fixture()); var inventory = PdfNativeObjects.Read(await session.BytesAsync(), 1); var red = Assert.Single(inventory.Objects, item => item.Kind == "path" && item.Bounds.X < 60);
        var args = Select(inventory, red); args["position"] = "front"; await session.ExecuteAsync("reorder_objects", args, 0);
        var stacked = await session.BytesAsync(); using var overlap = SKBitmap.Decode(await PdfRegionCapture.RenderRegionAsync(stacked, 1, new(110, 160, 20, 20), 100));
        var pixel = overlap.GetPixel(overlap.Width / 2, overlap.Height / 2); Assert.True(pixel.Red > 240 && pixel.Blue < 10, $"Wrong stacking color: {pixel}");
        inventory = PdfNativeObjects.Read(stacked, 1); var text = Text(inventory, "First"); await session.ExecuteAsync("delete_objects", Select(inventory, text), 1);
        using (var independent = PigDocument.Open(await session.BytesAsync())) { Assert.DoesNotContain("First movable line", independent.GetPage(1).Text); Assert.Contains("Indented second line", independent.GetPage(1).Text); }
        await session.UndoAsync(); Assert.Equal(stacked, await session.BytesAsync());
    }

    [Fact]
    public async Task StaleRevisionStaleIdsAndInvalidGeometryLeaveTheSessionUnchanged()
    {
        await using var session = await OpenAsync(Fixture()); var original = await session.BytesAsync(); var inventory = PdfNativeObjects.Read(original, 1); var first = Text(inventory, "First"); var args = Transform(inventory, first.Bounds with { X = first.Bounds.X + 20 }, first);
        var missing = await Assert.ThrowsAsync<DocumentOperationException>(() => session.ExecuteAsync("transform_objects", args)); Assert.Equal("REVISION_REQUIRED", missing.Code);
        await Assert.ThrowsAsync<ArgumentException>(() => session.ExecuteAsync("transform_objects", Transform(inventory, new(-100, 0, 10, 10), first), 0)); Assert.Equal(original, await session.BytesAsync());
        await session.ExecuteAsync("transform_objects", args, 0); var changed = await session.BytesAsync();
        var staleRevision = await Assert.ThrowsAsync<DocumentOperationException>(() => session.ExecuteAsync("delete_objects", Select(inventory, first), 0)); Assert.Equal("STALE_REVISION", staleRevision.Code);
        var staleId = await Assert.ThrowsAsync<DocumentOperationException>(() => session.ExecuteAsync("delete_objects", Select(inventory, first), 1)); Assert.Equal("STALE_PDF_OBJECTS", staleId.Code); Assert.Equal(changed, await session.BytesAsync());
    }

    [Fact]
    public async Task ReadRouteRequiresTheReviewedRevisionAndCannotBypassSignedDocumentGuards()
    {
        var path = Path.Combine(directory, "query.pdf"); await File.WriteAllBytesAsync(path, Fixture());
        await using var module = new DocumentModule(new NoNativeHost(), new()); var opened = await module.InvokeAsync("documents.open", new() { ["path"] = path }); var id = opened!["id"]!.GetValue<string>();
        await Assert.ThrowsAsync<DocumentOperationException>(() => module.InvokeAsync("documents.pdfObjects", new() { ["id"] = id, ["page"] = 1 }));
        var response = await module.InvokeAsync("documents.pdfObjects", new() { ["documentId"] = id, ["page"] = 1, ["expectedRevision"] = 0 }); Assert.Equal(0, response!["revision"]!.GetValue<long>()); Assert.Equal(6, response["objects"]!.AsArray().Count);
        using var rsa = RSA.Create(2048); var request = new CertificateRequest("CN=Nawa PDF object fixture", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        using var certificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1)); var signed = PdfWorkflows.Sign(Fixture(), certificate.Export(X509ContentType.Pfx, "test"), "test");
        await using var session = await OpenAsync(signed); var objects = PdfNativeObjects.Read(signed, 1);
        await Assert.ThrowsAsync<DocumentOperationException>(() => session.ExecuteAsync("delete_objects", Select(objects, Text(objects, "First")), 0)); Assert.Equal(signed, await session.BytesAsync());
    }

    [Fact]
    public async Task NativeInventoryAndRenderingSharePdfiumSerialization()
    {
        var bytes = Fixture();
        var tasks = Enumerable.Range(0, 12).Select(async index =>
        {
            if (index % 2 == 0) Assert.Equal(6, (await PdfNativeObjects.ReadAsync(bytes, 1)).Objects.Count);
            else Assert.NotEmpty(await PdfRendering.RenderPageAsync(bytes, 1, 250));
        });
        await Task.WhenAll(tasks);
    }
    private sealed class NoNativeHost : INativeHost
    {
        public Task<JsonNode?> InvokeAsync(string operation, JsonObject args, CancellationToken ct = default) => throw new NotSupportedException(operation);
    }
}
