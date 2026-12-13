using System.Text.Json.Nodes;

namespace Nawa.Documents;

public sealed partial class DocumentSession
{
    private async Task<(byte[] Template, long Revision, string Path)> MailMergeSnapshotAsync(JsonObject options, long? expectedRevision, CancellationToken ct)
    {
        await gate.WaitAsync(ct);
        try
        {
            RequireOpen();
            if (Kind != "docs" || state.Content.ReadOnly) throw new DocumentOperationException("READ_ONLY", "Choose an editable Word document for mail merge.");
            if (expectedRevision is null) throw new DocumentOperationException("REVISION_REQUIRED", "Mail merge must identify the document revision used by the template.");
            if (expectedRevision != revision) throw new DocumentOperationException("STALE_REVISION", "The template changed. Review the current template before merging.");
            var template = options["templateBase64"] is JsonValue ? Convert.FromBase64String(options.Required("templateBase64", checked((int)(DocumentEngine.MaximumDocumentBytes * 4 / 3 + 8)))) : (byte[])state.Bytes.Clone();
            return (template, revision, path);
        }
        finally { gate.Release(); }
    }
    internal async Task<JsonObject> PreviewMailMergeAsync(JsonObject options, long? expectedRevision, CancellationToken ct)
    {
        var captured = await MailMergeSnapshotAsync(options, expectedRevision, ct);
        var record = options["record"] as JsonObject ?? throw new ArgumentException("Supply one recipient object for preview.");
        var recipients = NativeWordMailMerge.FromJson(new JsonArray(record.DeepClone()));
        var bytes = await Task.Run(() => NativeWordMailMerge.MergeOne(captured.Template, recipients.Records[0], ct), ct);
        await gate.WaitAsync(ct);
        try { RequireOpen(); if (revision != captured.Revision) throw new DocumentOperationException("STALE_REVISION", "The template changed during preview."); }
        finally { gate.Release(); }
        return new() { ["base64"] = Convert.ToBase64String(bytes), ["mime"] = "application/vnd.openxmlformats-officedocument.wordprocessingml.document", ["documentId"] = Id, ["documentRevision"] = captured.Revision, ["templateHash"] = DocumentEngine.Fingerprint(captured.Template), ["readOnlyPreview"] = true };
    }
    internal async Task<JsonObject> ExportMailMergeAsync(string destination, JsonObject options, long? expectedRevision, CancellationToken ct)
    {
        var mode = options.Text("mode", "combined"); if (mode is not ("combined" or "archive")) throw new ArgumentException("Mail merge output must be combined or archive.");
        var extension = mode == "archive" ? ".zip" : ".docx";
        if (!System.IO.Path.GetExtension(destination).Equals(extension, StringComparison.OrdinalIgnoreCase)) throw new ArgumentException("The mail merge output extension must be " + extension + ".");
        var physical = DocumentRecoveryStore.ResolvePhysicalPath(destination); var existed = File.Exists(destination); var overwrite = existed && options.Flag("overwrite");
        if (existed && !overwrite) throw new IOException("The mail merge destination already exists. Review overwriting it or choose another name.");
        var existingHash = overwrite ? DocumentEngine.Fingerprint(await DocumentEngine.ReadBoundedAsync(destination, ct)) : null;
        var captured = await MailMergeSnapshotAsync(options, expectedRevision, ct);
        var recipients = NativeWordMailMerge.FromJson(options["records"] as JsonArray ?? throw new ArgumentException("Supply recipient records."));
        var bytes = await Task.Run(() => mode == "archive" ? NativeWordMailMerge.MergeArchive(captured.Template, recipients, System.IO.Path.GetFileNameWithoutExtension(captured.Path), ct) : NativeWordMailMerge.MergeCombined(captured.Template, recipients, ct), ct);
        await gate.WaitAsync(ct);
        try
        {
            RequireOpen(); if (revision != captured.Revision) throw new DocumentOperationException("STALE_REVISION", "The template changed during merging. No output was published.");
            if (!string.Equals(physical, DocumentRecoveryStore.ResolvePhysicalPath(destination), OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal)) throw new IOException("The mail merge destination was redirected during rendering.");
            if (string.Equals(physical, DocumentRecoveryStore.ResolvePhysicalPath(path), OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal)) throw new IOException("Mail merge cannot overwrite its template.");
            await DocumentEngine.AtomicWriteAsync(destination, bytes, overwrite, existingHash, ct);
        }
        finally { gate.Release(); }
        return new() { ["exported"] = true, ["path"] = destination, ["mode"] = mode, ["records"] = recipients.Records.Count, ["bytes"] = bytes.Length, ["documentId"] = Id, ["documentRevision"] = captured.Revision, ["templateHash"] = DocumentEngine.Fingerprint(captured.Template), ["sha256"] = DocumentEngine.Fingerprint(bytes) };
    }
}

public sealed partial class DocumentModule
{
    private async Task<JsonNode?> InvokeMailMergeAsync(string method, JsonObject args, CancellationToken ct)
    {
        if (method == "documents.mailmerge.import")
        {
            var bytes = Convert.FromBase64String(args.Required("base64", 23_000_000)); var name = args.Required("fileName", 260);
            var delimiter = args.Text("delimiter", ","); if (delimiter.Length != 1) throw new ArgumentException("Use one delimiter character.");
            return await Task.Run(() => NativeWordMailMerge.Import(bytes, name, args.Text("sheet"), delimiter[0], ct).ToJson(), ct);
        }
        if (!sessions.TryGetValue(args.Text("id"), out var session)) throw new DocumentOperationException("DOCUMENT_CLOSED", "The Word template is not open.");
        if (method == "documents.mailmerge.preview") return await session.PreviewMailMergeAsync(args, ExpectedRevision(args), ct);
        if (method != "documents.mailmerge.export") throw new DocumentOperationException("UNSUPPORTED_OPERATION", "Unknown mail merge operation.");
        var destination = AbsolutePath(args.Required("path")); await openGate.WaitAsync(ct);
        try
        {
            var physical = DocumentRecoveryStore.ResolvePhysicalPath(destination);
            if (sessions.Values.Any(open => string.Equals(DocumentRecoveryStore.ResolvePhysicalPath(open.Path), physical, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))) throw new IOException("The output destination is an open document. Choose another path.");
            return await session.ExportMailMergeAsync(destination, args, ExpectedRevision(args), ct);
        }
        finally { openGate.Release(); }
    }
}
