using Nawa.Presentation.Infrastructure;

namespace Nawa.Presentation.ViewModels;

public sealed partial class DocumentTabViewModel
{
    private bool? autoSaveOverride;
    private bool autoSaving, autoSaveBlocked;
    private long autoSaveRevision = -1, autoSaveGeneration = -1;
    private DateTimeOffset autoSaveChanged;
    private string autoSaveStatus = "";
    public bool AutoSaveEnabled => autoSaveOverride ?? Shell.Preferences.Bool("editorAutoSave." + Kind, Shell.Preferences.Bool("autoSave"));
    public string AutoSaveStatus { get => autoSaveStatus; private set => Set(ref autoSaveStatus, value); }
    public async Task SetAutoSaveEnabledAsync(bool enabled)
    {
        autoSaveOverride = enabled; autoSaveBlocked = false; AutoSaveStatus = ""; Raise(nameof(AutoSaveEnabled));
        await Shell.UpdatePreferencesAsync(new() { ["editorAutoSave." + Kind] = enabled });
    }
    /// <summary>Uses the normal save/revision path after an idle interval, with no Save As dialogs.</summary>
    public async Task<bool> AutoSaveIfDueAsync(DateTimeOffset now, CancellationToken cancellationToken = default)
    {
        if (autoSaveRevision != Revision || autoSaveGeneration != DraftGeneration)
        { autoSaveRevision = Revision; autoSaveGeneration = DraftGeneration; autoSaveChanged = now; return false; }
        if (!AutoSaveEnabled || autoSaving || autoSaveBlocked || !_loaded || IsClosing || !CanSave || !IsDirty || _applying || _mutation.CurrentCount == 0) return false;
        if (Path.Length == 0 || _requiresSaveAs || HasStagedDrafts) return false;
        var interval = Math.Clamp(Shell.Preferences.Int("autoSaveIntervalSeconds", 60), 2, 3600);
        if (now - autoSaveChanged < TimeSpan.FromSeconds(interval)) return false;
        cancellationToken.ThrowIfCancellationRequested(); autoSaving = true;
        try
        {
            var saved = await SaveAsync();
            if (saved) AutoSaveStatus = Text.Language switch { "ja" => "自動保存しました", "ar" => "حُفظ تلقائياً", _ => "Saved automatically" };
            autoSaveChanged = now; return saved;
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            autoSaveBlocked = true; AutoSaveStatus = error.Message; ReportError(error); return false;
        }
        finally { autoSaving = false; }
    }
}

public sealed partial class ShellViewModel
{
    private Task? autoSavePump;
    private async Task AutoSaveLoopAsync(CancellationToken cancellationToken)
    {
        try
        {
            using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
            while (await timer.WaitForNextTickAsync(cancellationToken))
                await _dispatcher.InvokeAsync(async () =>
                {
                    foreach (var document in Documents.Take(100).ToArray())
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        await document.AutoSaveIfDueAsync(DateTimeOffset.UtcNow, cancellationToken);
                    }
                }, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
    }
}
