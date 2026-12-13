using System.Collections.Concurrent;
using System.Text.Json.Nodes;
using Nawa.Core.Contracts;

namespace Nawa.Documents;

/// <summary>Application/agent adapter for the independent managed document engines.</summary>
public sealed partial class DocumentModule(INativeHost native, NawaEventBus events, Func<string, CancellationToken, Task>? recordRecent = null, string? recoveryDirectory = null) : INawaModule, IAsyncDisposable
{
    private readonly DocumentEngine engine = new();
    private readonly DocumentRecoveryStore? recovery = recoveryDirectory is null ? null : new(recoveryDirectory);
    private readonly ConcurrentDictionary<string, DocumentSession> sessions = new();
    private readonly SemaphoreSlim openGate = new(1, 1);
    public bool CanHandle(string method) => method.StartsWith("documents.", StringComparison.Ordinal);
    public JsonArray List() => new(sessions.Values.OrderBy(x => x.Path, StringComparer.Ordinal).Select(x => (JsonNode)x.Descriptor()).ToArray());
    private static string AbsolutePath(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !Path.IsPathRooted(path)) throw new ArgumentException("Choose an absolute document path."); return Path.GetFullPath(path);
    }
    private static long? ExpectedRevision(JsonObject args)
    {
        if (!args.ContainsKey("expectedRevision")) return null;
        if (args["expectedRevision"] is JsonValue value)
        {
            if (value.TryGetValue<long>(out var revision) && revision >= 0) return revision;
            if (value.TryGetValue<int>(out var integer) && integer >= 0) return integer;
        }
        throw new ArgumentException("expectedRevision must be a nonnegative integer.");
    }
    private void Changed(DocumentSession session)
    {
        events.Publish("document.changed", session.Descriptor()); events.Publish("documents.changed", List());
    }
    private async Task<JsonObject> AddAsync(DocumentSession session, CancellationToken ct)
    {
        sessions[session.Id] = session;
        if (recordRecent is not null && session.Path.Length > 0) await recordRecent(session.Path, ct);
        Changed(session); return await session.ReadAsync(ct);
    }
    public async Task<JsonNode?> InvokeAsync(string method, JsonObject args, CancellationToken ct = default)
    {
        if (method.StartsWith("documents.mailmerge.", StringComparison.Ordinal)) return await InvokeMailMergeAsync(method, args, ct);
        if (method.StartsWith("documents.recovery.", StringComparison.Ordinal)) return await InvokeRecoveryAsync(method, args, ct);
        if (method == "documents.list") return List();
        if (method == "documents.capabilities") return DocumentCapabilities.Get(Input.Required(args, "kind", 32));
        if (method == "documents.extract") return await engine.ExtractAsync(AbsolutePath(Input.Required(args, "path")), ct, Input.Text(args, "language", "auto"));
        if (method == "documents.open")
        {
            await openGate.WaitAsync(ct);
            try
            {
                var path = AbsolutePath(Input.Required(args, "path"));
                var existing = sessions.Values.FirstOrDefault(x => string.Equals(x.Path, path, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal));
                return existing is null ? await AddAsync(await engine.OpenAsync(path, ct), ct) : await existing.ReadAsync(ct);
            }
            finally { openGate.Release(); }
        }
        if (method == "documents.draft")
        {
            if (Input.Text(args, "path").Length > 0) throw new ArgumentException("A source draft has no destination path. Use Save As after reviewing it.");
            var kind = Input.Required(args, "kind", 32); var content = Input.Required(args, "content", DocumentEngine.MaximumSourceDraftBytes);
            return await AddAsync(await engine.CreateDraftAsync(kind, content, Input.Text(args, "name", Input.Text(args, "title", "Untitled")), ct), ct);
        }
        if (method is "documents.new" or "documents.generate")
        {
            var kind = DocumentCapabilities.NormalizeKind(Input.Text(args, "kind", Input.Text(args, "type", "text")));
            var title = Input.Text(args, "title", "Untitled"); var path = Input.Text(args, "path");
            if (path.Length == 0)
            {
                var picked = await native.InvokeAsync("dialog.save", new JsonObject { ["title"] = "Create document", ["defaultPath"] = title + DocumentCapabilities.Extension(kind), ["filters"] = new JsonArray(new JsonObject { ["name"] = kind, ["extensions"] = Input.Strings([DocumentCapabilities.Extension(kind).TrimStart('.')]) }) }, ct);
                path = picked?["filePath"]?.GetValue<string>() ?? "";
                if (path.Length == 0) return new JsonObject { ["cancelled"] = true, ["ok"] = false };
            }
            await openGate.WaitAsync(ct);
            try { return await AddAsync(await engine.CreateAsync(AbsolutePath(path), kind, title, Input.Text(args, "content"), ct), ct); }
            finally { openGate.Release(); }
        }
        var id = Input.Text(args, "id", Input.Text(args, "documentId"));
        if (!sessions.TryGetValue(id, out var session)) throw new DocumentOperationException("DOCUMENT_CLOSED", "This document is not open.");
        switch (method)
        {
            case "documents.get": case "documents.read": return await session.ReadAsync(ct);
            case "documents.readText":
                var read = await session.ReadAsync(ct); return new JsonObject { ["content"] = read["text"]!.DeepClone(), ["revision"] = read["revision"]!.DeepClone() };
            case "documents.bytes": return new JsonObject { ["base64"] = Convert.ToBase64String(await session.BytesAsync(ct)), ["mime"] = DocumentEngine.MimeForPath(session.Descriptor()["suggestedName"]!.GetValue<string>()) };
            case "documents.trace":
            {
                if (session.Kind != "sheets") throw new ArgumentException("Formula tracing requires an open spreadsheet.");
                var traceRevision = ExpectedRevision(args) ?? throw new DocumentOperationException("REVISION_REQUIRED", "Read the current workbook revision before tracing its formulas.");
                var traceBytes = await session.BytesAsync(ct, traceRevision);
                var trace = SpreadsheetFormulaTrace.Trace(traceBytes, Input.Required(args, "sheetId", 128), Input.Required(args, "address", 32), Input.Text(args, "direction", "precedents"));
                trace["documentId"] = session.Id; trace["revision"] = traceRevision;
                return trace;
            }
            case "documents.pdfObjects":
            {
                if (session.Kind != "pdf") throw new ArgumentException("PDF object inventory requires an open PDF document.");
                var objectRevision = ExpectedRevision(args) ?? throw new DocumentOperationException("REVISION_REQUIRED", "Read the current document revision before requesting its PDF objects.");
                var objectBytes = await session.BytesAsync(ct, objectRevision);
                var objects = (await PdfNativeObjects.ReadAsync(objectBytes, args.Int("page", -1), ct)).ToJson();
                objects["documentId"] = session.Id; objects["revision"] = objectRevision;
                return objects;
            }
            case "documents.export":
            {
                var path = AbsolutePath(Input.Required(args, "path"));
                await openGate.WaitAsync(ct);
                try
                {
                    var physical = DocumentRecoveryStore.ResolvePhysicalPath(path);
                    if (sessions.Values.Any(open => open.Path.Length > 0 && string.Equals(DocumentRecoveryStore.ResolvePhysicalPath(open.Path), physical, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal)))
                        throw new IOException("The export destination is an open document. Choose a different path so no open session is overwritten.");
                    return await session.ExportAsync(path, (JsonObject)args.DeepClone(), ExpectedRevision(args), ct);
                }
                finally { openGate.Release(); }
            }
            case "documents.operations":
                var capabilities = DocumentCapabilities.Get(session.Kind); capabilities["id"] = session.Id; capabilities["readOnly"] = !session.Descriptor()["canSave"]!.GetValue<bool>(); return capabilities;
            case "documents.execute": case "documents.setText":
            {
                var operation = method == "documents.setText" ? "set_content" : Input.Required(args, "operation", 100);
                var input = method == "documents.setText" ? new JsonObject { ["content"] = Input.Text(args, "content") } : args["args"] as JsonObject ?? new JsonObject();
                var revision = ExpectedRevision(args);
                var result = await session.ExecuteAsync(operation, input, revision, ct); Changed(session); return result;
            }
            case "documents.undo": case "documents.redo":
                var undo = await session.UndoAsync(method == "documents.redo", ct); Changed(session); return undo;
            case "documents.dirty": return new JsonObject { ["dirty"] = session.Dirty };
            case "documents.save": case "documents.saveAs":
            {
                var path = Input.Text(args, "path"); var overwrite = Input.Flag(args, "overwrite");
                if (method == "documents.saveAs" && path.Length == 0)
                {
                    var picked = await native.InvokeAsync("dialog.save", new JsonObject { ["title"] = "Save document as", ["defaultPath"] = session.Path.Length > 0 ? session.Path : session.Descriptor()["suggestedName"]!.GetValue<string>() }, ct);
                    path = picked?["filePath"]?.GetValue<string>() ?? ""; overwrite = picked?["overwrite"]?.GetValue<bool>() ?? false;
                    if (path.Length == 0) return new JsonObject { ["saved"] = false, ["cancelled"] = true };
                }
                await openGate.WaitAsync(ct);
                try
                {
                    if (path.Length > 0)
                    {
                        path = AbsolutePath(path);
                        if (sessions.Values.Any(x => x.Id != id && string.Equals(x.Path, path, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))) throw new IOException("The Save As destination is already open. Close it or choose a different name.");
                    }
                    var saved = await session.SaveAsync(path.Length > 0 ? path : null, overwrite, ct); await ClearRecoveryAsync(session.Id, ct); if (recordRecent is not null) await recordRecent(session.Path, ct); Changed(session); return saved;
                }
                finally { openGate.Release(); }
            }
            case "documents.print":
                var pdfBytes = await NativeDocumentRenderer.RenderPdfAsync(session.Kind, await session.BytesAsync(ct, ExpectedRevision(args)), args, ct);
                return await native.InvokeAsync("document.print", new JsonObject { ["id"] = id, ["path"] = session.Path, ["kind"] = "pdf", ["base64"] = Convert.ToBase64String(pdfBytes), ["mime"] = "application/pdf" }, ct);
            case "documents.close":
                var discard = Input.Flag(args, "discard"); var closeRevision = ExpectedRevision(args);
                if (discard && closeRevision is null) throw new DocumentOperationException("REVISION_REQUIRED", "Discard requires the document revision that was explicitly reviewed.");
                if (!await session.TryCloseAsync(discard, closeRevision, ct)) return new JsonObject { ["requiresConfirmation"] = true, ["document"] = session.Descriptor() };
                sessions.TryRemove(id, out _); await ClearRecoveryAsync(id, ct); recoveryIds.TryRemove(id, out _); events.Publish("documents.changed", List()); return new JsonObject { ["closed"] = true };
            default: throw new DocumentOperationException("UNSUPPORTED_OPERATION", $"The native document service does not implement '{method}'.");
        }
    }
    public async ValueTask DisposeAsync()
    {
        foreach (var session in sessions.Values) await session.DisposeAsync(); sessions.Clear();
    }
}
