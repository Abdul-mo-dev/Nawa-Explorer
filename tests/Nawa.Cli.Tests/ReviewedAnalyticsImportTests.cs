using System.Text.Json.Nodes;
using Nawa.Core.Contracts;

namespace Nawa.Cli.Tests;

public sealed class ReviewedAnalyticsImportTests
{
    private static JsonObject Request() => JsonNode.Parse("""{"source":{"path":"table.csv","headerRow":1},"review":{"sourceHash":"reviewed-hash","reviewed":true,"grain":"One order per row","columns":[{"id":"c1","name":"Order ID","type":"text"}],"invalidValues":"reject"}}""")!.AsObject();
    [Fact]
    public async Task SeparateCommandRepreviewsExactSourceAndCommitsOnlyReviewedSchema()
    {
        var api = new FakeApi(); await ReviewedAnalyticsImport.RunAsync(api, Request());
        Assert.NotNull(api.Commit); Assert.Equal("fresh-preview", api.Commit["previewId"]!.GetValue<string>());
        Assert.Equal("Order ID", api.Commit["columns"]![0]!["name"]!.GetValue<string>()); Assert.Equal("reject", api.Commit["invalidValues"]!.GetValue<string>());
    }
    [Fact]
    public async Task ChangedSourceAndUnreviewedSchemasNeverCommit()
    {
        var api = new FakeApi { Hash = "changed-hash" }; await Assert.ThrowsAsync<IOException>(() => ReviewedAnalyticsImport.RunAsync(api, Request())); Assert.Null(api.Commit);
        var request = Request(); request["review"]!["reviewed"] = false;
        await Assert.ThrowsAsync<ArgumentException>(() => ReviewedAnalyticsImport.RunAsync(api, request)); Assert.Null(api.Commit);
    }
    private sealed class FakeApi : INawaApi
    {
        public string Hash { get; set; } = "reviewed-hash"; public JsonObject? Commit { get; private set; }
        public event Action<NawaEvent>? Event { add { } remove { } }
        public Task<JsonNode?> InvokeAsync(string method, JsonObject? args = null, CancellationToken ct = default)
        {
            if (method == "analytics.previewImport") return Task.FromResult<JsonNode?>(new JsonObject { ["previewId"] = "fresh-preview", ["sourceHash"] = Hash });
            Assert.Equal("analytics.commitImport", method); Commit = (JsonObject)args!.DeepClone(); return Task.FromResult<JsonNode?>(new JsonObject { ["id"] = "dataset" });
        }
    }
}
