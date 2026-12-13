using System.Windows.Input;

namespace Nawa.Presentation.Infrastructure;

/// <summary>A single-flight native command. Exceptions are surfaced through the owning viewmodel.</summary>
public sealed class AsyncCommand : ObservableObject, ICommand
{
    private readonly Func<object?, CancellationToken, Task> _execute;
    private readonly Predicate<object?>? _canExecute;
    private readonly Action<Exception>? _onError;
    private CancellationTokenSource? _cancellation;
    private bool _running;

    public AsyncCommand(Func<Task> execute, Func<bool>? canExecute = null, Action<Exception>? onError = null)
        : this((_, _) => execute(), canExecute is null ? null : _ => canExecute(), onError) { }

    public AsyncCommand(Func<object?, CancellationToken, Task> execute, Predicate<object?>? canExecute = null, Action<Exception>? onError = null)
    { _execute = execute; _canExecute = canExecute; _onError = onError; }

    public bool IsRunning { get => _running; private set { if (Set(ref _running, value)) Refresh(); } }
    public event EventHandler? CanExecuteChanged;
    public bool CanExecute(object? parameter) => !IsRunning && (_canExecute?.Invoke(parameter) ?? true);
    public async void Execute(object? parameter) => await ExecuteAsync(parameter);
    public async Task ExecuteAsync(object? parameter = null, CancellationToken cancellationToken = default)
    {
        if (!CanExecute(parameter)) return;
        _cancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        IsRunning = true;
        try { await _execute(parameter, _cancellation.Token); }
        catch (OperationCanceledException) when (_cancellation.IsCancellationRequested) { }
        catch (Exception exception) { if (_onError is null) throw; _onError(exception); }
        finally { IsRunning = false; _cancellation.Dispose(); _cancellation = null; }
    }
    public void Cancel() => _cancellation?.Cancel();
    public void Refresh() => CanExecuteChanged?.Invoke(this, EventArgs.Empty);
}

public sealed class RelayCommand(Action<object?> execute, Predicate<object?>? canExecute = null) : ICommand
{
    public RelayCommand(Action execute, Func<bool>? canExecute = null) : this(_ => execute(), canExecute is null ? null : _ => canExecute()) { }
    public event EventHandler? CanExecuteChanged;
    public bool CanExecute(object? parameter) => canExecute?.Invoke(parameter) ?? true;
    public void Execute(object? parameter) { if (CanExecute(parameter)) execute(parameter); }
    public void Refresh() => CanExecuteChanged?.Invoke(this, EventArgs.Empty);
}
