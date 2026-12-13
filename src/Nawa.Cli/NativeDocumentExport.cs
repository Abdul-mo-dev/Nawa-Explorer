using System.Text;
using System.Text.Json.Nodes;
using Nawa.Core.Contracts;
using Nawa.Documents;

namespace Nawa.Cli;

public sealed partial class NativeToolHost
{
    private async Task<JsonObject> ExportAsync(string source, JsonObject args, CancellationToken ct)
    {
        var destination = paths.Resolve(args.Required("out"), write: true);
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        if (string.Equals(source, destination, comparison)) throw new ArgumentException("Export requires a different destination. The source is never overwritten.");
        if (File.Exists(destination)) throw new IOException("The export destination already exists. Choose a new file name.");
        var folder = Path.GetDirectoryName(destination)!;
        if (!Directory.Exists(folder)) throw new DirectoryNotFoundException("The export folder does not exist.");
        var extension = Path.GetExtension(destination).TrimStart('.').ToLowerInvariant();
        var format = (args.Text("format") ?? extension).ToLowerInvariant();
        if (format.Length == 0 || format != extension) throw new ArgumentException("The destination extension must match the export format.");
        var sourceHash = await FingerprintAsync(source, ct);
        if (args.Text("expectedFileRevision") is { Length: > 0 } expected && expected != sourceHash)
            throw new DocumentOperationException("FILE_CHANGED", "The source changed since review. Read it again before exporting.");
        await using var session = await engine.OpenAsync(source, ct);
        if (session.Descriptor()["fileRevision"]!.GetValue<string>() != sourceHash)
            throw new DocumentOperationException("FILE_CHANGED", "The source changed while its bytes were being captured. Read it again before exporting.");
        var bytes = await session.BytesAsync(ct); var read = await session.ReadAsync(ct); byte[] output;
        var warnings = read["warnings"]!.DeepClone().AsArray();
        if (format == "pdf" && NativeDocumentRenderer.CanRenderPdf(session.Kind))
            output = await NativeDocumentRenderer.RenderPdfAsync(session.Kind, bytes, args, ct);
        else if (session.Kind == "pdf" && format is "docx" or "xlsx" or "pptx")
        {
            var conversion = await PdfOfficeConverter.ConvertAsync(bytes, format, args, ct); output = conversion.Bytes;
            foreach (var warning in conversion.Warnings) warnings.Add(warning);
        }
        else if (format is "csv" or "tsv" && session.Kind == "sheets")
            output = Encoding.UTF8.GetBytes(SpreadsheetDelimited.Export(bytes, args.Required("sheetId"), format == "tsv" ? '\t' : ',', args.Flag("formulas")));
        else if (format == "txt") output = Encoding.UTF8.GetBytes(read["text"]!.GetValue<string>());
        else throw new DocumentOperationException("UNSUPPORTED_EXPORT", "This native export supports PDF for Word, spreadsheets, slides, PDF and images; DOCX/XLSX/PPTX reconstruction from PDF; text for readable documents; and CSV/TSV for one selected worksheet.");
        if (output.LongLength > DocumentEngine.MaximumDocumentBytes) throw new InvalidDataException("The exported file exceeds 64 MiB.");
        if (sourceHash != await FingerprintAsync(source, ct)) throw new DocumentOperationException("FILE_CHANGED", "The source changed during export. No destination was published.");
        if (!string.Equals(paths.Resolve(destination, write: true), destination, comparison) || !string.Equals(paths.Resolve(source), source, comparison))
            throw new IOException("A path changed during export. No destination was published.");
        var temporary = Path.Combine(folder, ".nawa-export-" + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            await using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, FileOptions.Asynchronous | FileOptions.WriteThrough))
            {
                await stream.WriteAsync(output, ct); await stream.FlushAsync(ct); stream.Flush(true);
            }
            if (!string.Equals(paths.Resolve(destination, write: true), destination, comparison)) throw new IOException("The destination was redirected before publication.");
            if (sourceHash != await FingerprintAsync(source, ct)) throw new DocumentOperationException("FILE_CHANGED", "The source changed before publication. No destination was published.");
            ct.ThrowIfCancellationRequested(); File.Move(temporary, destination, overwrite: false);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
        return new JsonObject { ["exported"] = true, ["path"] = destination, ["format"] = format, ["bytes"] = output.Length,
            ["sourceHash"] = sourceHash, ["warnings"] = warnings, ["verificationStatus"] = "not-checked" };
    }
}
