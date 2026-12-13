using System.Runtime.ExceptionServices;
using Nawa.Presentation.Infrastructure;
using Nawa.Presentation.Localization;
using Nawa.Presentation.Models;

namespace Nawa.Presentation.ViewModels;

public sealed partial class FilesViewModel
{
    private sealed record TransferClipboard(FileItem Entry, bool Move);
    private TransferClipboard? _transferClipboard;
    private bool _transfersInitialized;
    private string _transferStatusKey = "", _transferStatusName = "";

    public AsyncCommand CopySelection { get; private set; } = null!;
    public AsyncCommand CutSelection { get; private set; } = null!;
    public AsyncCommand PasteSelection { get; private set; } = null!;
    public string TransferStatus => _transferStatusKey.Length == 0 ? "" : ExplorerCopy.Format(Text, _transferStatusKey, _transferStatusName);
    public string TransferSourcePath => _transferClipboard?.Entry.Path ?? "";
    public bool IsCutTransfer => _transferClipboard?.Move == true;

    /// <summary>The clipboard is shared by Nawa's file locations in this window.</summary>
    public void InitializeTransfers()
    {
        if (_transfersInitialized) return;
        _transfersInitialized = true;
        CopySelection = Command(() => CaptureTransferAsync(false), () => CanCaptureTransfer(false));
        CutSelection = Command(() => CaptureTransferAsync(true), () => CanCaptureTransfer(true));
        PasteSelection = Command(async (_, ct) => await PasteTransferAsync(ct), _ => !_isMutatingFiles && _transferClipboard is not null && IsFileLocation && Directory.Exists(CurrentDirectoryPath));
        PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(SelectedEntry) or nameof(CurrentPath) or nameof(Collection) or nameof(IsFileLocation) or nameof(CanMutateSelected)) RefreshTransfers();
        };
        Workspaces.CollectionChanged += (_, _) => RefreshTransfers();
        Text.Changed += () => Raise(nameof(TransferStatus));
    }

    private bool CanCaptureTransfer(bool move)
    {
        if (_isMutatingFiles || SelectedEntry is not { } entry || IsFileSystemRoot(entry.Path)) return false;
        return !move || !ContainsRegisteredWorkspace(entry.Path);
    }

    private Task CaptureTransferAsync(bool move)
    {
        if (!CanCaptureTransfer(move) || SelectedEntry is not { } entry) return Task.CompletedTask;
        if (!File.Exists(entry.Path) && !Directory.Exists(entry.Path)) throw new IOException(ExplorerCopy.Get(Text, "sourceUnavailable"));
        _transferClipboard = new(entry, move);
        SetTransferStatus(move ? "clipboardCut" : "clipboardCopy", entry.Name);
        Raise(nameof(TransferSourcePath)); Raise(nameof(IsCutTransfer)); RefreshTransfers();
        return Task.CompletedTask;
    }

    private async Task PasteTransferAsync(CancellationToken ct)
    {
        if (_transferClipboard is not { } clipboard) return;
        var entry = clipboard.Entry;
        var directory = CurrentDirectoryPath;
        if (!IsFileLocation || !Directory.Exists(directory)) throw new IOException(ExplorerCopy.Get(Text, "folderPasteRequired"));
        if (!File.Exists(entry.Path) && !Directory.Exists(entry.Path)) throw new IOException(ExplorerCopy.Get(Text, "sourceUnavailable"));
        if (clipboard.Move && ContainsRegisteredWorkspace(entry.Path)) throw new IOException(ExplorerCopy.Get(Text, "protectedWorkspaceMove"));
        var destination = System.IO.Path.Combine(directory, System.IO.Path.GetFileName(System.IO.Path.TrimEndingDirectorySeparator(entry.Path)));
        if (PathComparer.Equals(destination, entry.Path) || entry.IsDirectory && IsWithin(directory, entry.Path)) throw new IOException(ExplorerCopy.Get(Text, "invalidTransferLocation"));
        if (File.Exists(destination) || Directory.Exists(destination)) throw new IOException(ExplorerCopy.Get(Text, "noTransferOverwrite"));

        Exception? failure = null;
        _isMutatingFiles = true; RefreshMutationCommands(); RefreshTransfers();
        try
        {
            ct.ThrowIfCancellationRequested();
            if (clipboard.Move)
            {
                if (!await CloseAffectedDocumentsAsync(entry.Path)) return;
                if (ContainsRegisteredWorkspace(entry.Path)) throw new IOException(ExplorerCopy.Get(Text, "protectedWorkspaceMove"));
            }
            await _treeRefresh.WaitAsync(ct);
            try
            {
                var result = await CallAsync(clipboard.Move ? "files.move" : "files.copy", new() { ["path"] = entry.Path, ["destinationDirectory"] = directory }, ct);
                var target = result.Text("path");
                if (clipboard.Move && entry.IsDirectory && IsWithin(CurrentPath, entry.Path)) CurrentPath = Relocate(CurrentPath, entry.Path, target);
                ClearTreeSelection();
                if (PathComparer.Equals(CurrentDirectoryPath, directory))
                    SelectedEntry = entry with { Path = target, Name = System.IO.Path.GetFileName(target), Starred = false };
                if (clipboard.Move) _transferClipboard = null;
                SetTransferStatus(clipboard.Move ? "movedItem" : "copiedItem", entry.Name);
                Raise(nameof(TransferSourcePath)); Raise(nameof(IsCutTransfer));
            }
            finally { _treeRefresh.Release(); }
        }
        catch (Exception error) { failure = error; }
        finally { _isMutatingFiles = false; RefreshMutationCommands(); RefreshTransfers(); }

        // Refresh even after a failed cross-volume source removal, so a fully
        // published copy never stays invisible behind an operation error.
        try { await RefreshTreeAsync(true); await LoadAsync(); }
        catch when (failure is not null) { }
        if (failure is not null) ExceptionDispatchInfo.Capture(failure).Throw();
    }

    private bool ContainsRegisteredWorkspace(string path) => Workspaces.Any(root => IsWithin(root.Path, path));
    private static bool IsFileSystemRoot(string path)
    {
        try { return PathComparer.Equals(System.IO.Path.TrimEndingDirectorySeparator(System.IO.Path.GetFullPath(path)), System.IO.Path.TrimEndingDirectorySeparator(System.IO.Path.GetPathRoot(path) ?? "")); }
        catch (ArgumentException) { return true; }
    }
    private void SetTransferStatus(string key, string name) { _transferStatusKey = key; _transferStatusName = name; Raise(nameof(TransferStatus)); }
    private void RefreshTransfers() { CopySelection?.Refresh(); CutSelection?.Refresh(); PasteSelection?.Refresh(); }
}
