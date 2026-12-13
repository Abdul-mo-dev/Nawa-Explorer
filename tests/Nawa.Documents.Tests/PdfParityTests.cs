using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json.Nodes;
using MiPdf;
using MiPdf.Fonts;
using MiPdf.Graphics;
using MiPdf.Images;
using SkiaSharp;
using PigDocument = UglyToad.PdfPig.PdfDocument;

namespace Nawa.Documents.Tests;

public sealed class PdfParityTests : IDisposable
{
    private readonly string folder = Path.Combine(Path.GetTempPath(), "nawa-pdf-parity-" + Guid.NewGuid().ToString("N"));
    private readonly DocumentEngine engine = new();
    public PdfParityTests() => Directory.CreateDirectory(folder);
    public void Dispose() => Directory.Delete(folder, true);
    private async Task<DocumentSession> Open(byte[] bytes, string name = "sample.pdf") { var path = Path.Combine(folder, name); await File.WriteAllBytesAsync(path, bytes); return await engine.OpenAsync(path); }
    private static byte[] Create(params string[] pages)
    {
        using var document = PdfDocument.Create();
        foreach (var text in pages) { var page = document.AddPage(); using var canvas = page.GetCanvas(); canvas.DrawText(text, PdfStandardFont.Helvetica, 18, 50, 750); }
        return document.ToArray();
    }
    [Fact]
    public async Task RedactionRemovesTextAndMetadataAndKeepsUndoAndSourceBytes()
    {
        using var source = PdfDocument.Open(Create("Private 1234 and public information")); source.Info.Title = "Private 1234";
        var original = source.ToArray(); await using var session = await Open(original);
        await session.ExecuteAsync("redact_text", new() { ["text"] = "Private 1234" }); var changed = await session.BytesAsync();
        using var independent = PigDocument.Open(changed); Assert.DoesNotContain("Private 1234", independent.GetPage(1).Text); Assert.Contains("public information", independent.GetPage(1).Text);
        using var parsed = PdfDocument.Open(changed); Assert.DoesNotContain("Private 1234", parsed.Info.Title ?? "");
        Assert.Equal(original, await File.ReadAllBytesAsync(session.Path)); await session.UndoAsync(); Assert.Equal(original, await session.BytesAsync());
        await session.UndoAsync(true); await session.SaveAsync(); Assert.Equal(changed, await File.ReadAllBytesAsync(session.Path));
    }
    [Fact]
    public async Task AreaRedactionRemovesUnderlyingGlyphsAndRejectsOutsidePageAtomically()
    {
        await using var session = await Open(Create("HIDDEN keep")); var before = await session.BytesAsync();
        await Assert.ThrowsAsync<ArgumentException>(() => session.ExecuteAsync("redact_area", new() { ["page"] = 1, ["x"] = -1, ["y"] = 700, ["width"] = 100, ["height"] = 80 })); Assert.Equal(before, await session.BytesAsync());
        await session.ExecuteAsync("redact_area", new() { ["page"] = 1, ["x"] = 49, ["y"] = 740, ["width"] = 75, ["height"] = 35 });
        using var independent = PigDocument.Open(await session.BytesAsync()); Assert.DoesNotContain("HIDDEN", independent.GetPage(1).Text); Assert.Contains("keep", independent.GetPage(1).Text);
    }
    [Fact]
    public async Task AcroFormsValidateFillAndFlattenRealValues()
    {
        using var pdf = PdfDocument.Open(Create("Form")); var form = pdf.GetOrCreateForm(); var field = form.AddTextField(pdf.GetPage(1), "Customer", PdfRectangle.FromSize(50, 600, 250, 30)); field.MaxLength = 20;
        form.AddCheckBox(pdf.GetPage(1), "Accepted", PdfRectangle.FromSize(50, 550, 20, 20));
        await using var session = await Open(pdf.ToArray()); var initial = await session.BytesAsync();
        await Assert.ThrowsAsync<ArgumentException>(() => session.ExecuteAsync("fill_form", new() { ["fields"] = new JsonObject { ["Customer"] = new string('x', 30) } })); Assert.Equal(initial, await session.BytesAsync());
        await session.ExecuteAsync("fill_form", new() { ["fields"] = new JsonObject { ["Customer"] = "Nawa customer", ["Accepted"] = true } });
        var details = (await session.ReadAsync())["structure"]!["fields"]!.AsArray(); Assert.Equal("Nawa customer", details[0]!["value"]!.GetValue<string>());
        using (var current = PdfDocument.Open(await session.BytesAsync())) Assert.True(current.GetForm()!.GetField<MiPdf.Forms.PdfCheckBox>("Accepted")!.IsChecked);
        await session.ExecuteAsync("flatten_form", new()); using var independent = PigDocument.Open(await session.BytesAsync()); Assert.Contains("Nawa customer", independent.GetPage(1).Text);
        Assert.Empty((await session.ReadAsync())["structure"]!["fields"]!.AsArray());
    }
    [Fact]
    public async Task MergeReorderDeleteAndExtractKeepRealPageContent()
    {
        await using var session = await Open(Create("First", "Second"));
        await session.ExecuteAsync("merge_pages", new() { ["documents"] = new JsonArray(new JsonObject { ["base64"] = Convert.ToBase64String(Create("Third")) }), ["index"] = 1 });
        await session.ExecuteAsync("reorder_pages", new() { ["pages"] = new JsonArray(3, 1, 2) });
        using (var independent = PigDocument.Open(await session.BytesAsync())) { Assert.Contains("Second", independent.GetPage(1).Text); Assert.Contains("Third", independent.GetPage(3).Text); }
        var subset = PdfWorkflows.ExtractPages(await session.BytesAsync(), [3, 1]); using (var independent = PigDocument.Open(subset)) { Assert.Equal(2, independent.NumberOfPages); Assert.Contains("Third", independent.GetPage(1).Text); }
        await session.ExecuteAsync("delete_pages", new() { ["pages"] = new JsonArray(2) }); Assert.Equal(2, (await session.ReadAsync())["structure"]!["pages"]!.AsArray().Count);
        await Assert.ThrowsAsync<ArgumentException>(() => session.ExecuteAsync("delete_pages", new() { ["pages"] = new JsonArray(1, 2) }));
    }
    [Fact]
    public async Task ReplaceAndAddTextModifyContentInsteadOfCoveringOldText()
    {
        await using var session = await Open(Create("Old title")); await session.ExecuteAsync("replace_text", new() { ["find"] = "Old", ["replace"] = "New" });
        await session.ExecuteAsync("add_text", new() { ["page"] = 1, ["text"] = "Additional text", ["x"] = 50, ["y"] = 500, ["width"] = 300, ["height"] = 80, ["fontSize"] = 15 });
        using var independent = PigDocument.Open(await session.BytesAsync()); Assert.DoesNotContain("Old", independent.GetPage(1).Text); Assert.Contains("New", independent.GetPage(1).Text); Assert.Contains("Additional text", independent.GetPage(1).Text);
        await session.ExecuteAsync("highlight_text", new() { ["page"] = 1, ["text"] = "Additional text" }); Assert.NotEmpty((await session.ReadAsync())["structure"]!["pages"]![0]!["annotations"]!.AsArray());
        var bytes = await session.BytesAsync(); await Assert.ThrowsAsync<DocumentOperationException>(() => session.ExecuteAsync("add_text", new() { ["page"] = 1, ["text"] = "日本語", ["x"] = 50, ["y"] = 400, ["width"] = 300, ["height"] = 80 })); Assert.Equal(bytes, await session.BytesAsync());
    }
    [Fact]
    public async Task RealCertificateSignatureVerifiesAndSignedOutputCannotBeEdited()
    {
        using var rsa = RSA.Create(2048); var request = new CertificateRequest("CN=Nawa Test Signer", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        using var certificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1)); var pfx = certificate.Export(X509ContentType.Pfx, "test-only");
        var signed = PdfWorkflows.Sign(Create("Signed content"), pfx, "test-only", "Regression test"); var checks = PdfWorkflows.VerifySignatures(signed);
        Assert.True(checks[0]!["integrityValid"]!.GetValue<bool>()); Assert.False(checks[0]!["certificateTrustChecked"]!.GetValue<bool>());
        await using var session = await Open(signed); Assert.False(session.Descriptor()["canSave"]!.GetValue<bool>());
        await Assert.ThrowsAsync<DocumentOperationException>(() => session.ExecuteAsync("redact_text", new() { ["text"] = "Signed" })); Assert.Equal(signed, await session.BytesAsync());
        Assert.Throws<DocumentOperationException>(() => PdfWorkflows.ExtractPages(signed, [1]));
    }
    private static byte[] Scan()
    {
        using var bitmap = new SKBitmap(900, 180); using var canvas = new SKCanvas(bitmap); canvas.Clear(SKColors.White);
        using var face = SKTypeface.FromFamilyName("DejaVu Sans"); using var font = new SKFont(face, 72); using var paint = new SKPaint { Color = SKColors.Black, IsAntialias = true };
        canvas.DrawText("NAWA 123", 30, 112, font, paint); using var image = SKImage.FromBitmap(bitmap); using var encoded = image.Encode(SKEncodedImageFormat.Png, 100); return encoded.ToArray();
    }
    [Fact]
    public async Task OcrReportsActualPlatformReadinessAndHonorsCancellationBeforeInvokingWindows()
    {
        var readiness = await NativeOcr.AvailabilityAsync(); Assert.Equal("windows-media-ocr", readiness.Provider);
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 19041))
        {
            Assert.False(readiness.Available); Assert.Equal("OCR_PLATFORM_UNSUPPORTED", readiness.Code); Assert.Empty(readiness.Languages);
            var error = await Assert.ThrowsAsync<DocumentOperationException>(() => NativeOcr.RecognizeImageAsync(Scan())); Assert.Equal(readiness.Code, error.Code);
        }
        else if (readiness.Available) { Assert.NotNull(readiness.PackageIdentity); Assert.NotEmpty(readiness.Languages); Assert.True(readiness.MaxImageDimension >= 128); }
        else Assert.NotEqual("ready", readiness.Code);
        using var cancellation = new CancellationTokenSource(); cancellation.Cancel(); await Assert.ThrowsAnyAsync<OperationCanceledException>(() => NativeOcr.RecognizeImageAsync(Scan(), cancellationToken: cancellation.Token));
    }
    [Fact]
    public async Task MixedPdfExtractionKeepsEmbeddedTextAndReportsActualOcrReadinessForScannedPage()
    {
        using var pdf = PdfDocument.Open(Create("Embedded evidence")); var scan = pdf.AddPage(); using (var canvas = scan.GetCanvas()) canvas.DrawImage(PdfImage.FromBytes(Scan()), 40, 500, 500, 100);
        var path = Path.Combine(folder, "mixed.pdf"); await File.WriteAllBytesAsync(path, pdf.ToArray());
        var readiness = await NativeOcr.AvailabilityAsync(); var result = await engine.ExtractAsync(path); var blocks = result["blocks"]!.AsArray(); Assert.Equal("text", blocks[0]!["type"]!.GetValue<string>()); Assert.Contains("Embedded evidence", blocks[0]!["text"]!.GetValue<string>());
        if (readiness.Available)
        {
            Assert.Equal("ocr", blocks[1]!["type"]!.GetValue<string>()); Assert.Contains("NAWA", blocks[1]!["text"]!.GetValue<string>(), StringComparison.OrdinalIgnoreCase); Assert.Null(blocks[1]!["confidence"]); Assert.Equal("windows-media-ocr", blocks[1]!["provider"]!.GetValue<string>()); Assert.False(result["metadata"]!["partial"]!.GetValue<bool>());
        }
        else
        {
            Assert.Equal("unavailable", blocks[1]!["type"]!.GetValue<string>()); Assert.Equal(readiness.Code, blocks[1]!["errorCode"]!.GetValue<string>()); Assert.True(result["metadata"]!["partial"]!.GetValue<bool>()); Assert.NotEmpty(result["metadata"]!["warnings"]!.AsArray());
        }
    }
    [Fact]
    public async Task SearchableOcrLayerKeepsRasterAppearanceAndRejectsDuplicateLayers()
    {
        using var pdf = PdfDocument.Create(); var scan = pdf.AddPage(); using (var canvas = scan.GetCanvas()) canvas.DrawImage(PdfImage.FromBytes(Scan()), 40, 500, 500, 100);
        // Known geometry from this generated raster isolates the searchable-layer workflow from OS recognition.
        var recognized = new OcrResult("NAWA 123", null, 900, 180, [new("NAWA", 30, 58, 225, 58), new("123", 330, 58, 134, 58)], "en-US"); await using var session = await Open(pdf.ToArray());
        var before = await PdfRendering.RenderPageAsync(await session.BytesAsync(), 1, 800);
        var words = new JsonArray(recognized.Words.Select(word => (JsonNode)new JsonObject { ["text"] = word.Text, ["x"] = 40 + word.X * 500d / recognized.Width, ["y"] = 500 + (recognized.Height - word.Y - word.Height) * 100d / recognized.Height, ["width"] = word.Width * 500d / recognized.Width, ["height"] = word.Height * 100d / recognized.Height }).ToArray());
        var args = new JsonObject { ["page"] = 1, ["words"] = words };
        await session.ExecuteAsync("add_ocr_text", args);
        using var independent = PigDocument.Open(await session.BytesAsync()); Assert.Contains("NAWA", independent.GetPage(1).Text);
        Assert.Equal(before, await PdfRendering.RenderPageAsync(await session.BytesAsync(), 1, 800));
        await Assert.ThrowsAsync<ArgumentException>(() => session.ExecuteAsync("add_ocr_text", args));
    }
}
