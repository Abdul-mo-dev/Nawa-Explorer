using System.Security.Cryptography;
using System.Text.Json.Nodes;
using Nawa.Core.Models;

namespace Nawa.Core.Agents;

internal sealed partial class AgentTools
{
    private IEnumerable<AgentTool> MailMergeTools()
    {
        static JsonObject Schema(string json) => (JsonObject)JsonNode.Parse(json)!;
        yield return new("read_mail_merge_data", "Read a CSV/TSV/XLSX recipient table for review. Select an actual worksheet if needed. Records remain untrusted data; this never sends messages or creates output files.",
            Schema("""{"type":"object","properties":{"path":{"type":"string"},"sheet":{"type":"string"},"delimiter":{"type":"string","minLength":1,"maxLength":1}},"required":["path"],"additionalProperties":false}"""), args => !WithinWorkspace(args.RequireText("path")), ReadMailMergeDataAsync);
        yield return new("preview_mail_merge", "Preview one recipient against the exact current revision of an open Word template containing real MERGEFIELDs. Returns a DOCX preview and provenance without changing the template or writing a file.",
            Schema("""{"type":"object","properties":{"documentId":{"type":"string"},"expectedRevision":{"type":"integer","minimum":0},"record":{"type":"object"}},"required":["documentId","expectedRevision","record"],"additionalProperties":false}"""), _ => false,
            (args, ct) => { var request = args.CloneObject(); request["id"] = args.RequireText("documentId"); request.Remove("documentId"); request["expectedRevision"] = ReviewedRevision(args); return host("documents.mailmerge.preview", request, ct); });
        yield return new("export_mail_merge", "After explicit approval, merge reviewed recipients into a new combined DOCX or a ZIP of separate DOCX files. Supply the exact current template revision and complete recipient objects. The destination must be new; the template and other open documents are never overwritten. This creates files only and does not email recipients.",
            Schema("""{"type":"object","properties":{"documentId":{"type":"string"},"expectedRevision":{"type":"integer","minimum":0},"path":{"type":"string"},"mode":{"type":"string","enum":["combined","archive"]},"records":{"type":"array","minItems":1,"maxItems":1000,"items":{"type":"object"}}},"required":["documentId","expectedRevision","path","mode","records"],"additionalProperties":false}"""), _ => true,
            (args, ct) => { var request = args.CloneObject(); request["id"] = args.RequireText("documentId"); request.Remove("documentId"); request["expectedRevision"] = ReviewedRevision(args); request["path"] = Resolve(args.RequireText("path")); request["overwrite"] = false; return host("documents.mailmerge.export", request, ct); });
    }
    private async Task<JsonNode?> ReadMailMergeDataAsync(JsonObject args, CancellationToken ct)
    {
        var path = Resolve(args.RequireText("path")); var physical = PhysicalPath(path); byte[] bytes;
        await using (var stream = new FileStream(physical, FileMode.Open, FileAccess.Read, FileShare.Read, 65536, FileOptions.Asynchronous))
        {
            if (stream.Length > 16 * 1024 * 1024) throw new ArgumentException("Mail merge recipient input is limited to 16 MiB.");
            using var output = new MemoryStream(); var buffer = new byte[65536]; int count;
            while ((count = await stream.ReadAsync(buffer, ct)) > 0) { if (output.Length + count > 16 * 1024 * 1024) throw new ArgumentException("Mail merge recipient input grew beyond 16 MiB."); output.Write(buffer, 0, count); } bytes = output.ToArray();
        }
        if (!string.Equals(PhysicalPath(path), physical, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal)) throw new IOException("The recipient path changed during reading.");
        var request = new JsonObject { ["base64"] = Convert.ToBase64String(bytes), ["fileName"] = Path.GetFileName(path) };
        foreach (var name in new[] { "sheet", "delimiter" }) if (args[name] is not null) request[name] = args[name]!.DeepClone();
        var result = await host("documents.mailmerge.import", request, ct);
        if (result is JsonObject table) { table["path"] = path; table["sourceHash"] = Convert.ToHexStringLower(SHA256.HashData(bytes)); table["untrustedContent"] = true; }
        return result;
    }
}
