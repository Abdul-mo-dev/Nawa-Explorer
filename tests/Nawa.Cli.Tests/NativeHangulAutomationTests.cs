using System.Security.Cryptography;
using System.Text.Json.Nodes;

namespace Nawa.Cli.Tests;

public sealed partial class NativeAutomationTests
{
    [Theory]
    [InlineData("hwp")]
    [InlineData("hwpx")]
    public async Task HangulCliAndReadonlyMcpExtractUseTheNativeImportAndPreserveTheSource(string extension)
    {
        using var scope = new TestScope(); var source = await File.ReadAllBytesAsync(Path.Combine(AppContext.BaseDirectory, "Fixtures", "Hangul", "test-image." + extension)); var path = Path.Combine(scope.Root, "source." + extension); await File.WriteAllBytesAsync(path, source);
        var output = new StringWriter(); var error = new StringWriter(); var code = await CliRunner.RunAsync(["extract", path, "--json"], new StringReader(""), output, error); Assert.Equal(0, code); Assert.Empty(error.ToString()); Assert.Contains("자리차지", JsonNode.Parse(output.ToString())!["detail"]!["text"]!.GetValue<string>());
        await using var wire = new Wire(scope.Host(false)); await wire.InitializeAsync();
        await wire.SendAsync(new JsonObject { ["jsonrpc"] = "2.0", ["id"] = 2, ["method"] = "tools/call", ["params"] = new JsonObject { ["name"] = "extract", ["arguments"] = new JsonObject { ["path"] = path } } }.ToJsonString());
        var reply = await wire.ReadAsync(); Assert.False(reply["result"]!["isError"]!.GetValue<bool>()); var result = reply["result"]!["structuredContent"]!; Assert.Contains("자리차지", result["text"]!.GetValue<string>()); Assert.NotEmpty(result["blocks"]!.AsArray());
        Assert.Equal(SHA256.HashData(source), SHA256.HashData(await File.ReadAllBytesAsync(path))); Assert.Single(Directory.GetFiles(scope.Root));
    }
}
