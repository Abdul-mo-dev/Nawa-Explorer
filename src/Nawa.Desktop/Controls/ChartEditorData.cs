using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;

namespace Nawa.Desktop.Controls;

internal static class ChartEditorData
{
    internal static readonly string[] Types = ["column", "bar", "line", "pie", "doughnut", "area", "scatter", "bubble", "radar", "stock", "surface", "combo"];
    internal static string[] Labels(string language) => language switch
    {
        "ja" => ["縦棒", "横棒", "折れ線", "円", "ドーナツ", "面", "散布図", "バブル", "レーダー", "株価", "等高線・曲面", "組み合わせ"],
        "ar" => ["أعمدة", "أشرطة", "خطي", "دائري", "حلقي", "مساحي", "مبعثر", "فقاعي", "راداري", "أسهم", "سطحي", "مركب"],
        _ => ["Column", "Bar", "Line", "Pie", "Doughnut", "Area", "Scatter", "Bubble", "Radar", "Stock", "Surface", "Combination"]
    };
    internal static string ToTable(JsonObject chart)
    {
        var rows = (chart["series"] as JsonArray)?.OfType<JsonObject>().ToArray() ?? []; if (rows.Length == 0) return "Category\tSeries 1\nA\t10\nB\t20";
        var type = chart["type"]?.ToString(); var numeric = type is "scatter" or "bubble"; var count = rows.Max(r => (r["values"] as JsonArray)?.Count ?? 0); var text = new StringBuilder(numeric ? "X" : "Category");
        string Safe(JsonNode? value) => (value?.ToString() ?? "").Replace('\t', ' ').Replace('\r', ' ').Replace('\n', ' ');
        foreach (var row in rows) { text.Append('\t').Append(Safe(row["name"])); if (type == "bubble") text.Append('\t').Append(Safe(row["name"])).Append(" size"); }
        for (var i = 0; i < count; i++)
        {
            JsonNode? At(JsonObject row, string key) => row[key] is JsonArray a && i < a.Count ? a[i] : null;
            text.Append('\n').Append(Safe(At(rows[0], numeric ? "xValues" : "categories")));
            foreach (var row in rows) { text.Append('\t').Append(Safe(At(row, "values"))); if (type == "bubble") text.Append('\t').Append(Safe(At(row, "bubbleSizes"))); }
        }
        return text.ToString();
    }
    internal static JsonObject Parse(string type, string title, string text, string grouping = "standard", bool labels = false)
    {
        if (!Types.Contains(type)) throw new ArgumentException("Choose a chart type.");
        var table = text.Replace("\r\n", "\n").TrimEnd().Split('\n').Select(row => row.Split('\t')).ToArray();
        if (table.Length is < 2 or > 10001 || table[0].Length is < 2 or > 41 || table.Any(r => r.Length != table[0].Length)) throw new ArgumentException("Use one header row and equally sized tab-separated data rows (up to 10,000).");
        if (type == "bubble" && (table[0].Length - 1) % 2 != 0) throw new ArgumentException("For bubbles, enter X followed by Y and size column pairs.");
        JsonArray Column(int column, bool numeric) => new(table.Skip(1).Select(row => numeric ? double.TryParse(row[column], NumberStyles.Float, CultureInfo.InvariantCulture, out var n) && double.IsFinite(n) ? (JsonNode?)JsonValue.Create(n) : throw new ArgumentException("Numeric chart values must be finite numbers; use a period as the decimal separator.") : JsonValue.Create(row[column])).ToArray());
        var source = new JsonArray();
        for (var column = 1; column < table[0].Length; column += type == "bubble" ? 2 : 1)
            source.Add(new JsonObject { ["name"] = table[0][column], ["values"] = Column(column, true), ["bubbleSizes"] = type == "bubble" ? Column(column + 1, true) : null, ["type"] = type == "combo" ? column == 1 ? "column" : "line" : type });
        return new JsonObject { ["type"] = type, ["title"] = title, ["categories"] = Column(0, type is "scatter" or "bubble"), ["series"] = source, ["grouping"] = grouping, ["dataLabels"] = labels };
    }
}
