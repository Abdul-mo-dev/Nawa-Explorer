using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;

namespace Nawa.Documents;

/// <summary>Bounded RFC-style delimited import/export. Imported formula-looking text is not executed.</summary>
public static class SpreadsheetDelimited
{
    public static IReadOnlyList<string[]> Parse(string text, char delimiter = ',')
    {
        if (text.Length > 16 * 1024 * 1024 || delimiter is not (',' or '\t' or ';')) throw new ArgumentException("Delimited input exceeds the supported size or delimiter.");
        var rows = new List<string[]>(); var fields = new List<string>(); var field = new StringBuilder(); var quoted = false; var closed = false; var count = 0;
        void Field() { if (field.Length > 32767) throw new ArgumentException("An imported cell exceeds Excel's text limit."); fields.Add(field.ToString()); field.Clear(); closed = false; if (++count > 100_000) throw new ArgumentException("Import at most 100000 cells at a time."); }
        void Row() { Field(); rows.Add(fields.ToArray()); fields.Clear(); }
        for (var i = 0; i < text.Length; i++)
        {
            var ch = text[i];
            if (quoted) { if (ch == '"' && i + 1 < text.Length && text[i + 1] == '"') { field.Append('"'); i++; } else if (ch == '"') { quoted = false; closed = true; } else field.Append(ch); continue; }
            if (ch == delimiter) { Field(); continue; }
            if (ch is '\r' or '\n') { if (ch == '\r' && i + 1 < text.Length && text[i + 1] == '\n') i++; Row(); continue; }
            if (closed) throw new ArgumentException("Unexpected characters after a quoted field.");
            if (ch == '"') { if (field.Length != 0) throw new ArgumentException("A quote must begin a field or be escaped inside quoted data."); quoted = true; } else field.Append(ch);
        }
        if (quoted) throw new ArgumentException("The delimited input contains an unclosed quote.");
        if (field.Length > 0 || fields.Count > 0 || closed || text.Length > 0 && text[^1] == delimiter) Row();
        return rows;
    }
    public static JsonNode Typed(string text, bool inferTypes = true)
    {
        if (inferTypes && bool.TryParse(text, out var boolean)) return JsonValue.Create(boolean)!;
        // Keep identifiers with leading zeroes and formula-looking text verbatim.
        if (inferTypes && text.Length > 0 && !(text.Length > 1 && text[0] == '0' && char.IsDigit(text[1])) && text[0] != '=' && double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) && double.IsFinite(number)) return JsonValue.Create(number)!;
        return JsonValue.Create(text)!;
    }
    public static string Export(byte[] workbookBytes, string sheetId, char delimiter = ',', bool formulas = false, bool protectFormulaLikeText = true)
    {
        if (delimiter is not (',' or '\t' or ';')) throw new ArgumentException("Choose a comma, tab, or semicolon delimiter.");
        var content = new SpreadsheetDocumentFormat().Read(workbookBytes);
        var sheet = content.Structure["sheets"]!.AsArray().OfType<JsonObject>().FirstOrDefault(x => x["id"]?.ToString() == sheetId || x["name"]?.ToString() == sheetId) ?? throw new ArgumentException("Select an existing worksheet.");
        var cells = sheet["cells"]!.AsArray().OfType<JsonObject>().ToDictionary(x => x["address"]!.ToString(), x => x);
        var bounds = cells.Keys.Select(SpreadsheetDocumentFormat.ParseAddress).ToArray(); if (bounds.Length == 0) return "";
        var rows = bounds.Max(x => x.Row); var columns = bounds.Max(x => x.Column); if ((long)rows * columns > 1_000_000) throw new ArgumentException("Select a smaller worksheet for delimited export; the used range exceeds one million cells.");
        string Escape(string value) => value.IndexOfAny([delimiter, '"', '\r', '\n']) < 0 ? value : '"' + value.Replace("\"", "\"\"", StringComparison.Ordinal) + '"';
        var output = new StringBuilder();
        for (var row = 1; row <= rows; row++)
        {
            for (var column = 1; column <= columns; column++)
            {
                if (column > 1) output.Append(delimiter); var address = SpreadsheetDocumentFormat.ColumnName(column) + row;
                if (!cells.TryGetValue(address, out var cell)) continue;
                var formula = cell["formula"]?.ToString(); var value = formulas && !string.IsNullOrEmpty(formula) ? "=" + formula : cell["formattedValue"]?.ToString() ?? cell["value"]?.ToString() ?? "";
                if (!formulas && protectFormulaLikeText && cell["value"] is JsonValue json && json.TryGetValue<string>(out _) && value.Length > 0 && value[0] is '=' or '+' or '-' or '@') value = "'" + value;
                output.Append(Escape(value));
            }
            output.Append("\r\n");
        }
        return output.ToString();
    }
}
