using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Nawa.Core.Analytics;

internal sealed record AnalyticsColumn(string Id, string Name, string Type, string Unit = "");
internal sealed record AnalyticsPolicy(AnalyticsColumn[] Columns, string[] Key, string Grain, string Culture, string InvalidValues);
internal sealed record AnalyticsDataset(string Id, string Name, string Path, string Sheet, string Hash, string Generation, string UpdatedAt, int Rows, AnalyticsPolicy Policy, string[] Warnings)
{
    public string Table => "data_" + Id;
    public string SqlTable => "data_" + Id[..12];
}
internal sealed record AnalyticsPreview(string Id, string Path, string Sheet, string Name, string Hash, DateTimeOffset Expires, string[][] Rows, int[] SourceRows, AnalyticsColumn[] Columns, string[] Sheets, string[] Warnings, string Culture, string? ExistingId, string? ExistingGeneration);
internal sealed record AnalyticsRow(Dictionary<string, object?> Values, string DatasetId, int SourceRow);
internal sealed record AnalyticsRelation(AnalyticsColumn[] Columns, List<AnalyticsRow> Rows, AnalyticsDataset[] Datasets, List<string> Warnings);

internal static class AnalyticsJson
{
    internal static readonly JsonSerializerOptions Options = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
    internal static string Text(JsonObject args, string key, string fallback = "") => args[key]?.GetValue<string>() ?? fallback;
    internal static string Required(JsonObject args, string key, int max = 4096)
    {
        var text = Text(args, key).Trim();
        if (text.Length == 0 || text.Length > max || text.Contains('\0')) throw new ArgumentException($"{key} must contain 1–{max} characters.");
        return text;
    }
    internal static int Number(JsonObject args, string key, int fallback, int min, int max)
    {
        var value = args[key]?.GetValue<int>() ?? fallback;
        if (value < min || value > max) throw new ArgumentException($"{key} must be between {min} and {max}.");
        return value;
    }
    internal static bool Flag(JsonObject args, string key, bool fallback = false) => args[key]?.GetValue<bool>() ?? fallback;
    internal static string[] Strings(JsonObject args, string key) => args[key] is JsonArray values ? values.Select(x => x?.GetValue<string>() ?? throw new ArgumentException($"{key} must contain strings.")).ToArray() : [];
    internal static JsonObject Object(JsonObject args, string key) => args[key] as JsonObject ?? new();
    internal static JsonNode? Node<T>(T item) => JsonSerializer.SerializeToNode(item, Options);
    internal static JsonArray Values(IEnumerable<object?> values) => new(values.Select(Value).ToArray());
    internal static JsonNode? Value(object? value) => value switch
    {
        null or DBNull => null,
        decimal number => JsonValue.Create(number.ToString(CultureInfo.InvariantCulture)),
        DateOnly date => JsonValue.Create(date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)),
        DateTimeOffset date => JsonValue.Create(date.ToString("O", CultureInfo.InvariantCulture)),
        _ => JsonSerializer.SerializeToNode(value, Options)
    };
    internal static object? Scalar(JsonNode? value) => value is null ? null : value is JsonValue scalar && scalar.TryGetValue<bool>(out var boolean) ? boolean : value.ToString();
    internal static string Quote(string value) => '"' + value.Replace("\"", "\"\"") + '"';
    internal static CultureInfo Culture(string value)
    {
        if (value is "" or "invariant") return CultureInfo.InvariantCulture;
        try { return CultureInfo.GetCultureInfo(value); }
        catch (CultureNotFoundException) { throw new ArgumentException("Choose a recognized number/date culture, such as en-US, ja-JP or ar-SA."); }
    }
    internal static bool SamePath(string left, string right) => string.Equals(System.IO.Path.GetFullPath(left), System.IO.Path.GetFullPath(right), OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
}
