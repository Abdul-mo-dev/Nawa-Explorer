using System.Text.Json.Nodes;
using Nawa.Presentation.Infrastructure;

namespace Nawa.Presentation.ViewModels;

public sealed partial class ShellViewModel
{
    private DocumentRecoveryViewModel? _recovery;
    private Task? _recoveryPump;
    private CancellationTokenSource? _recoveryCancellation;
    private readonly SemaphoreSlim _recoveryCapture = new(1, 1);
    private bool _recoveryEnabled;
    private string _recoveryStatus = "";
    public DocumentRecoveryViewModel Recovery => _recovery ??= new(this);
    public string RecoveryStatus { get => _recoveryStatus; private set => Set(ref _recoveryStatus, value); }
    public event Func<DocumentRecoveryViewModel, Task>? RecoveryRequested;
    public async Task StartRecoveryAsync(bool showReview = true, CancellationToken ct = default)
    {
        if (_recoveryPump is not null) return;
        await Recovery.RefreshAsync(ct); _recoveryEnabled = Recovery.Enabled; if (!_recoveryEnabled) return;
        if (showReview && Recovery.Entries.Any(item => !item.IsOpen)) await ReviewRecoveryAsync();
        _recoveryCancellation = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token); _recoveryPump = RecoveryLoopAsync(_recoveryCancellation.Token);
    }
    public async Task ReviewRecoveryAsync()
    {
        await Recovery.RefreshAsync(); if (RecoveryRequested is { } show) await show(Recovery);
    }
    private async Task RecoveryLoopAsync(CancellationToken ct)
    {
        try
        {
            using var timer = new PeriodicTimer(TimeSpan.FromSeconds(30));
            while (await timer.WaitForNextTickAsync(ct)) await _dispatcher.InvokeAsync(() => CheckpointDocumentsAsync(ct), ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
    }
    public async Task CheckpointDocumentsAsync(CancellationToken ct = default)
    {
        if (!_recoveryEnabled || !await _recoveryCapture.WaitAsync(0, ct)) return;
        try
        {
            var errors = new List<string>(); var saved = 0;
            foreach (var document in Documents.Where(document => document.CanSave && !document.IsClosing).Take(100).ToArray())
            {
                ct.ThrowIfCancellationRequested();
                try { if (await document.CheckpointRecoveryAsync(ct)) saved++; }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
                catch (Exception error) { errors.Add(document.Title + ": " + error.Message); }
            }
            RecoveryStatus = errors.Count > 0 ? Text["recoveryCheckpointFailed"] + " " + string.Join(" · ", errors.Take(3)) : saved > 0 ? Text.Format("recoveryCheckpointSaved", DateTimeOffset.Now.ToString("t")) : RecoveryStatus;
            Recovery.CheckpointStatus = RecoveryStatus;
        }
        finally { _recoveryCapture.Release(); }
    }
    internal async Task RestoreRecoveryAsync(RecoveryEntryViewModel entry)
    {
        var restored = await Api.InvokeAsync("documents.recovery.restore", new() { ["recoveryId"] = entry.Id, ["generation"] = entry.Generation });
        await RefreshDocumentsAsync(); var id = restored?["document"].Text("id"); var document = Documents.FirstOrDefault(item => item.Id == id) ?? throw new InvalidOperationException(Text["notFound"]);
        await document.LoadAsync(); document.RestoreEditorState(restored?["editorState"].Object() ?? new(), restored.Long("draftGeneration")); SelectedDocument = document;
    }
    private async Task<bool> ClearRecoveryForShutdownAsync(IReadOnlyList<(DocumentTabViewModel Document, DocumentCloseDecision Decision)> decisions)
    {
        if (!_recoveryEnabled || decisions.Count == 0) return true; await _recoveryCapture.WaitAsync();
        try
        {
            if (decisions.Any(item => !item.Document.MatchesCloseDecision(item.Decision))) return false;
            await Api.InvokeAsync("documents.recovery.clearForClose", new() { ["documents"] = new JsonArray(decisions.Select(item => (JsonNode)new JsonObject { ["id"] = item.Document.Id, ["expectedRevision"] = item.Decision.Revision, ["discard"] = item.Decision.Discard }).ToArray()) });
            var stillReviewed = decisions.All(item => item.Document.MatchesCloseDecision(item.Decision));
            if (stillReviewed) _recoveryEnabled = false;
            return stillReviewed;
        }
        finally { _recoveryCapture.Release(); }
    }
    private async Task StopRecoveryAsync()
    {
        if (_recoveryCancellation is null) return; await _recoveryCancellation.CancelAsync(); if (_recoveryPump is not null) await _recoveryPump; _recoveryCancellation.Dispose(); _recoveryCancellation = null;
    }
}
