using System.Text;
using System.Text.Json.Nodes;
using Nawa.Documents;

namespace Nawa.Cli.Tests;

public sealed class NativeExportTests : IDisposable
{
    private readonly string folder = Path.Combine(Path.GetTempPath(), "nawa-export-" + Guid.NewGuid().ToString("N"));
    private string Root => Path.Combine(folder, "granted");
    public NativeExportTests() => Directory.CreateDirectory(Root);
    public void Dispose() => Directory.Delete(folder, true);
    private NativeToolHost Host(bool write = true) => new(new PathPolicy([Root], write, Root));

    [Fact]
    public async Task NativeWordExportWritesRealPdfWithoutChangingSource()
    {
        var source = Path.Combine(Root, "word.docx"); var output = Path.Combine(Root, "word.pdf");
        await using (var session = await new DocumentEngine().CreateAsync(source, "docs", content: "Native exported document\n日本語\nالعربية")) { }
        var original = await File.ReadAllBytesAsync(source);
        var result = await Host().InvokeAsync("docs_export", new() { ["path"] = source, ["out"] = output }, default);
        Assert.True(result!["exported"]!.GetValue<bool>()); Assert.Equal("not-checked", result["verificationStatus"]!.GetValue<string>());
        Assert.StartsWith("%PDF-", Encoding.ASCII.GetString(await File.ReadAllBytesAsync(output), 0, 8)); Assert.Equal(original, await File.ReadAllBytesAsync(source));
        var parsed = await Host(false).InvokeAsync("pdf_read", new() { ["path"] = output }, default); Assert.NotEmpty(parsed!["structure"]!["pages"]!.AsArray());
        var extracted = parsed["text"]!.GetValue<string>().Normalize(NormalizationForm.FormKC);
        Assert.Contains("Native exported document", extracted); Assert.Contains("日本語", extracted);
        Assert.All("العربية".Distinct(), letter => Assert.Contains(letter, extracted));
        using var rendered = SkiaSharp.SKBitmap.Decode(await PdfRendering.RenderPageAsync(await File.ReadAllBytesAsync(output), 1, 800));
        Assert.NotNull(rendered); Assert.True(rendered.Pixels.Count(pixel => pixel.Alpha > 0 && Math.Min(pixel.Red, Math.Min(pixel.Green, pixel.Blue)) < 235) > 100, "Independent PDF rendering should contain visible document content, not a blank page.");
    }

    [Fact]
    public async Task ExportRequiresWriteGrantNewDestinationAndPinnedRoot()
    {
        var source = Path.Combine(Root, "note.md"); await File.WriteAllTextAsync(source, "Source body"); var target = Path.Combine(Root, "note.txt");
        var args = new JsonObject { ["path"] = source, ["out"] = target };
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Host(false).InvokeAsync("export", args, default));
        await Host().InvokeAsync("export", args, default); Assert.Equal("Source body", await File.ReadAllTextAsync(target));
        await Assert.ThrowsAsync<IOException>(() => Host().InvokeAsync("export", args, default));
        args["out"] = Path.Combine(folder, "outside.txt"); await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Host().InvokeAsync("export", args, default));
        args["out"] = source; await Assert.ThrowsAsync<ArgumentException>(() => Host().InvokeAsync("export", args, default));
        Assert.Equal("Source body", await File.ReadAllTextAsync(source));
    }

    [Fact]
    public async Task CommandLineExportsSelectedWorksheetWithQuotedValues()
    {
        var source = Path.Combine(Root, "table.xlsx"); var output = Path.Combine(Root, "table.csv");
        await using (var session = await new DocumentEngine().CreateAsync(source, "sheets", content: "Name\tCount\nA,B\t2")) { }
        var stdout = new StringWriter(); var stderr = new StringWriter();
        var code = await CliRunner.RunAsync(["sheet", "export", source, "--out", output, "--sheet", "1", "--json"], new StringReader(""), stdout, stderr);
        Assert.Equal(0, code); Assert.Empty(stderr.ToString()); Assert.Contains("\"A,B\",2", await File.ReadAllTextAsync(output));
        Assert.Equal("csv", JsonNode.Parse(stdout.ToString())!["detail"]!["format"]!.GetValue<string>());
    }
}
