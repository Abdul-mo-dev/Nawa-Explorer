using System.Text.Json.Nodes;

namespace Nawa.Documents;

public sealed partial class DocumentEngine
{
    public async Task<DocumentSession> RestoreAsync(DocumentRecoverySnapshot snapshot, CancellationToken ct = default)
    {
        DocumentRecoveryStore.ValidateSourceSnapshot(snapshot);
        if (!formats.TryGetValue(snapshot.Kind, out var format)) throw new DocumentOperationException("UNSUPPORTED_FORMAT", "The recovered document format is unavailable.");
        var parsed = await Task.Run(() => format.Read(snapshot.Bytes), ct); if (parsed.ReadOnly) throw new DocumentOperationException("READ_ONLY", "This recovered document cannot be edited by the native engine.");
        var changed = await DocumentRecoveryStore.SourceStatusAsync(snapshot, ct) != "unchanged";
        return DocumentSession.FromRecovery(snapshot, format, parsed, changed);
    }
}
public sealed partial class DocumentSession
{
    private string sourcePhysicalPath = "";
    private string sourceOriginalRevision = "";
    private bool recoveredDirty;
    internal static DocumentSession FromRecovery(DocumentRecoverySnapshot snapshot, IDocumentFormat format, DocumentContent content, bool sourceChanged)
    {
        var session = new DocumentSession(snapshot.Path, format, (byte[])snapshot.Bytes.Clone(), content, snapshot.RequiresSaveAs || sourceChanged, snapshot.ImportedFrom, suggestedName: snapshot.SuggestedName)
        {
            diskRevision = snapshot.FileRevision, sourceOriginalRevision = snapshot.FileRevision, sourcePhysicalPath = snapshot.SourcePhysicalPath,
            revision = Math.Max(1, snapshot.Revision + 1), recoveredDirty = true
        };
        return session;
    }
    public async Task<DocumentRecoverySnapshot?> CaptureRecoveryAsync(long expectedRevision, long draftGeneration, JsonObject editorState, byte[]? nativeDraft = null, CancellationToken ct = default)
    {
        await gate.WaitAsync(ct);
        try
        {
            RequireOpen(); if (revision != expectedRevision) throw new DocumentOperationException("STALE_REVISION", "The document changed before its recovery snapshot was captured.");
            if (state.Content.ReadOnly) return null; DocumentRecoveryStore.ValidateEditorState(editorState);
            var bytes = nativeDraft ?? state.Bytes;
            if (bytes.LongLength > DocumentEngine.MaximumDocumentBytes) throw new InvalidDataException("The recovery snapshot exceeds 64 MiB.");
            if (nativeDraft is not null) _ = await Task.Run(() => format.Read(nativeDraft), ct);
            var hasEditorDraft = editorState.Any(x => x.Key != "version" && x.Value is not null && x.Value.ToJsonString() is not ("{}" or "[]"));
            if (!Dirty && nativeDraft is null && !hasEditorDraft) return null;
            return new(Id, path, Kind, (byte[])bytes.Clone(), sourceOriginalRevision, sourcePhysicalPath, revision, draftGeneration, requiresSaveAs, importedFrom, (JsonObject)editorState.DeepClone(), DateTimeOffset.UtcNow, path.Length == 0 ? draftName : null);
        }
        finally { gate.Release(); }
    }
}
