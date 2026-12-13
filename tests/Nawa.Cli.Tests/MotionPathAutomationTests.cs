using System.Text.Json.Nodes;
using Nawa.Documents;

namespace Nawa.Cli.Tests;

public sealed class MotionPathAutomationTests
{
    [Fact]
    public async Task MotionDataUsesItsRealParserWhileOtherPathFieldsKeepRootRestrictions()
    {
        var directory = Path.Combine(Path.GetTempPath(), "nawa-motion-cli-test-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(directory);
        try
        {
            var path = Path.Combine(directory, "animation.pptx");
            await using (var document = await new DocumentEngine().CreateAsync(path, "slides", "Motion", "")) { }
            var host = new NativeToolHost(new PathPolicy([directory], true, directory));
            static JsonObject Operation(string svg, string type = "motion", JsonObject? extra = null)
            {
                var args = new JsonObject { ["slideId"] = "256", ["shapeId"] = "2", ["type"] = type, ["path"] = svg };
                if (extra is not null) foreach (var pair in extra) args[pair.Key] = pair.Value?.DeepClone();
                return new() { ["operation"] = "set_shape_animation", ["args"] = args };
            }
            var result = await host.InvokeAsync("slides_apply", new() { ["path"] = path, ["ops"] = new JsonArray(Operation("M 0 0 L 0.25 0 E")) }, default);
            Assert.True(result!["saved"]!.GetValue<bool>());
            var read = await host.InvokeAsync("slides_read", new() { ["path"] = path }, default);
            Assert.Contains("M 0 0 L 0.25 0 E", read!.ToJsonString());
            var unchanged = await File.ReadAllBytesAsync(path);
            await Assert.ThrowsAsync<ArgumentException>(() => host.InvokeAsync("slides_apply", new() { ["path"] = path, ["ops"] = new JsonArray(Operation("../../outside.txt")) }, default));
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => host.InvokeAsync("slides_apply", new() { ["path"] = path, ["ops"] = new JsonArray(Operation(Path.Combine(directory, "..", "private.txt"), "fade")) }, default));
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => host.InvokeAsync("slides_apply", new() { ["path"] = path, ["ops"] = new JsonArray(Operation("M 0 0 L 1 0 E", extra: new JsonObject { ["nested"] = new JsonObject { ["path"] = Path.Combine(directory, "..", "private.txt") } })) }, default));
            Assert.Equal(unchanged, await File.ReadAllBytesAsync(path));
        }
        finally { Directory.Delete(directory, true); }
    }
}
