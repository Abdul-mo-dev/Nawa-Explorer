using System.Globalization;
using System.Text.Json.Nodes;

namespace Nawa.Documents;

public sealed partial class DocumentEngine
{
    /// <summary>Source locators describe the parsed file, never guessed rendered page positions.</summary>
    private static void AppendStructuredExtraction(string kind, JsonObject read, JsonArray blocks, List<string> texts,
        JsonArray warnings, ref bool partial, CancellationToken ct)
    {
        const int maximumCharacters = 16 * 1024 * 1024;
        const int maximumBlocks = 100_000;
        const int blockCharacters = 16_000;
        var length = 0; var limited = false;
        void Add(string? text, JsonObject citation)
        {
            ct.ThrowIfCancellationRequested();
            if (string.IsNullOrWhiteSpace(text) || limited) return;
            for (var offset = 0; offset < text.Length; offset += blockCharacters)
            {
                if (blocks.Count >= maximumBlocks || length >= maximumCharacters) { limited = true; break; }
                var count = Math.Min(Math.Min(blockCharacters, text.Length - offset), maximumCharacters - length);
                // Do not split a UTF-16 surrogate pair across evidence blocks.
                if (count > 0 && offset + count < text.Length && char.IsHighSurrogate(text[offset + count - 1])) count--;
                if (count == 0) { limited = true; break; }
                var value = text.Substring(offset, count); var block = (JsonObject)citation.DeepClone();
                block["text"] = value; block["type"] = "text";
                if (offset > 0) block["characterOffset"] = offset;
                blocks.Add(block); texts.Add(value); length += count;
                if (count < Math.Min(blockCharacters, text.Length - offset))
                {
                    // The adjusted pair boundary is carried into the next iteration.
                    offset -= blockCharacters - count;
                }
            }
        }
        var structure = read["structure"] as JsonObject ?? new();
        if (kind == "sheets" && structure["sheets"] is JsonArray sheets)
        {
            foreach (var sheet in sheets.OfType<JsonObject>())
            {
                ct.ThrowIfCancellationRequested();
                var id = Text(sheet["id"]); var name = Text(sheet["name"]);
                var rows = (sheet["cells"] as JsonArray ?? []).OfType<JsonObject>()
                    .GroupBy(cell => RowNumber(Text(cell["address"]))).OrderBy(row => row.Key);
                foreach (var row in rows)
                {
                    var cells = row.Select(cell =>
                    {
                        var value = Text(cell["formattedValue"]);
                        if (value.Length == 0) value = cell["value"]?.ToString() ?? "";
                        var error = Text(cell["calculationError"]); var formula = Text(cell["formula"]);
                        if (error.Length > 0) value = "Calculation error: " + error + (formula.Length > 0 ? "; formula =" + formula : "");
                        else if (value.Length == 0 && formula.Length > 0) value = "=" + formula;
                        return Text(cell["address"]) + ": " + value;
                    });
                    Add("[" + name + "]\n" + string.Join('\n', cells), new JsonObject
                    {
                        ["sheetName"] = name, ["sheetId"] = id, ["rowStart"] = row.Key > 0 ? row.Key : null,
                        ["rowEnd"] = row.Key > 0 ? row.Key : null, ["locator"] = "sheet:" + id + ":row:" + row.Key.ToString(CultureInfo.InvariantCulture)
                    });
                }
                if (limited) break;
            }
        }
        else if (kind == "slides" && structure["slides"] is JsonArray slides)
        {
            var number = 0;
            foreach (var slide in slides.OfType<JsonObject>())
            {
                number++; var locator = "slide:" + number.ToString(CultureInfo.InvariantCulture);
                Add(Text(slide["text"]), new JsonObject { ["slideNumber"] = number, ["locator"] = locator });
                Add(Text(slide["notes"]), new JsonObject { ["slideNumber"] = number, ["sectionPath"] = "Speaker notes", ["locator"] = locator + ":notes" });
                if (limited) break;
            }
        }
        else if (kind == "docs" && structure["paragraphs"] is JsonArray paragraphs)
        {
            var headings = new SortedDictionary<int, string>();
            foreach (var paragraph in paragraphs.OfType<JsonObject>())
            {
                var text = Text(paragraph["text"]); var style = Text(paragraph["styleId"]);
                if (style.StartsWith("Heading", StringComparison.OrdinalIgnoreCase) && int.TryParse(style.AsSpan(7), out var level) && level is >= 1 and <= 9)
                {
                    foreach (var deeper in headings.Keys.Where(key => key >= level).ToArray()) headings.Remove(deeper);
                    if (!string.IsNullOrWhiteSpace(text)) headings[level] = text;
                }
                Add(text, new JsonObject { ["locator"] = "paragraph:" + Text(paragraph["id"]), ["sectionPath"] = headings.Count > 0 ? string.Join(" / ", headings.Values) : null });
                if (limited) break;
            }
            foreach (var part in (structure["additionalText"] as JsonArray ?? []).OfType<JsonObject>())
                Add(Text(part["text"]), new JsonObject { ["locator"] = "part:" + Text(part["part"]), ["sectionPath"] = Text(part["part"]) });
        }
        else Add(Text(read["text"]), new JsonObject { ["locator"] = "document" });
        if (limited)
        {
            partial = true;
            warnings.Add("Structured extraction reached its 16 MiB text or 100,000 block limit. The returned passages do not cover the complete source.");
        }
    }

    private static string Text(JsonNode? value) => value is JsonValue scalar && scalar.TryGetValue<string>(out var text) ? text : value?.ToString() ?? "";
    private static int RowNumber(string address)
    {
        var index = 0; while (index < address.Length && (char.IsLetter(address[index]) || address[index] == '$')) index++;
        return int.TryParse(address.AsSpan(index), NumberStyles.None, CultureInfo.InvariantCulture, out var row) && row > 0 ? row : 0;
    }
}
