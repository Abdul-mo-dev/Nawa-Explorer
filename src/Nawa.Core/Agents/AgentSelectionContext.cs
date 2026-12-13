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
        if (kind is not ("docs" or "pdf") || captured.ReadText("kind") != kind) throw new ArgumentException("Select text in Word or a region in PDF.");
        var text = captured.ReadText("text");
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
        }
        else
        {
            var page = captured["page"]?.Deserialize<int>() ?? 0;
            var pages = current["structure"]?["pages"] as JsonArray;
            if (page < 1 || pages is not null && page > pages.Count) throw new ArgumentException("The selected page is unavailable.");
            selection["page"] = page;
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
        else if (string.IsNullOrWhiteSpace(text)) throw new ArgumentException("The selection has no readable text or region image.");
        return new(id, null, current.ReadText("title", "Document selection"), revision, true);
    }
}
