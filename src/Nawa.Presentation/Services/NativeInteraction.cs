namespace Nawa.Presentation.Services;

public enum SaveChangesDecision { Cancel, Save, Discard }
public sealed record FileTypeFilter(string Name, IReadOnlyList<string> Extensions);
public sealed record FileDialogRequest(string Title, string? SuggestedName = null, string? InitialDirectory = null, IReadOnlyList<FileTypeFilter>? Filters = null);

/// <summary>Implemented by the native application. No browser or local web server is involved.</summary>
public interface IUserInteraction
{
    Task<bool> ConfirmAsync(string title, string message, CancellationToken cancellationToken = default);
    Task<SaveChangesDecision> ConfirmSaveAsync(string title, string message, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<string>> OpenFilesAsync(FileDialogRequest request, bool multiple = false, CancellationToken cancellationToken = default);
    Task<string?> SaveFileAsync(FileDialogRequest request, CancellationToken cancellationToken = default);
    Task<string?> PickFolderAsync(string title, string? initialDirectory = null, CancellationToken cancellationToken = default);
    Task CopyTextAsync(string text, CancellationToken cancellationToken = default);
    Task OpenExternalAsync(Uri uri, CancellationToken cancellationToken = default);
    Task OpenMediaAsync(string path, CancellationToken cancellationToken = default) => RevealAsync(path, cancellationToken);
    Task RevealAsync(string path, CancellationToken cancellationToken = default);
}

public interface IUiDispatcher
{
    Task InvokeAsync(Func<Task> action, CancellationToken cancellationToken = default);
}

/// <summary>Suitable for desktop frameworks that install a synchronization context, and headless tests.</summary>
public sealed class SynchronizationContextDispatcher(SynchronizationContext? context = null) : IUiDispatcher
{
    private readonly SynchronizationContext? _context = context ?? SynchronizationContext.Current;
    public Task InvokeAsync(Func<Task> action, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (_context is null || SynchronizationContext.Current == _context) return action();
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _context.Post(async _ =>
        {
            try { cancellationToken.ThrowIfCancellationRequested(); await action(); completion.TrySetResult(); }
            catch (OperationCanceledException) { completion.TrySetCanceled(cancellationToken); }
            catch (Exception error) { completion.TrySetException(error); }
        }, null);
        return completion.Task;
    }
}
