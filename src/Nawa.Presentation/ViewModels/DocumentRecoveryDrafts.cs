using System.Text.Json.Nodes;
using Nawa.Presentation.Infrastructure;

namespace Nawa.Presentation.ViewModels;

public sealed partial class DocumentTabViewModel
{
    private long _lastRecoveryRevision = -1, _lastRecoveryDraft = -1;
    private bool _lastRecoveryDirty;
    /// <summary>Captures live editor drafts without applying them or saving the source file.</summary>
    public async Task<bool> CheckpointRecoveryAsync(CancellationToken ct = default)
    {
        if (IsClosing || !CanSave || !_loaded || !IsDirty && _lastRecoveryRevision < 0) return false;
        await _mutation.WaitAsync(ct);
        try
        {
            if (IsClosing || _applying) return false;
            var revision = Revision; var generation = DraftGeneration; var dirty = IsDirty;
            if (_lastRecoveryRevision == revision && _lastRecoveryDraft == generation && _lastRecoveryDirty == dirty) return false;
            var state = new JsonObject { ["version"] = 1 };
            if (IsText && Content != _savedContent) state["content"] = Content;
            var rows = Elements.Where(item => item.IsChanged).Select(item => (JsonNode)new JsonObject { ["id"] = item.Id, ["parentId"] = item.ParentId, ["text"] = item.Text }).ToArray(); if (rows.Length > 0) state["rows"] = new JsonArray(rows);
            var cells = Worksheets.SelectMany(sheet => sheet.Cells.Where(cell => cell.IsChanged).Select(cell => (JsonNode)new JsonObject { ["sheetId"] = sheet.Id, ["address"] = cell.Id, ["text"] = cell.Text })).ToArray(); if (cells.Length > 0) state["cells"] = new JsonArray(cells);
            if (_pendingOperations.Count > 0) state["pendingOperations"] = new JsonArray(_pendingOperations.Select(item => (JsonNode)new JsonObject { ["key"] = item.Key, ["operation"] = item.Value.Operation, ["args"] = item.Value.Arguments.DeepClone() }).ToArray());
            if (_editorDrafts.Count > 0) state["editorDrafts"] = new JsonObject(_editorDrafts.Select(item => new KeyValuePair<string, JsonNode?>(item.Key, JsonValue.Create(item.Value))));
            var nativeBytes = _nativeDirty ? CaptureNativeDraft() : null;
            var result = await CallAsync("documents.recovery.checkpoint", new() { ["id"] = Id, ["expectedRevision"] = revision, ["draftGeneration"] = generation, ["editorState"] = state, ["base64"] = nativeBytes is null ? null : Convert.ToBase64String(nativeBytes) }, ct);
            if (Revision == revision && DraftGeneration == generation && !result.Bool("superseded")) { _lastRecoveryRevision = revision; _lastRecoveryDraft = generation; _lastRecoveryDirty = dirty; }
            return result.Bool("saved");
        }
        finally { _mutation.Release(); }
    }
    public void RestoreEditorState(JsonObject state, long draftGeneration)
    {
        if (state.Int("version", 1) != 1) throw new InvalidDataException(Text["recoveryUnsupportedDraft"]);
        var rows = state["rows"].Objects().ToArray(); var cells = state["cells"].Objects().ToArray();
        if (rows.Any(row => !Elements.Any(item => item.Id == row.Text("id") && item.ParentId == row.Text("parentId"))) || cells.Any(cell => !Worksheets.Any(sheet => sheet.Id == cell.Text("sheetId")))) throw new InvalidDataException(Text["recoveryUnsupportedDraft"]);
        if (state["content"] is JsonValue && IsText) Content = state.Text("content");
        foreach (var row in rows) Elements.Single(item => item.Id == row.Text("id") && item.ParentId == row.Text("parentId")).Text = row.Text("text");
        foreach (var cell in cells) SetCellDraft(cell.Text("sheetId"), cell.Text("address"), cell.Text("text"));
        foreach (var operation in state["pendingOperations"].Objects()) StageOperation(operation.Text("key"), operation.Text("operation"), operation["args"].Object());
        foreach (var entry in state["editorDrafts"].Object()) SetEditorDraft(entry.Key, entry.Value?.GetValue<string>() ?? "");
        _draftGeneration = Math.Max(_draftGeneration, draftGeneration + 1); RefreshDirty();
    }
}
