using System.Text;
using System.Text.Json.Nodes;

namespace Nawa.Documents;

public sealed partial class DocumentSession
{
    /// <summary>Render one captured revision, then recheck and publish while edits cannot race the commit.</summary>
    internal async Task<JsonObject> ExportAsync(string destination, JsonObject options, long? expectedRevision, CancellationToken ct)
    {
        var exportFormat = Input.Required(options, "format", 32).ToLowerInvariant();
        if (!string.Equals(System.IO.Path.GetExtension(destination), "." + exportFormat, StringComparison.OrdinalIgnoreCase)) throw new ArgumentException("The export extension must match the selected format.");
        var destinationPhysical = DocumentRecoveryStore.ResolvePhysicalPath(destination);
        var existing = File.Exists(destination); var overwrite = existing && Input.Flag(options, "overwrite");
        if (existing && !overwrite) throw new IOException("The export destination already exists. Choose another path or explicitly review overwriting it.");
        var existingHash = overwrite ? DocumentEngine.Fingerprint(await DocumentEngine.ReadBoundedAsync(destination, ct)) : null;
        byte[] sourceBytes; string sourceText; string sourcePath; long capturedRevision; string[] warnings;
        await gate.WaitAsync(ct);
        try
        {
            RequireOpen(); capturedRevision = revision;
            if (expectedRevision is not null && expectedRevision != revision) throw new DocumentOperationException("STALE_REVISION", "The document changed before export. Review the current document before exporting.");
            if (options["base64"] is JsonValue && expectedRevision is null) throw new DocumentOperationException("REVISION_REQUIRED", "A rendered export must identify the document revision used by its renderer.");
            sourceBytes = (byte[])state.Bytes.Clone(); sourceText = state.Content.Text; sourcePath = path; warnings = state.Content.Warnings.ToArray();
        }
        finally { gate.Release(); }
        byte[] output;
        if (options["base64"] is JsonValue)
        {
            output = Convert.FromBase64String(Input.Required(options, "base64", checked((int)(DocumentEngine.MaximumDocumentBytes * 4 / 3 + 8))));
            if (exportFormat == "pdf") _ = new PdfDocumentFormat().Read(output);
            else if (exportFormat is "png" or "jpg" or "jpeg") _ = new ImageDocumentFormat().Read(output);
            else throw new ArgumentException("Rendered exports must be a PDF or image.");
        }
        else if (exportFormat is "csv" or "tsv" && Kind == "sheets")
            output = Encoding.UTF8.GetBytes(SpreadsheetDelimited.Export(sourceBytes, Input.Text(options, "sheetId"), exportFormat == "tsv" ? '\t' : ',', Input.Flag(options, "formulas")));
        else if (exportFormat == "pdf" && NativeDocumentRenderer.CanRenderPdf(Kind)) output = await NativeDocumentRenderer.RenderPdfAsync(Kind, sourceBytes, options, ct);
        else if (Kind == "pdf" && exportFormat is "docx" or "xlsx" or "pptx")
        {
            var conversion = await PdfOfficeConverter.ConvertAsync(sourceBytes, exportFormat, options, ct);
            output = conversion.Bytes; warnings = warnings.Concat(conversion.Warnings).Distinct(StringComparer.Ordinal).ToArray();
        }
        else if (NativeSourceConverter.Supports(Kind, exportFormat))
        {
            var conversion = await NativeSourceConverter.ConvertAsync(Kind, sourceBytes, exportFormat, sourcePath, Input.Flag(options, "allowLocalImages"), ct);
            output = conversion.Bytes; warnings = warnings.Concat(conversion.Warnings).Distinct(StringComparer.Ordinal).ToArray();
        }
        else if (exportFormat == "txt") output = Encoding.UTF8.GetBytes(sourceText);
        else if (System.IO.Path.GetExtension(sourcePath).Equals("." + exportFormat, StringComparison.OrdinalIgnoreCase)) output = sourceBytes;
        else throw new DocumentOperationException("UNSUPPORTED_EXPORT", "This format needs the native document renderer. Choose its Export command.");
        if (output.LongLength > DocumentEngine.MaximumDocumentBytes) throw new IOException("The converted file exceeds the native document size limit. Convert fewer pages.");
        await gate.WaitAsync(ct);
        try
        {
            RequireOpen();
            if (revision != capturedRevision) throw new DocumentOperationException("STALE_REVISION", "The document changed during rendering. No export was published; review and export the current revision.");
            if (!string.Equals(destinationPhysical, DocumentRecoveryStore.ResolvePhysicalPath(destination), OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal)) throw new IOException("The export destination was redirected during rendering.");
            await DocumentEngine.AtomicWriteAsync(destination, output, overwrite, existingHash, ct);
            return new JsonObject { ["exported"] = true, ["path"] = destination, ["format"] = exportFormat, ["bytes"] = output.Length,
                ["documentId"] = Id, ["documentRevision"] = capturedRevision, ["sourcePath"] = sourcePath, ["sourceHash"] = DocumentEngine.Fingerprint(sourceBytes),
                ["sha256"] = DocumentEngine.Fingerprint(output), ["warnings"] = Input.Strings(warnings), ["verificationStatus"] = "not-checked" };
        }
        finally { gate.Release(); }
    }
}
