using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Nawa.Presentation.Infrastructure;
using Nawa.Presentation.Services;

namespace Nawa.Presentation.ViewModels;

public sealed class DocumentElementViewModel : ObservableObject
{
    private string _text;
    private string _original;
    public DocumentElementViewModel(string id, string label, string text, string parentId = "", JsonObject? data = null)
    { Id = id; Label = label; _text = _original = text; ParentId = parentId; Data = data ?? new(); }
    public string Id { get; }
    public string Label { get; }
    public string ParentId { get; }
    public JsonObject Data { get; }
    public string Text { get => _text; set { if (Set(ref _text, value)) Raise(nameof(IsChanged)); } }
    public bool IsChanged => Text != _original;
    public void AcceptApplied(string appliedText) { _original = appliedText; Raise(nameof(IsChanged)); }
}

public sealed class WorksheetViewModel(string id, string name, IEnumerable<DocumentElementViewModel> cells)
{
    public string Id { get; } = id;
    public string Name { get; } = name;
    public ObservableCollection<DocumentElementViewModel> Cells { get; } = new(cells);
}

public sealed record DocumentOperation(string Name, string Description, string Example)
{
    public static DocumentOperation From(JsonNode? value) => new(value.Text("name", value.Text("operation")), value.Text("description"), value?["example"].Pretty() ?? "{}");
}
public sealed record DocumentCloseDecision(long Revision, long DraftGeneration, bool Discard);

/// <summary>Managed document session with native editable rows and explicit save/close semantics.</summary>
public sealed partial class DocumentTabViewModel : FeatureViewModel
{
    private string _title = "", _path = "", _kind = "text", _content = "", _savedContent = "", _operationArguments = "{}";
    private bool _dirty, _canSave = true, _canUndo, _canRedo, _loaded, _applying, _isClosing;
    private long _revision, _draftGeneration, _latestObservedRevision, _snapshotRequest;
    private Task _latestSnapshotLoad = Task.CompletedTask;
    private readonly Dictionary<string, string> _editorDrafts = [];
    private Func<byte[]>? _captureNativeEditor;
    public Func<bool, Task<bool>>? NativeHistoryAsync { get; set; }
    private bool nativeCanUndo, nativeCanRedo;
    public void RefreshNativeHistory(bool canUndo, bool canRedo)
    {
        nativeCanUndo = canUndo; nativeCanRedo = canRedo;
        Undo?.Refresh(); Redo?.Refresh();
    }
    private byte[]? _nativeDraft;
    private bool _nativeDirty;
    private bool _requiresSaveAs;
    private string _suggestedName = "";
    private readonly Dictionary<string, (string Operation, JsonObject Arguments)> _pendingOperations = [];
    private readonly SemaphoreSlim _mutation = new(1, 1);
    private DocumentOperation? _selectedOperation;
    private DocumentElementViewModel? _selectedElement;
    private WorksheetViewModel? _selectedWorksheet;
    public DocumentTabViewModel(ShellViewModel shell, JsonObject descriptor) : base(shell)
    {
        Id = descriptor.Text("id"); UpdateDescriptor(descriptor);
        Save = Command(async () => await SaveAsync(), () => CanSave && !IsClosing);
        SaveAs = Command(async () => await SaveAsync(true), () => CanSave && !IsClosing);
        Close = Command(async () => await Shell.CloseDocumentAsync(this));
        Apply = Command(ApplyDraftsAsync, () => CanSave && HasLocalDraft && !IsClosing);
        Undo = Command(() => UndoRedoAsync(false), () => nativeCanUndo || CanUndo || HasLocalDraft);
        Redo = Command(() => UndoRedoAsync(true), () => nativeCanRedo || CanRedo && !HasLocalDraft);
        ExecuteOperation = Command(ExecuteSelectedOperationAsync, () => CanSave && SelectedOperation is not null);
        OpenFileChat = Command(async () => { await PrepareChatSnapshotAsync(); Shell.ShowFileChat(this, newConversation: Shell.FileChatFor(this).IsSelectionOnly); });
        OpenSelectionChat = Command(OpenSelectionChatAsync, () => CaptureSelectionAsync is not null && !IsClosing);
        OpenLink = Command(async (value, cancellationToken) => { if (Uri.TryCreate(value?.ToString(), UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https" or "mailto") await Dialogs.OpenExternalAsync(uri, cancellationToken); });
    }
    public string Id { get; }
    public string Title { get => _title; private set { if (Set(ref _title, value)) Raise(nameof(TabTitle)); } }
    public string TabTitle => IsDirty ? Title + " •" : Title;
    public string Path { get => _path; private set { if (Set(ref _path, value)) Raise(nameof(MarkdownWorkspaceRoot)); } }
    public string MarkdownWorkspaceRoot
    {
        get
        {
            if (Path.Length == 0) return "";
            return Shell.Workspaces.Where(workspace => ShellViewModel.Within(Path, workspace.Path))
                .OrderByDescending(workspace => workspace.Path.Length).FirstOrDefault()?.Path
                ?? System.IO.Path.GetDirectoryName(Path) ?? "";
        }
    }
    public Task<DocumentTabViewModel> OpenRelatedDocumentAsync(string path) => Shell.OpenDocumentAsync(path);
    public string Kind { get => _kind; private set { if (Set(ref _kind, value)) Raise(nameof(IsText)); } }
    public bool IsText => Kind is "text" or "markdown" or "html";
    public string Content { get => _content; set { if (Set(ref _content, value)) { _draftGeneration++; RefreshDirty(); } } }
    public long Revision { get => _revision; private set => Set(ref _revision, value); }
    public bool IsDirty => _dirty || HasLocalDraft;
    public bool HasLocalDraft => _applying || _nativeDirty || _pendingOperations.Count > 0 || HasStagedDrafts || Content != _savedContent || Elements.Any(item => item.IsChanged) || Worksheets.SelectMany(item => item.Cells).Any(item => item.IsChanged);
    public bool HasStagedDrafts => _editorDrafts.Count > 0;
    public bool IsClosing { get => _isClosing; private set { if (Set(ref _isClosing, value)) RefreshDirty(); } }
    public long DraftGeneration => _draftGeneration;
    public bool CanSave { get => _canSave; private set => Set(ref _canSave, value); }
    public bool CanUndo { get => _canUndo; private set => Set(ref _canUndo, value); }
    public bool CanRedo { get => _canRedo; private set => Set(ref _canRedo, value); }
    public JsonObject Structure { get; private set; } = new();
    public ObservableCollection<string> Warnings { get; } = [];
    public ObservableCollection<string> Limitations { get; } = [];
    public ObservableCollection<DocumentElementViewModel> Elements { get; } = [];
    public ObservableCollection<WorksheetViewModel> Worksheets { get; } = [];
    public ObservableCollection<DocumentOperation> Operations { get; } = [];
    public DocumentElementViewModel? SelectedElement { get => _selectedElement; set => Set(ref _selectedElement, value); }
    public WorksheetViewModel? SelectedWorksheet { get => _selectedWorksheet; set => Set(ref _selectedWorksheet, value); }
    public DocumentOperation? SelectedOperation
    {
        get => _selectedOperation;
        set { if (Set(ref _selectedOperation, value)) { OperationArguments = value?.Example ?? "{}"; ExecuteOperation.Refresh(); } }
    }
    public string OperationArguments { get => _operationArguments; set => Set(ref _operationArguments, value); }
    public AsyncCommand Save { get; }
    public AsyncCommand SaveAs { get; }
    public AsyncCommand Close { get; }
    public AsyncCommand Apply { get; }
    public AsyncCommand Undo { get; }
    public AsyncCommand Redo { get; }
    public AsyncCommand ExecuteOperation { get; }
    public AsyncCommand OpenFileChat { get; }
    public AsyncCommand OpenLink { get; }

    public void UpdateDescriptor(JsonObject descriptor, bool acceptRevision = false)
    {
        var incomingRevision = descriptor.Long("revision", Revision);
        _latestObservedRevision = Math.Max(_latestObservedRevision, incomingRevision);
        if (_loaded && incomingRevision < Revision) return;
        Title = descriptor.Text("title", Title); Path = descriptor.Text("path", Path); Kind = descriptor.Text("kind", Kind);
        _requiresSaveAs = descriptor.Bool("requiresSaveAs", _requiresSaveAs); _suggestedName = descriptor.Text("suggestedName", Title);
        _dirty = descriptor.Bool("dirty", _dirty); CanSave = descriptor.Bool("canSave", !descriptor.Bool("readOnly"));
        CanUndo = descriptor.Bool("canUndo", CanUndo); CanRedo = descriptor.Bool("canRedo", CanRedo);
        // Revision identifies the visible editable snapshot, not a newer list
        // descriptor whose content has not reached the editor yet.
        if (acceptRevision || !_loaded) Revision = incomingRevision;
        RefreshDirty();
    }
    public Task LoadAsync(bool force = false, long? expectedDraftGeneration = null)
    {
        var generation = expectedDraftGeneration ?? _draftGeneration;
        if (generation != _draftGeneration || HasLocalDraft && !force) return Task.CompletedTask;
        var request = ++_snapshotRequest;
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        // Publish completion before starting the read: a synchronous API or a
        // property-change callback may initiate another load re-entrantly.
        _latestSnapshotLoad = completion.Task;
        _ = LoadSnapshotAsync(request, generation, force, completion);
        return completion.Task;
    }
    private async Task LoadSnapshotAsync(long request, long generation, bool force, TaskCompletionSource completion)
    {
        try
        {
            var snapshot = (await CallAsync("documents.read", new() { ["id"] = Id })).Object();
            var capabilities = snapshot["capabilities"].Object();
            if (!capabilities.ContainsKey("operations")) capabilities = (await CallAsync("documents.operations", new() { ["id"] = Id })).Object();
            if (generation != _draftGeneration) return;
            if (request != _snapshotRequest)
            {
                // Keep last-request-wins publication, but an awaited mutation
                // reload must also await the read that took its place. Each
                // dependency points to a newer request, never an earlier one.
                await _latestSnapshotLoad;
                return;
            }
            if (_loaded && snapshot.Long("revision") < _latestObservedRevision || !force && HasLocalDraft) return;
            UpdateDescriptor(snapshot, true); Structure = snapshot["structure"].Copy();
            _savedContent = snapshot.Text("text", Structure.Text("content")); _content = _savedContent; Raise(nameof(Content));
            Warnings.ReplaceWith(snapshot["warnings"].Strings());
            Limitations.ReplaceWith(capabilities["limitations"].Strings());
            Operations.ReplaceWith(capabilities["operations"].Objects().Select(DocumentOperation.From));
            var oldElement = SelectedElement?.Id; var oldSheet = SelectedWorksheet?.Id;
            Elements.ReplaceWith(ReadElements());
            Worksheets.ReplaceWith(Structure["sheets"].Objects().Select(sheet => new WorksheetViewModel(sheet.Text("id"), sheet.Text("name"), sheet["cells"].Objects().Select(cell => new DocumentElementViewModel(cell.Text("address"), cell.Text("address"), cell.Text("formula").Length > 0 ? "=" + cell.Text("formula").TrimStart('=') : cell.Text("value"), sheet.Text("id"), cell.Copy())))));
            foreach (var row in Elements.Concat(Worksheets.SelectMany(sheet => sheet.Cells))) row.PropertyChanged += ElementChanged;
            SelectedElement = Elements.FirstOrDefault(item => item.Id == oldElement) ?? Elements.FirstOrDefault();
            SelectedWorksheet = Worksheets.FirstOrDefault(item => item.Id == oldSheet) ?? Worksheets.FirstOrDefault();
            _loaded = true; RefreshDirty(); Raise(nameof(Structure));
            // Publication can synchronously notify a subscriber that starts a
            // newer read. Include that completion in the same await contract.
            if (request != _snapshotRequest && generation == _draftGeneration) await _latestSnapshotLoad;
        }
        catch (OperationCanceledException error) { completion.TrySetCanceled(error.CancellationToken); }
        catch (Exception error) { completion.TrySetException(error); }
        finally { completion.TrySetResult(); }
    }
    private IEnumerable<DocumentElementViewModel> ReadElements()
    {
        if (Kind == "docs") return Structure["paragraphs"].Objects().Select((paragraph, index) => new DocumentElementViewModel(paragraph.Text("id"), $"{index + 1} · {paragraph.Text("styleId", "Paragraph")}", paragraph.Text("text"), data: paragraph.Copy())).ToArray();
        if (Kind == "slides") return Structure["slides"].Objects().SelectMany((slide, index) => slide["shapes"].Objects().Where(shape => shape.ContainsKey("text")).Select(shape => new DocumentElementViewModel(shape.Text("id"), $"{index + 1} · {shape.Text("id")}", shape.Text("text"), slide.Text("id"), shape.Copy()))).ToArray();
        if (Kind == "pdf") return Structure["pages"].Objects().Select(page => new DocumentElementViewModel(page.Text("number"), Text["page"] + " " + page.Text("number"), page.Text("text"), data: page.Copy())).ToArray();
        return [];
    }
    private void ElementChanged(object? sender, PropertyChangedEventArgs e) { if (e.PropertyName == nameof(DocumentElementViewModel.Text)) { _draftGeneration++; RefreshDirty(); } }
    private void RefreshDirty()
    {
        Raise(nameof(IsDirty)); Raise(nameof(HasLocalDraft)); Raise(nameof(HasStagedDrafts)); Raise(nameof(TabTitle)); Raise(nameof(DraftGeneration));
        Save?.Refresh(); SaveAs?.Refresh(); Apply?.Refresh(); Undo?.Refresh(); Redo?.Refresh(); ExecuteOperation?.Refresh(); OpenFileChat?.Refresh();
    }
    public async Task ApplyDraftsAsync()
    {
        if (!CanSave) throw new InvalidOperationException(Text["readOnly"]);
        await _mutation.WaitAsync();
        var generation = _draftGeneration;
        var content = Content;
        var rows = Elements.Where(item => item.IsChanged).Select(item => (Row: item, Text: item.Text)).ToArray();
        var sheets = Worksheets.Select(sheet => (Sheet: sheet, Cells: sheet.Cells.Where(item => item.IsChanged).Select(item => (Row: item, Text: item.Text)).ToArray())).Where(item => item.Cells.Length > 0).ToArray();
        _applying = true;
        try
        {
            var nativeBytes = _nativeDirty ? CaptureNativeDraft() : null;
            if (nativeBytes is not null)
            {
                await ExecuteCoreAsync("replace_document", new() { ["base64"] = Convert.ToBase64String(nativeBytes) });
                if (_draftGeneration == generation) { _nativeDirty = false; _nativeDraft = null; }
            }
            if (IsText && content != _savedContent)
            {
                await ExecuteCoreAsync("set_content", new() { ["content"] = content });
                _savedContent = content;
            }
            foreach (var item in rows)
            {
                var row = item.Row;
                if (Kind == "docs") await ExecuteCoreAsync("set_paragraph_text", new() { ["paragraphId"] = row.Id, ["text"] = item.Text });
                else if (Kind == "slides") await ExecuteCoreAsync("set_slide_text", new() { ["slideId"] = row.ParentId, ["shapeId"] = row.Id, ["text"] = item.Text });
                else throw new InvalidOperationException(Text["readOnly"]);
                row.AcceptApplied(item.Text);
            }
            foreach (var item in sheets)
            {
                var cells = new JsonArray(item.Cells.Select(cell => (JsonNode)(cell.Text.StartsWith('=') ? new JsonObject { ["address"] = cell.Row.Id, ["formula"] = cell.Text[1..] } : new JsonObject { ["address"] = cell.Row.Id, ["value"] = CellValue(cell.Text) })).ToArray());
                await ExecuteCoreAsync("set_cells", new() { ["sheetId"] = item.Sheet.Id, ["cells"] = cells });
                foreach (var cell in item.Cells) cell.Row.AcceptApplied(cell.Text);
            }
            foreach (var item in _pendingOperations.ToArray())
            {
                await ExecuteCoreAsync(item.Value.Operation, item.Value.Arguments);
                if (_pendingOperations.TryGetValue(item.Key, out var current) && ReferenceEquals(current.Arguments, item.Value.Arguments)) _pendingOperations.Remove(item.Key);
            }
        }
        finally { _applying = false; _mutation.Release(); RefreshDirty(); }
        if (_draftGeneration == generation) await LoadAsync(true, generation);
    }
    public async Task PrepareChatSnapshotAsync()
    {
        if (IsClosing) throw new InvalidOperationException(Text["documentChangedDuringClose"]);
        if (HasStagedDrafts) throw new InvalidOperationException(Text["applyStagedEdits"]);
        if (HasLocalDraft) await ApplyDraftsAsync();
        if (HasLocalDraft) throw new InvalidOperationException(Text["newerDraftRemains"]);
    }
    public async Task ExecuteAsync(string operation, JsonObject args, bool reload = true)
    {
        await _mutation.WaitAsync();
        var generation = _draftGeneration;
        var hadDraft = _nativeDirty || _pendingOperations.Count > 0 || Content != _savedContent || Elements.Any(item => item.IsChanged) || Worksheets.SelectMany(item => item.Cells).Any(item => item.IsChanged);
        try { await ExecuteCoreAsync(operation, args); }
        finally { _mutation.Release(); }
        if (reload && !hadDraft && generation == _draftGeneration) await LoadAsync(true, generation);
    }
    private async Task ExecuteCoreAsync(string operation, JsonObject args)
    {
        var result = await CallAsync("documents.execute", new() { ["id"] = Id, ["operation"] = operation, ["args"] = args.DeepClone(), ["expectedRevision"] = Revision });
        if (result?["document"] is JsonObject descriptor) UpdateDescriptor(descriptor, true);
    }
    private async Task ExecuteSelectedOperationAsync()
    {
        if (SelectedOperation is null) return;
        var args = JsonNode.Parse(OperationArguments) as JsonObject ?? throw new ArgumentException(Text["invalidOperationArguments"]);
        await ApplyDraftsAsync(); await ExecuteAsync(SelectedOperation.Name, args);
    }
    public async Task<bool> SaveAsync(bool saveAs = false)
    {
        if (!_loaded) await LoadAsync();
        if (HasStagedDrafts) throw new InvalidOperationException(Text["applyStagedEdits"]);
        string? target = null;
        if (saveAs || _requiresSaveAs || Path.Length == 0)
        {
            target = await Dialogs.SaveFileAsync(new(Text["saveAs"], _suggestedName));
            if (target is null) return false;
        }
        var overwrite = target is not null && File.Exists(target);
        if (overwrite && !await Dialogs.ConfirmAsync(Text["saveAs"], Text["replaceExistingFile"] + "\n" + target)) return false;
        if (HasStagedDrafts) throw new InvalidOperationException(Text["applyStagedEdits"]);
        if (HasLocalDraft) await ApplyDraftsAsync();
        if (HasLocalDraft) { Shell.Notice = Text["newerDraftRemains"]; return false; }
        await _mutation.WaitAsync();
        var generation = _draftGeneration;
        try
        {
            var result = await CallAsync(target is null ? "documents.save" : "documents.saveAs", new() { ["id"] = Id, ["path"] = target, ["overwrite"] = overwrite });
            if (result.Bool("cancelled") || !result.Bool("saved", true)) return false;
            if (result?["document"] is JsonObject descriptor) UpdateDescriptor(descriptor, true);
        }
        finally { _mutation.Release(); }
        await LoadAsync(true, generation);
        var safeToClose = generation == _draftGeneration && !HasLocalDraft && !_dirty;
        Shell.Notice = Text[safeToClose ? "saved" : "newerDraftRemains"]; return safeToClose;
    }
    public async Task<DocumentCloseDecision?> PrepareCloseDecisionAsync()
    {
        await _mutation.WaitAsync(); _mutation.Release();
        var revision = Revision; var generation = _draftGeneration;
        if (!IsDirty) return new(revision, generation, false);
        var result = await Dialogs.ConfirmSaveAsync(Title, Text["saveBeforeCloseHint"]);
        if (revision != Revision || generation != _draftGeneration) { Shell.Notice = Text["documentChangedDuringClose"]; return null; }
        if (result == SaveChangesDecision.Save) return await SaveAsync() ? new(Revision, _draftGeneration, false) : null;
        return result == SaveChangesDecision.Discard ? new(revision, generation, true) : null;
    }
    public async Task<bool> PrepareCloseAsync() => await PrepareCloseDecisionAsync() is not null;
    public bool MatchesCloseDecision(DocumentCloseDecision decision) => decision.Revision == Revision && decision.DraftGeneration == _draftGeneration;
    private async Task<bool> ConfirmDropLocalDraftAsync()
    {
        if (!HasLocalDraft) return true;
        var generation = _draftGeneration;
        if (!await Dialogs.ConfirmAsync(Title, Text["discardConfirm"])) return false;
        if (generation != _draftGeneration) return false;
        _editorDrafts.Clear(); _pendingOperations.Clear(); _nativeDirty = false; _nativeDraft = null; await LoadAsync(true, generation); return generation == _draftGeneration && !HasLocalDraft;
    }
    private async Task UndoRedoAsync(bool redo)
    {
        if (NativeHistoryAsync is not null && await NativeHistoryAsync(redo)) return;
        await _mutation.WaitAsync(); var generation = _draftGeneration;
        try
        {
            var hadDraft = HasLocalDraft;
            if (!await ConfirmDropLocalDraftAsync()) return;
            if (hadDraft) return;
            await CallAsync(redo ? "documents.redo" : "documents.undo", new() { ["id"] = Id });
        }
        finally { _mutation.Release(); }
        await LoadAsync(true, generation);
    }
    private static JsonNode? CellValue(string text)
    {
        if (text.StartsWith('\'')) return JsonValue.Create(text[1..]);
        if (bool.TryParse(text, out var boolean)) return JsonValue.Create(boolean);
        if (Regex.IsMatch(text, "^[+-]?(?:0|[1-9][0-9]*)(?:\\.[0-9]+)?(?:[eE][+-]?[0-9]+)?$", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1)) && double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) && double.IsFinite(number)) return JsonValue.Create(number);
        return JsonValue.Create(text);
    }
    public async Task<byte[]> ReadBytesAsync(CancellationToken cancellationToken = default)
    {
        var result = await CallAsync("documents.bytes", new() { ["id"] = Id }, cancellationToken);
        return Convert.FromBase64String(result.Text("base64"));
    }
    public Task<byte[]> ReadEditingBytesAsync(CancellationToken cancellationToken = default) => _nativeDirty ? Task.FromResult(CaptureNativeDraft()) : ReadBytesAsync(cancellationToken);
    public void RegisterNativeEditor(Func<byte[]> capture) { _captureNativeEditor = capture; }
    public void NativeEditorChanged()
    {
        if (IsClosing || !CanSave) return;
        _nativeDirty = true; _nativeDraft = null; _draftGeneration++; RefreshDirty();
    }
    public void PreserveNativeDraft(Func<byte[]> capture)
    {
        if (_captureNativeEditor != capture) return;
        if (_nativeDirty) _nativeDraft = capture();
        _captureNativeEditor = null;
    }
    private byte[] CaptureNativeDraft() => _captureNativeEditor?.Invoke() ?? _nativeDraft ?? throw new InvalidOperationException("The native editor draft is not available. Keep this document open and try again.");
    public void StageOperation(string key, string operation, JsonObject arguments)
    {
        if (!CanSave || IsClosing) return;
        if (_pendingOperations.TryGetValue(key, out var current) && current.Operation == operation && JsonNode.DeepEquals(current.Arguments, arguments)) return;
        _pendingOperations[key] = (operation, arguments.Copy()); _draftGeneration++; RefreshDirty();
    }
    public JsonObject? PendingOperation(string key) => _pendingOperations.TryGetValue(key, out var current) ? current.Arguments.Copy() : null;
    public void RemovePendingOperation(string key)
    {
        if (!_pendingOperations.Remove(key)) return;
        _draftGeneration++; RefreshDirty();
    }
    public AsyncCommand CreateEditCommand(Func<Task> operation) => Command(operation, () => CanSave && !IsClosing);
    public void ReportError(Exception error) => Shell.ShowError(error);
    public async Task ExportAsync(string format, byte[]? renderedBytes = null, string? sheetId = null, long? expectedRevision = null, long? expectedDraftGeneration = null, JsonObject? options = null)
    {
        if (renderedBytes is null && HasLocalDraft) await PrepareChatSnapshotAsync();
        var exportRevision = expectedRevision ?? Revision; var exportGeneration = expectedDraftGeneration ?? DraftGeneration;
        if (exportRevision != Revision || exportGeneration != DraftGeneration) throw new InvalidOperationException(Text["documentChangedDuringClose"]);
        var target = await Dialogs.SaveFileAsync(new(Text["saveAs"], System.IO.Path.GetFileNameWithoutExtension(Title) + "." + format, Filters: [new(format.ToUpperInvariant(), [format])]));
        if (target is null) return;
        var overwrite = File.Exists(target);
        if (overwrite && !await Dialogs.ConfirmAsync(Text["saveAs"], Text["replaceExistingFile"] + "\n" + target)) return;
        if (exportRevision != Revision || exportGeneration != DraftGeneration) throw new InvalidOperationException(Text["documentChangedDuringClose"]);
        var arguments = options?.Copy() ?? new JsonObject();
        arguments["id"] = Id; arguments["format"] = format; arguments["path"] = target; arguments["sheetId"] = sheetId;
        arguments["base64"] = renderedBytes is null ? null : Convert.ToBase64String(renderedBytes); arguments["overwrite"] = overwrite; arguments["expectedRevision"] = exportRevision;
        var result = await CallAsync("documents.export", arguments);
        var warnings = (result?["warnings"] as JsonArray)?.Select(value => value?.GetValue<string>()).Where(value => !string.IsNullOrWhiteSpace(value)).Distinct().Take(5).ToArray() ?? [];
        Shell.Notice = Text["saved"] + " · " + target + (warnings.Length == 0 ? "" : "\n" + string.Join("\n", warnings));
    }
    internal void SetClosing(bool value) => IsClosing = value;
    public string GetEditorDraft(string key) => _editorDrafts.GetValueOrDefault(key, "");
    public void SetEditorDraft(string key, string value)
    {
        if (GetEditorDraft(key) == value) return;
        if (value.Length == 0) _editorDrafts.Remove(key); else _editorDrafts[key] = value;
        _draftGeneration++; RefreshDirty();
    }
    public void ClearEditorDraft(string key) => SetEditorDraft(key, "");
    public void ClearEditorDraft(string key, string consumedValue) { if (GetEditorDraft(key) == consumedValue) ClearEditorDraft(key); }
    public void SetCellDraft(string sheetId, string address, string value)
    {
        var sheet = Worksheets.FirstOrDefault(item => item.Id == sheetId) ?? throw new KeyNotFoundException(Text["notFound"]);
        var cell = sheet.Cells.FirstOrDefault(item => item.Id.Equals(address, StringComparison.OrdinalIgnoreCase));
        if (cell is null)
        {
            cell = new(address.ToUpperInvariant(), address.ToUpperInvariant(), "", sheetId);
            cell.PropertyChanged += ElementChanged; sheet.Cells.Add(cell);
        }
        cell.Text = value; RefreshDirty();
    }
}
