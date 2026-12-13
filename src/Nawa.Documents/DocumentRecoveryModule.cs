using System.Collections.Concurrent;
using System.Text.Json.Nodes;

namespace Nawa.Documents;

public sealed partial class DocumentModule
{
    private readonly ConcurrentDictionary<string, string> recoveryIds = new();
    private string RecoveryId(string sessionId) => recoveryIds.GetValueOrDefault(sessionId, sessionId);
    private async Task ClearRecoveryAsync(string id, CancellationToken ct)
    {
        if (recovery is null) return; await recovery.ClearAsync(RecoveryId(id), ct); events.Publish("recovery.changed");
    }
    private async Task<JsonNode?> InvokeRecoveryAsync(string method, JsonObject args, CancellationToken ct)
    {
        if (method == "documents.recovery.list")
        {
            var entries = recovery is null ? new JsonArray() : await recovery.ListAsync(ct);
            foreach (var entry in entries.OfType<JsonObject>()) { var open = sessions.Keys.Any(id => RecoveryId(id) == Input.Text(entry, "id")); entry["isOpen"] = open; if (open) entry["canRestore"] = false; }
            return new JsonObject { ["enabled"] = recovery is not null, ["entries"] = entries, ["maximumEntries"] = DocumentRecoveryStore.MaximumEntries, ["maximumTotalBytes"] = DocumentRecoveryStore.MaximumTotalBytes };
        }
        if (recovery is null) throw new DocumentOperationException("RECOVERY_DISABLED", "Document recovery is not enabled for this host.");
        if (method == "documents.recovery.checkpoint")
        {
            var id = Input.Required(args, "id", 64); if (!sessions.TryGetValue(id, out var session)) throw new DocumentOperationException("DOCUMENT_CLOSED", "This document is no longer open.");
            var expected = ExpectedRevision(args) ?? throw new DocumentOperationException("REVISION_REQUIRED", "Recovery requires the exact editor session revision.");
            var draftGeneration = 0L;
            if (args.ContainsKey("draftGeneration"))
            {
                if (args["draftGeneration"] is not JsonValue generationValue) throw new ArgumentException("Invalid editor draft generation.");
                if (generationValue.TryGetValue<long>(out var number)) draftGeneration = number;
                else if (generationValue.TryGetValue<int>(out var integer)) draftGeneration = integer;
                else throw new ArgumentException("Invalid editor draft generation.");
                if (draftGeneration < 0) throw new ArgumentException("Invalid editor draft generation.");
            }
            var key = RecoveryId(id); var epoch = recovery.BeginCheckpoint(key); var state = args["editorState"] is JsonObject value ? (JsonObject)value.DeepClone() : new JsonObject(); byte[]? nativeDraft = null;
            if (args["base64"] is JsonValue) nativeDraft = Convert.FromBase64String(Input.Required(args, "base64", checked((int)(DocumentEngine.MaximumDocumentBytes * 4 / 3 + 8))));
            var snapshot = await session.CaptureRecoveryAsync(expected, draftGeneration, state, nativeDraft, ct);
            if (snapshot is null) { await recovery.ClearAsync(key, ct); return new JsonObject { ["saved"] = false, ["clean"] = true }; }
            var result = await recovery.CheckpointAsync(snapshot with { Id = key }, epoch, ct); return result;
        }
        if (method == "documents.recovery.restore")
        {
            var id = Input.Required(args, "recoveryId", 32); var generation = Input.Required(args, "generation", 128); await openGate.WaitAsync(ct);
            try
            {
                var snapshot = await recovery.ReadAsync(id, generation, ct);
                if (sessions.Values.Any(x => RecoveryId(x.Id) == id || snapshot.Path.Length > 0 && string.Equals(x.Path, snapshot.Path, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))) throw new DocumentOperationException("RECOVERY_ALREADY_OPEN", "This source is already open. Close it after reviewing its changes before restoring this recovery entry.");
                var session = await engine.RestoreAsync(snapshot, ct); recoveryIds[session.Id] = id; var document = await AddAsync(session, ct);
                events.Publish("recovery.changed"); return new JsonObject { ["document"] = document, ["editorState"] = snapshot.EditorState.DeepClone(), ["draftGeneration"] = snapshot.DraftGeneration, ["recoveryId"] = id };
            }
            finally { openGate.Release(); }
        }
        if (method == "documents.recovery.discard")
        {
            if (args["entries"] is not JsonArray { Count: > 0 and <= DocumentRecoveryStore.MaximumEntries } entries || entries.Any(x => x is not JsonObject)) throw new ArgumentException("Choose the recovery entries to discard.");
            var selected = entries.OfType<JsonObject>().Select(x => (Id: Input.Required(x, "id", 32), Generation: Input.Required(x, "generation", 128))).ToArray();
            if (selected.Any(entry => sessions.Keys.Any(id => RecoveryId(id) == entry.Id))) throw new DocumentOperationException("RECOVERY_ALREADY_OPEN", "Close the recovered document normally to clear its recovery checkpoint.");
            await recovery.DiscardAsync(selected, ct); events.Publish("recovery.changed"); return new JsonObject { ["discarded"] = selected.Length };
        }
        if (method == "documents.recovery.clearForClose")
        {
            if (args["documents"] is not JsonArray { Count: <= 100 } values || values.Any(x => x is not JsonObject)) throw new ArgumentException("Provide the document close decisions.");
            // Validate all reviewed close revisions before clearing any checkpoint.
            foreach (var value in values.OfType<JsonObject>())
            {
                if (!sessions.TryGetValue(Input.Required(value, "id", 64), out var session)) throw new DocumentOperationException("DOCUMENT_CLOSED", "A reviewed document is no longer open.");
                var expected = ExpectedRevision(value) ?? throw new DocumentOperationException("REVISION_REQUIRED", "A close cleanup requires the reviewed document revision.");
                _ = await session.BytesAsync(ct, expected);
                if (session.Dirty && !Input.Flag(value, "discard")) throw new DocumentOperationException("UNSAVED_DOCUMENT", "A document still has unreviewed unsaved changes.");
            }
            foreach (var value in values.OfType<JsonObject>()) await ClearRecoveryAsync(Input.Required(value, "id", 64), ct);
            return new JsonObject { ["cleared"] = values.Count };
        }
        throw new DocumentOperationException("UNSUPPORTED_OPERATION", "This recovery operation is unavailable.");
    }
}
