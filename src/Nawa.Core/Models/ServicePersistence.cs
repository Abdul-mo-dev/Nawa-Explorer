using System.Text.Json;
using System.Text.Json.Nodes;

namespace Nawa.Core.Models;

internal static class JsonValues
{
    public static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web) { WriteIndented = true };
    public static string ReadText(this JsonObject value, string key, string fallback = "") => value[key]?.GetValue<string>() ?? fallback;
    public static bool ReadFlag(this JsonObject value, string key, bool fallback = false) => value[key]?.GetValue<bool>() ?? fallback;
    public static int Number(this JsonObject value, string key, int fallback = 0) => value[key]?.GetValue<int>() ?? fallback;
    public static string RequireText(this JsonObject value, string key, int maximum = 16_384)
    {
        var result = value.ReadText(key).Trim();
        if (result.Length == 0 || result.Length > maximum || result.Contains('\0')) throw new ArgumentException($"A valid {key} is required.");
        return result;
    }
    public static JsonObject Object(this JsonObject value, string key) => value[key] as JsonObject ?? new JsonObject();
    public static string[] Strings(this JsonObject value, string key) => value[key] is JsonArray items ? items.Select(x => x?.GetValue<string>() ?? "").ToArray() : [];
    public static JsonNode? Node(object? value) => JsonSerializer.SerializeToNode(value, Options);
    public static JsonObject CloneObject(this JsonObject value) => (JsonObject)value.DeepClone();
    public static string Truncate(string? value, int maximum = 64_000) => string.IsNullOrEmpty(value) ? "" : value.Length <= maximum ? value : value[..maximum] + "\n[Output truncated]";
}

internal sealed class ServicePersistence(string dataDirectory)
{
    private readonly SemaphoreSlim gate = new(1, 1);
    private string PathFor(string name) => Path.Combine(dataDirectory, "services", name + ".json");

    public async Task<T> ReadAsync<T>(string name, Func<T> fallback, CancellationToken ct = default)
    {
        await gate.WaitAsync(ct);
        try
        {
            var path = PathFor(name);
            if (!File.Exists(path)) return fallback();
            await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 16_384, true);
            return await JsonSerializer.DeserializeAsync<T>(stream, JsonValues.Options, ct) ?? fallback();
        }
        finally { gate.Release(); }
    }

    public async Task WriteAsync<T>(string name, T value, CancellationToken ct = default)
    {
        await gate.WaitAsync(ct);
        try
        {
            var path = PathFor(name);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                await using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 16_384, FileOptions.Asynchronous | FileOptions.WriteThrough))
                {
                    await JsonSerializer.SerializeAsync(stream, value, JsonValues.Options, ct);
                    await stream.FlushAsync(ct);
                }
                File.Move(temporary, path, true);
            }
            finally { if (File.Exists(temporary)) File.Delete(temporary); }
        }
        finally { gate.Release(); }
    }
}
