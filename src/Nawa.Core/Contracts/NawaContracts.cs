using System.Text.Json.Nodes;

namespace Nawa.Core.Contracts;

/// <summary>All paths belong to this installation/profile; no repository layout is required.</summary>
public sealed record NawaEnvironment(string DataDirectory, string ApplicationDirectory, string AssetsDirectory);
public sealed record NawaEvent(string Type, JsonNode? Data, string? ConversationId = null);

public interface INawaApi
{
    Task<JsonNode?> InvokeAsync(string method, JsonObject? args = null, CancellationToken ct = default);
    event Action<NawaEvent>? Event;
}

public interface INawaModule
{
    bool CanHandle(string method);
    Task<JsonNode?> InvokeAsync(string method, JsonObject args, CancellationToken ct = default);
}

public sealed class NawaEventBus
{
    public event Action<NawaEvent>? Published;
    public void Publish(string type, JsonNode? data = null, string? conversationId = null)
    {
        var item = new NawaEvent(type, data, conversationId);
        foreach (var handler in Published?.GetInvocationList() ?? [])
        {
            try { ((Action<NawaEvent>)handler)(item); }
            catch (ObjectDisposedException) { }
            catch (InvalidOperationException) { }
        }
    }
}

public interface ISecretStore
{
    Task<string?> GetAsync(string key, CancellationToken ct = default);
    Task SetAsync(string key, string value, CancellationToken ct = default);
    Task RemoveAsync(string key, CancellationToken ct = default);
}

public interface IConversationStore
{
    Task<JsonArray> ListAsync(CancellationToken ct = default);
    Task<JsonObject> CreateAsync(string title, string mode, string? workspaceId = null, CancellationToken ct = default);
    Task<JsonObject?> GetAsync(string id, CancellationToken ct = default);
    Task<JsonObject> AppendAsync(string conversationId, string role, string content, JsonNode? metadata = null, CancellationToken ct = default);
    Task UpdateAsync(string id, JsonObject patch, CancellationToken ct = default);
    Task DeleteAsync(string id, CancellationToken ct = default);
}

public interface INativeHost
{
    bool IsDesktop => false;
    Task<JsonNode?> InvokeAsync(string operation, JsonObject args, CancellationToken ct = default);
}

public interface IEditorConversationStore
{
    Task<JsonObject?> LoadEditorSessionAsync(string conversationId, CancellationToken ct = default);
    Task<int> SaveEditorSessionAsync(string conversationId, int revision, JsonObject state, CancellationToken ct = default);
}

public static class JsonArgs
{
    public static string Required(this JsonObject obj, string key) =>
        obj[key]?.GetValue<string>() is { Length: > 0 } value ? value : throw new ArgumentException($"{key} is required.");
    public static string? Text(this JsonObject obj, string key) => obj[key]?.GetValue<string>();
    public static bool Flag(this JsonObject obj, string key, bool fallback = false) => obj[key]?.GetValue<bool>() ?? fallback;
    public static JsonObject Copy(this JsonObject obj) => (JsonObject)obj.DeepClone();
}
