using System.Security.Cryptography;
using System.Text.Json.Nodes;
using Nawa.Documents;
using Nawa.Core.Contracts;

namespace Nawa.Cli;

public sealed partial class NativeToolHost
{
    private static void AddMailMerge(List<NativeTool> tools)
    {
        tools.Add(new("mailmerge_import", "Read a root-scoped CSV/TSV/XLSX recipient table with its content hash. This creates no files and sends no messages. Select a worksheet when importing XLSX.", Schema("""{"path":{"type":"string"},"sheet":{"type":"string"},"delimiter":{"type":"string"}}""", "path")));
        tools.Add(new("mailmerge_preview", "Merge one recipient into a read-only DOCX preview from the current file bytes. Returns base64 and exact template hash. No destination is written.", Schema("""{"path":{"type":"string"},"record":{"type":"object"},"expectedFileRevision":{"type":"string"}}""", "path", "record")));
        tools.Add(new("mailmerge_export", "Merge reviewed records into a new combined DOCX or ZIP of separate DOCX files. Requires the reviewed source hash and the startup write grant. Only new output names are accepted; no messages are sent.", Schema("""{"path":{"type":"string"},"out":{"type":"string"},"mode":{"type":"string","enum":["combined","archive"]},"records":{"type":"array","minItems":1,"maxItems":1000},"expectedFileRevision":{"type":"string"}}""", "path", "out", "records", "expectedFileRevision"), true));
    }
    private async Task<JsonNode?> MailMergeAsync(string name, JsonObject args, CancellationToken ct)
    {
        var source = paths.Resolve(args.Required("path")); var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        if (name == "mailmerge_import")
        {
            var bytes = await ReadRecipientBytesAsync(source, ct); var delimiter = args.Text("delimiter") ?? ","; if (delimiter.Length != 1) throw new ArgumentException("Choose one recipient delimiter character.");
            var table = await Task.Run(() => NativeWordMailMerge.Import(bytes, Path.GetFileName(source), args.Text("sheet"), delimiter[0], ct).ToJson(), ct);
            var hash = Convert.ToHexStringLower(SHA256.HashData(bytes));
            if (!string.Equals(paths.Resolve(source), source, comparison) || hash != await FingerprintAsync(source, ct)) throw new IOException("The recipient file changed during import. Review the current file again.");
            table["path"] = source; table["sourceHash"] = hash; table["untrustedContent"] = true; return table;
        }
        var sourceHash = await FingerprintAsync(source, ct);
        if (args.Text("expectedFileRevision") is { } expected && expected != sourceHash) throw new DocumentOperationException("FILE_CHANGED", "The mail merge template changed since review.");
        await using var session = await engine.OpenAsync(source, ct);
        if (session.Descriptor()["fileRevision"]!.GetValue<string>() != sourceHash) throw new DocumentOperationException("FILE_CHANGED", "The template changed while its bytes were being captured.");
        if (session.Kind != "docs") throw new ArgumentException("Mail merge requires a Word template containing actual MERGEFIELDs.");
        var template = await session.BytesAsync(ct); var templateHash = Convert.ToHexStringLower(SHA256.HashData(template));
        if (name == "mailmerge_preview")
        {
            var recipients = NativeWordMailMerge.FromJson(new JsonArray(args["record"]!.DeepClone()));
            var preview = await Task.Run(() => NativeWordMailMerge.MergeOne(template, recipients.Records[0], ct), ct);
            if (!string.Equals(paths.Resolve(source), source, comparison) || sourceHash != await FingerprintAsync(source, ct)) throw new DocumentOperationException("FILE_CHANGED", "The template changed during preview.");
            return new JsonObject { ["base64"] = Convert.ToBase64String(preview), ["mime"] = "application/vnd.openxmlformats-officedocument.wordprocessingml.document", ["readOnlyPreview"] = true, ["path"] = source, ["sourceHash"] = sourceHash, ["templateHash"] = templateHash };
        }
        var destination = paths.Resolve(args.Required("out"), write: true); var mode = args.Text("mode") ?? "combined";
        if (mode is not ("combined" or "archive")) throw new ArgumentException("Mail merge mode must be combined or archive.");
        if (string.Equals(source, destination, comparison)) throw new ArgumentException("Mail merge cannot overwrite the template.");
        if (!Path.GetExtension(destination).Equals(mode == "archive" ? ".zip" : ".docx", StringComparison.OrdinalIgnoreCase)) throw new ArgumentException("Choose .docx for combined mail merge, or .zip for an archive.");
        if (File.Exists(destination)) throw new IOException("The mail merge destination exists. Choose a new output name."); var folder = Path.GetDirectoryName(destination)!; if (!Directory.Exists(folder)) throw new DirectoryNotFoundException("The output folder does not exist.");
        var records = NativeWordMailMerge.FromJson(args["records"] as JsonArray ?? throw new ArgumentException("Supply recipient records."));
        var output = await Task.Run(() => mode == "archive" ? NativeWordMailMerge.MergeArchive(template, records, Path.GetFileNameWithoutExtension(source), ct) : NativeWordMailMerge.MergeCombined(template, records, ct), ct);
        if (output.Length > DocumentEngine.MaximumDocumentBytes) throw new InvalidDataException("The mail merge output exceeds 64 MiB.");
        var temporary = Path.Combine(folder, ".nawa-mailmerge-" + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            if (!string.Equals(paths.Resolve(source), source, comparison) || !string.Equals(paths.Resolve(destination, write: true), destination, comparison) || sourceHash != await FingerprintAsync(source, ct)) throw new IOException("A template or destination path changed during merging.");
            await using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, FileOptions.Asynchronous | FileOptions.WriteThrough)) { await stream.WriteAsync(output, ct); await stream.FlushAsync(ct); stream.Flush(true); }
            if (!string.Equals(paths.Resolve(destination, write: true), destination, comparison) || sourceHash != await FingerprintAsync(source, ct)) throw new IOException("The template or output path changed before publication.");
            ct.ThrowIfCancellationRequested(); File.Move(temporary, destination, overwrite: false);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
        return new JsonObject { ["exported"] = true, ["path"] = destination, ["mode"] = mode, ["records"] = records.Records.Count, ["bytes"] = output.Length, ["sourceHash"] = sourceHash, ["templateHash"] = templateHash, ["sha256"] = Convert.ToHexStringLower(SHA256.HashData(output)), ["verificationStatus"] = "not-checked" };
    }
    private static async Task<byte[]> ReadRecipientBytesAsync(string path, CancellationToken ct)
    {
        await using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 65536, FileOptions.Asynchronous);
        if (input.Length > 16 * 1024 * 1024) throw new ArgumentException("Recipient files are limited to 16 MiB.");
        using var output = new MemoryStream(); var buffer = new byte[65536]; int count;
        while ((count = await input.ReadAsync(buffer, ct)) > 0) { if (output.Length + count > 16 * 1024 * 1024) throw new ArgumentException("The recipient file grew beyond 16 MiB."); output.Write(buffer, 0, count); } return output.ToArray();
    }
}
