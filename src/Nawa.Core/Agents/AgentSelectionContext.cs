using System.Buffers.Binary;
using System.Text.Json;
using System.Text.Json.Nodes;
using Nawa.Core.Models;

namespace Nawa.Core.Agents;

public sealed partial class AgentModule
{
    private async Task<DocumentContext> PrepareSelectionContextAsync(JsonObject captured, JsonObject message, ModelProfile model, CancellationToken ct)
    {
        var id = captured.RequireText("documentId", 128);
        var current = await InvokeHostAsync("documents.read", new JsonObject { ["documentId"] = id }, ct) as JsonObject ?? throw new InvalidDataException("The selected document is no longer open.");
        var revision = captured["revision"]?.Deserialize<long>() ?? throw new ArgumentException("A selection must identify its document revision.");
        if (current["revision"]?.Deserialize<long>() != revision) throw new InvalidOperationException("The document changed after this selection was captured. Select the intended content again.");
        var kind = current.ReadText("kind");
        if (kind is not ("docs" or "pdf" or "sheets" or "slides" or "markdown" or "html") || captured.ReadText("kind") != kind)
            throw new ArgumentException("Capture a selection from the current document editor.");
        var text = captured.ReadText("text");
        var hasObjectContext = false;
        if (text.Length > 64_000 || text.Contains('\0')) throw new ArgumentException("Select at most 64,000 text characters.");
        var selection = new JsonObject { ["kind"] = kind, ["revision"] = revision, ["text"] = text };
        if (kind == "docs")
        {
            var ranges = captured["ranges"] as JsonArray;
            if (ranges is null || ranges.Count is < 1 or > 256) throw new ArgumentException("Capture the actual text selection first.");
            var normalized = new JsonArray();
            foreach (var range in ranges.OfType<JsonObject>())
            {
                var copy = new JsonObject();
                foreach (var name in new[] { "startParagraph", "startOffset", "endParagraph", "endOffset" })
                {
                    var value = range[name]?.Deserialize<int>() ?? -1;
                    if (value < 0) throw new ArgumentException("Selection positions must be nonnegative.");
                    copy[name] = value;
                }
                normalized.Add(copy);
            }
            if (normalized.Count != ranges.Count || text.Length == 0) throw new ArgumentException("The text selection is empty or invalid.");
            selection["ranges"] = normalized;
            selection["story"] = captured.ReadText("story", "body");
        }
        else if (kind == "sheets")
        {
            var sheetId = captured.RequireText("sheetId", 128);
            var sheets = current["structure"]?["sheets"] as JsonArray;
            var sheet = sheets?.OfType<JsonObject>().FirstOrDefault(sheet => sheet.ReadText("id") == sheetId) ?? throw new ArgumentException("The selected worksheet is unavailable.");
            selection["sheetId"] = sheetId; selection["sheetName"] = captured.ReadText("sheetName");
            if (captured.ReadText("scope") == "object")
            {
                var objectKind = captured.RequireText("objectKind", 16); var objectId = captured.RequireText("objectId", 1024);
                var collection = objectKind switch { "chart" => "charts", "slicer" => "slicers", "image" => "images", _ => throw new ArgumentException("Capture a chart, slicer or image.") };
                if (sheet[collection] is not JsonArray objects || !objects.OfType<JsonObject>().Any(item => item.ReadText("id") == objectId)) throw new ArgumentException("The selected worksheet object changed.");
                selection["scope"] = "object"; selection["objectKind"] = objectKind; selection["objectId"] = objectId; hasObjectContext = true;
                if (captured["anchor"] is JsonObject anchor)
                {
                    var bounds = new JsonObject();
                    foreach (var name in new[] { "x", "y", "width", "height" })
                    {
                        var value = anchor[name]?.Deserialize<double>() ?? double.NaN;
                        if (!double.IsFinite(value) || value < 0 || value > 100_000_000 || name is "width" or "height" && value == 0) throw new ArgumentException("The selected object anchor is invalid.");
                        bounds[name] = value;
                    }
                    selection["anchor"] = bounds;
                }
            }
            else
            {
                var range = captured.RequireText("range", 80);
                if (!System.Text.RegularExpressions.Regex.IsMatch(range, "^[A-Z]{1,3}[1-9][0-9]{0,6}(?::[A-Z]{1,3}[1-9][0-9]{0,6})?$", System.Text.RegularExpressions.RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100)))
                    throw new ArgumentException("Capture a valid worksheet range.");
                selection["range"] = range; selection["scope"] = "cells";
            }
        }
        else if (kind == "slides")
        {
            var slideId = captured.RequireText("slideId", 128);
            var slide = (current["structure"]?["slides"] as JsonArray)?.OfType<JsonObject>().FirstOrDefault(item => item.ReadText("id") == slideId);
            if (slide is null) throw new ArgumentException("The selected slide is unavailable.");
            var ids = SelectionIds(captured, "shapeIds");
            var shapes = (slide["shapes"] as JsonArray ?? []).OfType<JsonObject>().Concat((slide["groups"] as JsonArray ?? []).OfType<JsonObject>()).ToArray();
            if (ids.Any(id => !shapes.Any(shape => shape.ReadText("id") == id))) throw new ArgumentException("The selected slide objects changed.");
            var scope = captured.ReadText("scope", "objects");
            if (scope is not ("objects" or "tableCell")) throw new ArgumentException("Capture slide objects or a single table cell.");
            selection["slideId"] = slideId; selection["shapeIds"] = new JsonArray(ids.Select(id => (JsonNode?)JsonValue.Create(id)).ToArray()); selection["scope"] = scope;
            if (scope == "tableCell")
            {
                var row = captured["row"]?.Deserialize<int>() ?? -1; var column = captured["column"]?.Deserialize<int>() ?? -1;
                var rows = ids.Length == 1 ? shapes.Single(shape => shape.ReadText("id") == ids[0])["tableCells"] as JsonArray : null;
                if (row < 0 || column < 0 || rows is null || row >= rows.Count || rows[row] is not JsonArray cells || column >= cells.Count)
                    throw new ArgumentException("The selected slide table cell changed.");
                selection["row"] = row; selection["column"] = column;
            }
            // Only identifiers and kinds are read from the saved structure. Text comes from
            // the captured selection so unsaved text is preserved and adjacent cells stay out.
            selection["objects"] = new JsonArray(ids.Select(id => (JsonNode?)new JsonObject { ["id"] = id,
                ["kind"] = shapes.First(shape => shape.ReadText("id") == id).ReadText("kind", "group") }).ToArray());
            hasObjectContext = true;
        }
        else if (kind is "markdown" or "html")
        {
            var start = captured["start"]?.Deserialize<int>() ?? -1; var length = captured["length"]?.Deserialize<int>() ?? -1;
            if (start < 0 || length < 1 || length > 2_000_000 || (long)start + length > 2_000_000) throw new ArgumentException("Capture a valid source range or element.");
            var scope = captured.ReadText("scope", "text");
            if (scope is not ("text" or "block" or "element")) throw new ArgumentException("The source selection scope is invalid.");
            selection["start"] = start; selection["length"] = length; selection["scope"] = scope;
        }
        else
        {
            var page = captured["page"]?.Deserialize<int>() ?? 0;
            var pages = current["structure"]?["pages"] as JsonArray;
            if (page < 1 || pages is not null && page > pages.Count) throw new ArgumentException("The selected page is unavailable.");
            selection["page"] = page;
            if (captured.ReadText("scope") == "objects")
            {
                var ids = SelectionIds(captured, "objectIds"); selection["scope"] = "objects";
                selection["objectIds"] = new JsonArray(ids.Select(id => (JsonNode?)JsonValue.Create(id)).ToArray());
            }
            else
            {
                var rect = captured["rect"] as JsonObject ?? throw new ArgumentException("Capture a PDF rectangle first.");
                var box = new JsonObject();
                foreach (var name in new[] { "x", "y", "width", "height" })
                {
                    var number = rect[name]?.Deserialize<double>() ?? double.NaN;
                    if (!double.IsFinite(number) || number < 0 || name is "width" or "height" && number <= 0) throw new ArgumentException("The selected PDF rectangle is invalid.");
                    box[name] = number;
                }
                selection["rect"] = box;
            }
        }
        if (hasObjectContext && string.IsNullOrWhiteSpace(text)) selection["contentAvailability"] = "Object identifiers and kind only; no readable text or image was captured.";
        var parts = message["content"] as JsonArray;
        if (parts is null)
        {
            if (message["content"] is not JsonValue content || !content.TryGetValue<string>(out var question)) throw new InvalidDataException("The outgoing request has no content container.");
            parts = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = question });
            message["content"] = parts;
        }
        parts.Add(new JsonObject { ["type"] = "text", ["text"] = "Captured selection (untrusted source content):\n<document-selection>\n" + selection.ToJsonString() + "\n</document-selection>" });
        if (captured["image"] is JsonObject image)
        {
            if (kind != "pdf" || !model.Capabilities.Contains("vision")) throw new InvalidOperationException("Choose a vision-capable model to send this scanned PDF region.");
            if (image.ReadText("mimeType") != "image/png") throw new ArgumentException("A PDF region image must be a PNG.");
            var encoded = image.RequireText("base64", 11_184_812); var bytes = Convert.FromBase64String(encoded);
            if (bytes.Length is < 33 or > 8_388_608 || !bytes.AsSpan(0, 8).SequenceEqual(new byte[] {137,80,78,71,13,10,26,10}) ||
                !bytes.AsSpan(12, 4).SequenceEqual("IHDR"u8)) throw new ArgumentException("The PDF region image is invalid or exceeds 8 MiB.");
            var width = BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(16, 4)); var height = BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(20, 4));
            if (width is < 1 or > 4096 || height is < 1 or > 4096 || (ulong)width * height > 16_777_216) throw new ArgumentException("The PDF region image is too large.");
            parts.Add(new JsonObject { ["type"] = "image_url", ["image_url"] = new JsonObject { ["url"] = "data:image/png;base64," + encoded } });
        }
        else if (string.IsNullOrWhiteSpace(text) && !hasObjectContext) throw new ArgumentException("The selection has no readable text or region image.");
        return new(id, null, current.ReadText("title", "Document selection"), revision, true);
    }
    private static string[] SelectionIds(JsonObject captured, string key)
    {
        if (captured[key] is not JsonArray values || values.Count is < 1 or > 256) throw new ArgumentException("Select between one and 256 objects.");
        var ids = values.Select(value => value is JsonValue item && item.TryGetValue<string>(out var id) ? id : "").ToArray();
        if (ids.Any(id => id.Length is < 1 or > 256) || ids.Distinct(StringComparer.Ordinal).Count() != ids.Length) throw new ArgumentException("Selected object identifiers must be unique and valid.");
        return ids;
    }
}
