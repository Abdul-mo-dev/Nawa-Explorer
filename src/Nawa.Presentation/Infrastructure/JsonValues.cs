using System.Globalization;
using System.Text.Json.Nodes;

namespace Nawa.Presentation.Infrastructure;

public static class JsonValues
{
    public static string Text(this JsonNode? node, string key, string fallback = "") => node is JsonObject obj ? obj[key]?.ToString() ?? fallback : fallback;
    public static bool Bool(this JsonNode? node, string key, bool fallback = false) => bool.TryParse(node.Text(key), out var value) ? value : fallback;
    public static int Int(this JsonNode? node, string key, int fallback = 0) => int.TryParse(node.Text(key), NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) ? value : fallback;
    public static long Long(this JsonNode? node, string key, long fallback = 0) => long.TryParse(node.Text(key), NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) ? value : fallback;
    public static double Number(this JsonNode? node, string key, double fallback = 0) => double.TryParse(node.Text(key), NumberStyles.Float, CultureInfo.InvariantCulture, out var value) ? value : fallback;
    public static JsonObject Object(this JsonNode? node) => node as JsonObject ?? new();
    public static JsonObject Copy(this JsonNode? node) => node is JsonObject obj ? (JsonObject)obj.DeepClone() : new();
    public static JsonArray Array(this JsonNode? node) => node as JsonArray ?? (node as JsonObject)?["items"] as JsonArray ?? (node as JsonObject)?["entries"] as JsonArray ?? [];
    public static IEnumerable<JsonObject> Objects(this JsonNode? node) => node.Array().OfType<JsonObject>();
    public static string[] Strings(this JsonNode? node) => node.Array().Select(value => value?.ToString() ?? "").Where(value => value.Length > 0).ToArray();
    public static JsonArray ToJsonArray(this IEnumerable<string> values) => new(values.Select(value => (JsonNode?)JsonValue.Create(value)).ToArray());
    public static string Pretty(this JsonNode? node) => node?.ToJsonString(new() { WriteIndented = true }) ?? "";
    public static string Bytes(long bytes) => bytes < 1024 ? $"{bytes} B" : bytes < 1048576 ? $"{bytes / 1024d:N1} KB" : $"{bytes / 1048576d:N1} MB";
}
