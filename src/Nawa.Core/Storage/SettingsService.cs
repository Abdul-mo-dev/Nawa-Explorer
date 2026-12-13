using System.Text.Json.Nodes;
using Nawa.Core.Contracts;
using Nawa.Core.Security;

namespace Nawa.Core.Storage;

public sealed class SettingsService(NawaEnvironment environment, NawaEventBus events) : INawaModule
{
    private readonly AtomicJsonStore store = new(Path.Combine(environment.DataDirectory, "settings.json"), Defaults);
    public static JsonObject Defaults() => new()
    {
        ["language"] = "en", ["theme"] = "system", ["documentTheme"] = "light", ["pattern"] = "arabesque", ["fontSize"] = 14,
        ["autoSave"] = false, ["autoSaveIntervalSeconds"] = 60, ["defaultSaveDirectory"] = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
        ["chatSide"] = "right", ["showToolDetails"] = true, ["confirmDestructiveActions"] = true,
        ["embeddingModelId"] = "", ["chunkSize"] = 1600, ["chunkOverlap"] = 200, ["retrievalLimit"] = 8,
        ["systemPrompt"] = "", ["maxToolRounds"] = 24, ["defaultModelId"] = "", ["imageModelId"] = "", ["updatedAt"] = 0L,
        ["spellcheck"] = true, ["openChatInNewDocuments"] = true,
        ["mxcEnabled"] = false, ["mxcNetworkAccess"] = "none",
        ["mxcReadOnlyPaths"] = new JsonArray(), ["mxcReadWritePaths"] = new JsonArray(), ["mxcDeniedPaths"] = new JsonArray(),
        ["mxcMaxCommandSeconds"] = 120, ["mxcMaxOutputKiB"] = 64
    };
    public bool CanHandle(string method) => method.StartsWith("settings.", StringComparison.Ordinal);
    public async Task<JsonNode?> InvokeAsync(string method, JsonObject args, CancellationToken ct = default)
    {
        if (method == "settings.get") return await store.ReadAsync(ct);
        if (method == "settings.update")
        {
            var patch = args["patch"] as JsonObject ?? args;
            var updated = await store.UpdateAsync(current =>
            {
                foreach (var (key, value) in patch)
                {
                    if (key is "apiKey" or "token" or "password") throw new ArgumentException("Credentials must be saved through the protected account or model store.");
                    if (key == "language" && value?.GetValue<string>() is not ("en" or "ja" or "ar")) throw new ArgumentException("Unsupported language.");
                    if (key == "theme" && value?.GetValue<string>() is not ("light" or "dark" or "system")) throw new ArgumentException("Unsupported theme.");
                    current[key] = value?.DeepClone();
                }
                _ = AgentSecurityPolicy.FromSettings(current);
                current["updatedAt"] = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(); return current;
            }, ct);
            events.Publish("settings.changed", updated); return updated;
        }
        if (method == "settings.reset") { var value = await store.UpdateAsync(_ => Defaults(), ct); events.Publish("settings.changed", value); return value; }
        throw new NotSupportedException(method);
    }
}
