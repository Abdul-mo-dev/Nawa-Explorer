using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;

namespace Nawa.Documents;

/// <summary>Expands the text fields in Excel page headers without opening links or files.</summary>
public static class SpreadsheetPrintHeaders
{
    public static IReadOnlyDictionary<string, string> Expand(string value, string sheet, string file, int page, int count, DateTimeOffset instant)
    {
        var sections = new Dictionary<string, StringBuilder> { ["left"] = new(), ["center"] = new(), ["right"] = new() }; var current = sections["center"];
        for (var i = 0; i < value.Length; i++)
        {
            if (value[i] != '&' || i + 1 == value.Length) { current.Append(value[i]); continue; }
            var code = value[++i];
            if (code is 'L' or 'C' or 'R') { current = sections[code == 'L' ? "left" : code == 'R' ? "right" : "center"]; continue; }
            if (code == '&') { current.Append('&'); continue; }
            if (code == '"') { while (i + 1 < value.Length && value[++i] != '"') { } continue; }
            if (char.IsDigit(code)) { while (i + 1 < value.Length && char.IsDigit(value[i + 1])) i++; continue; }
            if (code == 'K') { for (var n = 0; n < 6 && i + 1 < value.Length && Uri.IsHexDigit(value[i + 1]); n++) i++; continue; }
            if (code is 'B' or 'I' or 'U' or 'E' or 'S' or 'X' or 'Y' or 'O' or 'H' or 'G') continue;
            if (code == 'P')
            {
                var number = page;
                if (i + 2 < value.Length && value[i + 1] is '+' or '-' && char.IsDigit(value[i + 2]))
                {
                    var start = ++i; while (i + 1 < value.Length && char.IsDigit(value[i + 1])) i++;
                    if (int.TryParse(value[start..(i + 1)], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var offset)) number += offset;
                }
                current.Append(number.ToString(CultureInfo.InvariantCulture)); continue;
            }
            current.Append(code switch { 'N' => count.ToString(CultureInfo.InvariantCulture), 'A' => sheet, 'F' => Path.GetFileName(file), 'Z' => "", 'D' => instant.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), 'T' => instant.ToString("HH:mm", CultureInfo.InvariantCulture), _ => "&" + code });
        }
        return sections.ToDictionary(item => item.Key, item => item.Value.ToString());
    }
    internal static string Select(JsonObject settings, string collection, int page)
    {
        var key = page == 1 && Flag(settings, "differentFirst") ? "first" : page % 2 == 0 && Flag(settings, "differentOddEven") ? "even" : "odd";
        return settings[collection]?[key]?.ToString() ?? "";
    }
    private static bool Flag(JsonObject node, string key) => node[key]?.ToString().Equals("true", StringComparison.OrdinalIgnoreCase) == true;
}
