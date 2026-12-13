using System.Text;
using System.Text.Json.Nodes;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Validation;
using Nawa.Core.Contracts;
using SkiaSharp;
using W = DocumentFormat.OpenXml.Wordprocessing;

namespace Nawa.Documents.Tests;

public sealed class SourceConversionTests : IDisposable
{
    private readonly string folder = Path.Combine(Path.GetTempPath(), "nawa-source-convert-" + Guid.NewGuid().ToString("N"));
    public SourceConversionTests() => Directory.CreateDirectory(folder);
    public void Dispose() => Directory.Delete(folder, true);

    [Fact]
    public async Task MarkdownProducesSchemaValidEditableWordWithHeadingsListsTablesAndLinks()
    {
        const string source = "# Quarterly 日本語 العربية\n\n**Strong** and *emphasis* with [a link](https://example.com/report).\n\n1. First\n2. Second\n\n- Parent\n  - Child\n\n| Label | Value |\n| --- | ---: |\n| Revenue | 1250 |\n\n```csharp\nvar value = 1;\n```\n";
        var result = await NativeSourceConverter.ConvertAsync("markdown", Encoding.UTF8.GetBytes(source), "docx");
        using var document = WordprocessingDocument.Open(new MemoryStream(result.Bytes, false), false); AssertValid(document);
        var body = document.MainDocumentPart!.Document!.Body!;
        Assert.Contains("Quarterly 日本語 العربية", body.InnerText);
        Assert.Contains(body.Descendants<W.OutlineLevel>(), level => level.Val?.Value == 0);
        Assert.NotEmpty(body.Descendants<W.Bold>()); Assert.NotEmpty(body.Descendants<W.Italic>());
        Assert.Equal(4, body.Descendants<W.NumberingProperties>().Count());
        Assert.NotNull(document.MainDocumentPart.NumberingDefinitionsPart);
        Assert.Single(body.Descendants<W.Table>());
        Assert.Equal("https://example.com/report", Assert.Single(document.MainDocumentPart.HyperlinkRelationships).Uri.ToString());
        var path = Path.Combine(folder, "converted.docx"); await File.WriteAllBytesAsync(path, result.Bytes);
        await using var reopened = await new DocumentEngine().OpenAsync(path);
        Assert.Contains("Revenue", (await reopened.ReadAsync())["text"]!.GetValue<string>());
        Assert.NotEmpty(result.Warnings);
    }

    [Fact]
    public async Task HtmlConversionUsesVisibleContentAndEmbedsBitmapWithoutExecutingOrFetchingResources()
    {
        var image = Convert.ToBase64String(Picture());
        var html = "<html><head><style>p{color:red}</style><script>hidden-secret()</script></head><body>" +
            "<h2>Summary</h2><p dir='rtl' style='text-align:right;color:#123456'>العربية <strong>Bold</strong></p>" +
            "<p hidden>hidden-secret</p><p style='display:none'>hidden-secret</p><p>Shown <span hidden>hidden-secret</span></p>" +
            "<script>hidden-secret()</script><iframe src='https://example.com'>hidden-secret</iframe>" +
            "<img alt='Embedded chart' src='data:image/png;base64," + image + "'><img alt='Remote omitted' src='https://invalid.example.test/chart.png'>" +
            "<table><tr><th colspan='2'>Total</th></tr><tr><td>A</td><td>B</td></tr></table></body></html>";
        var result = await NativeSourceConverter.ConvertAsync("html", Encoding.UTF8.GetBytes(html), "docx");
        using var document = WordprocessingDocument.Open(new MemoryStream(result.Bytes, false), false); AssertValid(document);
        var body = document.MainDocumentPart!.Document!.Body!;
        Assert.DoesNotContain("hidden-secret", body.InnerText);
        Assert.Contains("العربية", body.InnerText); Assert.Contains("Remote omitted", body.InnerText);
        Assert.Single(document.MainDocumentPart.ImageParts); Assert.Single(body.Descendants<W.Drawing>());
        Assert.Single(body.Descendants<W.BiDi>()); Assert.Single(body.Descendants<W.GridSpan>());
        Assert.Contains(result.Warnings, warning => warning.Contains("Remote resources", StringComparison.Ordinal));
    }

    [Fact]
    public async Task LocalImagesRequireOptInAndCannotEscapeTheirSourceDirectory()
    {
        var sourceDirectory = Path.Combine(folder, "source"); Directory.CreateDirectory(sourceDirectory);
        var sourcePath = Path.Combine(sourceDirectory, "report.html");
        await File.WriteAllBytesAsync(Path.Combine(sourceDirectory, "local.png"), Picture());
        await File.WriteAllBytesAsync(Path.Combine(folder, "private.png"), Picture());
        const string html = "<p>Images</p><img alt='Local' src='local.png'><img alt='Outside' src='../private.png'><img alt='Encoded traversal' src='%2e%2e/private.png'>";
        var withoutAccess = await NativeSourceConverter.ConvertAsync("html", Encoding.UTF8.GetBytes(html), "docx", sourcePath);
        using (var document = WordprocessingDocument.Open(new MemoryStream(withoutAccess.Bytes, false), false)) Assert.Empty(document.MainDocumentPart!.ImageParts);
        var withAccess = await NativeSourceConverter.ConvertAsync("html", Encoding.UTF8.GetBytes(html), "docx", sourcePath, true);
        using (var document = WordprocessingDocument.Open(new MemoryStream(withAccess.Bytes, false), false)) { AssertValid(document); Assert.Single(document.MainDocumentPart!.ImageParts); }
        Assert.Contains(withAccess.Warnings, warning => warning.Contains("outside the source folder", StringComparison.Ordinal));
        if (!OperatingSystem.IsWindows())
        {
            File.CreateSymbolicLink(Path.Combine(sourceDirectory, "symlink.png"), Path.Combine(folder, "private.png"));
            var symlink = await NativeSourceConverter.ConvertAsync("html", Encoding.UTF8.GetBytes("<img src='symlink.png'>"), "docx", sourcePath, true);
            using var document = WordprocessingDocument.Open(new MemoryStream(symlink.Bytes, false), false); Assert.Empty(document.MainDocumentPart!.ImageParts);
        }
    }

    [Fact]
    public async Task ConversionRespectsUnicodeBomAndCancellation()
    {
        var encoded = new UnicodeEncoding(false, true, true); var bytes = encoded.GetPreamble().Concat(encoded.GetBytes("# 日本語 العربية")).ToArray();
        var result = await NativeSourceConverter.ConvertAsync("markdown", bytes, "docx");
        using var document = WordprocessingDocument.Open(new MemoryStream(result.Bytes, false), false); Assert.Contains("日本語 العربية", document.MainDocumentPart!.Document!.InnerText);
        using var cancelled = new CancellationTokenSource(); cancelled.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => NativeSourceConverter.ConvertAsync("markdown", bytes, "docx", ct: cancelled.Token));
    }

    [Fact]
    public async Task SourceExportConvertsCurrentUnsavedRevisionAndPreservesSourceUndoAndOverwriteGuards()
    {
        var source = Path.Combine(folder, "source.md"); var target = Path.Combine(folder, "converted.docx");
        var original = Encoding.UTF8.GetBytes("# Original"); await File.WriteAllBytesAsync(source, original);
        await using var module = new DocumentModule(new NoNative(), new()); var opened = await module.InvokeAsync("documents.open", new() { ["path"] = source }); var id = opened!["id"]!.GetValue<string>();
        await module.InvokeAsync("documents.setText", new() { ["id"] = id, ["content"] = "# Unsaved revision 日本語", ["expectedRevision"] = 0 });
        var args = new JsonObject { ["id"] = id, ["path"] = target, ["format"] = "docx", ["expectedRevision"] = 0 };
        Assert.Equal("STALE_REVISION", (await Assert.ThrowsAsync<DocumentOperationException>(() => module.InvokeAsync("documents.export", args))).Code); Assert.False(File.Exists(target));
        args["expectedRevision"] = 1; var receipt = await module.InvokeAsync("documents.export", args);
        Assert.Equal(1, receipt!["documentRevision"]!.GetValue<long>());
        var output = await File.ReadAllBytesAsync(target); using (var word = WordprocessingDocument.Open(new MemoryStream(output, false), false)) Assert.Contains("Unsaved revision 日本語", word.MainDocumentPart!.Document!.InnerText);
        Assert.Equal(original, await File.ReadAllBytesAsync(source)); Assert.True((await module.InvokeAsync("documents.dirty", new() { ["id"] = id }))!["dirty"]!.GetValue<bool>());
        await Assert.ThrowsAsync<IOException>(() => module.InvokeAsync("documents.export", args)); Assert.Equal(output, await File.ReadAllBytesAsync(target));
        await module.InvokeAsync("documents.undo", new() { ["id"] = id });
        Assert.Contains("Original", (await module.InvokeAsync("documents.read", new() { ["id"] = id }))!["text"]!.GetValue<string>());
    }

    [Fact]
    public async Task MarkdownHtmlAndWordSourceExportsContainRealContentAndExplicitFidelityWarnings()
    {
        const string markdown = "# Report\n\n**Visible** <script>alert('untrusted')</script>\n\n| Name | Count |\n| --- | --- |\n| Sample | 2 |\n";
        var html = await NativeSourceConverter.ConvertAsync("markdown", Encoding.UTF8.GetBytes(markdown), "html"); var htmlText = Encoding.UTF8.GetString(html.Bytes);
        Assert.Contains("<h1>Report</h1>", htmlText); Assert.Contains("Content-Security-Policy", htmlText); Assert.DoesNotContain("<script>", htmlText);
        var word = await NativeSourceConverter.ConvertAsync("markdown", Encoding.UTF8.GetBytes(markdown), "docx");
        var extracted = await NativeSourceConverter.ConvertAsync("docs", word.Bytes, "md");
        Assert.Contains("# **Report**", Encoding.UTF8.GetString(extracted.Bytes)); Assert.Contains("| Sample | 2 |", Encoding.UTF8.GetString(extracted.Bytes));
        Assert.Contains(extracted.Warnings, warning => warning.Contains("Page layout", StringComparison.Ordinal));
        var web = await NativeSourceConverter.ConvertAsync("docs", word.Bytes, "html"); Assert.Contains("<table>", Encoding.UTF8.GetString(web.Bytes));
    }

    private static void AssertValid(OpenXmlPackage document)
    {
        var errors = new OpenXmlValidator(DocumentFormat.OpenXml.FileFormatVersions.Microsoft365).Validate(document).Select(error => error.Description + " " + error.Path?.XPath).Take(12).ToArray();
        Assert.True(errors.Length == 0, string.Join('\n', errors));
    }
    private static byte[] Picture()
    {
        using var bitmap = new SKBitmap(12, 8); bitmap.Erase(SKColors.SteelBlue); using var image = SKImage.FromBitmap(bitmap); using var data = image.Encode(SKEncodedImageFormat.Png, 100); return data.ToArray();
    }
    private sealed class NoNative : INativeHost { public Task<JsonNode?> InvokeAsync(string operation, JsonObject args, CancellationToken ct = default) => throw new InvalidOperationException("Source conversion must not invoke a browser or external converter."); }
}
