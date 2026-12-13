using System.Text.Json.Nodes;
using MiPdf;
using MiPdf.Fonts;
using Nawa.Documents;

namespace Nawa.Cli.Tests;

public sealed class PdfObjectAutomationTests : IDisposable
{
    private readonly string directory = Path.Combine(Path.GetTempPath(), "nawa-pdf-cli-test-" + Guid.NewGuid().ToString("N"));
    public PdfObjectAutomationTests() => Directory.CreateDirectory(directory);
    public void Dispose() => Directory.Delete(directory, true);
    private NativeToolHost Host(bool write) => new(new PathPolicy([directory], write, directory));
    private async Task<string> CreateAsync()
    {
        using var document = PdfDocument.Create(); var page = document.AddPage();
        using (var canvas = page.GetCanvas()) canvas.DrawText("Native object command", PdfStandardFont.Helvetica, 18, 70, 700);
        var path = Path.Combine(directory, "source.pdf"); await File.WriteAllBytesAsync(path, document.ToArray()); return path;
    }
    [Fact]
    public async Task ReadonlyToolReturnsIdsAndCliArgumentsReachTheSameNativeQuery()
    {
        var path = await CreateAsync(); var host = Host(false); var before = await File.ReadAllBytesAsync(path);
        Assert.False(Assert.Single(host.Tools, tool => tool.Name == "pdf_objects").Mutating);
        var read = await host.InvokeAsync("pdf_objects", new() { ["path"] = path, ["page"] = 1 }, default);
        Assert.Contains("Native object command", read!["objects"]![0]!["text"]!.GetValue<string>()); Assert.Equal(0, read["revision"]!.GetValue<int>());
        using var output = new StringWriter(); using var error = new StringWriter();
        var exit = await CliRunner.RunAsync(["pdf", "objects", path, "--page", "1", "--root", directory, "--json"], new StringReader(""), output, error);
        Assert.Equal(0, exit); Assert.Contains(read["sourceHash"]!.GetValue<string>(), output.ToString()); Assert.Equal(before, await File.ReadAllBytesAsync(path));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => host.InvokeAsync("pdf_objects", new() { ["path"] = Path.Combine(directory, "..", "outside.pdf"), ["page"] = 1 }, default));
    }
    [Fact]
    public async Task NativeMcpHostUsesReviewedIdsForAtomicMoveAndRejectsReadonlyOrStaleReplay()
    {
        var path = await CreateAsync(); var host = Host(true); var read = (await host.InvokeAsync("pdf_objects", new() { ["path"] = path, ["page"] = 1 }, default))!.AsObject();
        var item = read["objects"]![0]!.AsObject(); var bounds = item["bounds"]!;
        var args = new JsonObject { ["page"] = 1, ["objectIds"] = new JsonArray(item["id"]!.GetValue<string>()), ["x"] = bounds["x"]!.GetValue<double>() + 30, ["y"] = bounds["y"]!.GetValue<double>() - 40, ["width"] = bounds["width"]!.GetValue<double>(), ["height"] = bounds["height"]!.GetValue<double>() };
        var request = new JsonObject { ["path"] = path, ["expectedFileRevision"] = read["fileRevision"]!.DeepClone(), ["ops"] = new JsonArray(new JsonObject { ["operation"] = "transform_objects", ["args"] = args }) };
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Host(false).InvokeAsync("pdf_apply", request, default));
        var result = await host.InvokeAsync("pdf_apply", request, default); Assert.True(result!["saved"]!.GetValue<bool>());
        var moved = PdfNativeObjects.Read(await File.ReadAllBytesAsync(path), 1); Assert.InRange(Math.Abs(moved.Objects[0].Bounds.X - args["x"]!.GetValue<double>()), 0, .02);
        var saved = await File.ReadAllBytesAsync(path);
        var stale = await Assert.ThrowsAsync<DocumentOperationException>(() => host.InvokeAsync("pdf_apply", request, default)); Assert.Equal("FILE_CHANGED", stale.Code);
        request.Remove("expectedFileRevision"); stale = await Assert.ThrowsAsync<DocumentOperationException>(() => host.InvokeAsync("pdf_apply", request, default)); Assert.Equal("STALE_PDF_OBJECTS", stale.Code);
        Assert.Equal(saved, await File.ReadAllBytesAsync(path));
    }
    [Fact]
    public async Task NativeMcpTextEditCarriesTheVerifiedSessionRevisionAndPersistsTheActualText()
    {
        var path = await CreateAsync(); var host = Host(true);
        var read = (await host.InvokeAsync("pdf_objects", new() { ["path"] = path, ["page"] = 1 }, default))!.AsObject();
        var id = read["objects"]![0]!["id"]!.GetValue<string>();
        var request = new JsonObject { ["path"] = path, ["expectedFileRevision"] = read["fileRevision"]!.DeepClone(),
            ["ops"] = new JsonArray(new JsonObject { ["operation"] = "edit_text_object", ["args"] = new JsonObject
            { ["page"] = 1, ["objectIds"] = new JsonArray(id), ["text"] = "Edited through native automation" } }) };
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Host(false).InvokeAsync("pdf_apply", request, default));
        var result = await host.InvokeAsync("pdf_apply", request, default);
        Assert.True(result!["saved"]!.GetValue<bool>());
        var saved = await File.ReadAllBytesAsync(path);
        var edited = Assert.Single(PdfNativeObjects.Read(saved, 1).Objects);
        Assert.Equal("Edited through native automation", edited.Text); Assert.NotEqual(id, edited.Id);
        var stale = await Assert.ThrowsAsync<DocumentOperationException>(() => host.InvokeAsync("pdf_apply", request, default));
        Assert.Equal("FILE_CHANGED", stale.Code); Assert.Equal(saved, await File.ReadAllBytesAsync(path));
    }
}
