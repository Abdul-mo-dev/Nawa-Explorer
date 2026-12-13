using System.Text.Json.Nodes;
using Nawa.Documents;

namespace Nawa.Cli.Tests;

public sealed class SpreadsheetTraceAutomationTests : IDisposable
{
    private readonly string directory = Path.Combine(Path.GetTempPath(), "nawa-trace-cli-" + Guid.NewGuid().ToString("N"));
    public SpreadsheetTraceAutomationTests() => Directory.CreateDirectory(directory);
    public void Dispose() => Directory.Delete(directory, true);

    [Fact]
    public async Task ReadonlyMcpAndCliTraceTheSameFileWithoutWritingAndRejectStaleHashes()
    {
        var path = Path.Combine(directory, "source.xlsx");
        var engine = new DocumentEngine();
        await using (var session = await engine.CreateAsync(path, "sheets"))
        {
            await session.ExecuteAsync("set_cells", new() { ["sheetId"] = "1", ["cells"] = JsonNode.Parse("""[{"address":"A1","value":3},{"address":"A2","value":4},{"address":"B1","formula":"SUM(A1:A2)"}]""") });
            await session.SaveAsync();
        }
        var before = await File.ReadAllBytesAsync(path);
        var host = new NativeToolHost(new PathPolicy([directory], false, directory));
        Assert.False(Assert.Single(host.Tools, tool => tool.Name == "sheet_trace").Mutating);
        var result = (await host.InvokeAsync("sheet_trace", new() { ["path"] = path, ["sheetId"] = "1", ["address"] = "B1" }, default))!.AsObject();
        Assert.True(result["complete"]!.GetValue<bool>());
        Assert.Equal("A1:A2", Assert.Single(result["references"]!.AsArray())!["range"]!.ToString());
        using var output = new StringWriter(); using var error = new StringWriter();
        var exit = await CliRunner.RunAsync(["sheet", "trace", path, "--sheet", "1", "--cell", "A1", "--direction", "dependents", "--root", directory, "--json"], new StringReader(""), output, error);
        Assert.Equal(0, exit); Assert.Contains("B1", output.ToString()); Assert.Equal(before, await File.ReadAllBytesAsync(path));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => host.InvokeAsync("sheet_trace", new() { ["path"] = Path.Combine(directory, "..", "outside.xlsx"), ["sheetId"] = "1", ["address"] = "A1" }, default));
        var stale = await Assert.ThrowsAsync<DocumentOperationException>(() => host.InvokeAsync("sheet_trace", new() { ["path"] = path, ["sheetId"] = "1", ["address"] = "A1", ["expectedFileRevision"] = new string('0', 64) }, default));
        Assert.Equal("FILE_CHANGED", stale.Code); Assert.Equal(before, await File.ReadAllBytesAsync(path));
    }
}
