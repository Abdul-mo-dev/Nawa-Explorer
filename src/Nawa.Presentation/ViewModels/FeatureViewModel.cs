using System.Text.Json.Nodes;
using Nawa.Presentation.Infrastructure;
using Nawa.Presentation.Localization;
using Nawa.Presentation.Services;

namespace Nawa.Presentation.ViewModels;

public abstract class FeatureViewModel(ShellViewModel shell) : ObservableObject
{
    protected ShellViewModel Shell { get; } = shell;
    public UiText Text => Shell.Text;
    protected IUserInteraction Dialogs => Shell.Interaction;
    protected Task<JsonNode?> CallAsync(string method, JsonObject? args = null, CancellationToken cancellationToken = default) => Shell.Api.InvokeAsync(method, args, cancellationToken);
    protected AsyncCommand Command(Func<Task> execute, Func<bool>? canExecute = null) => new(execute, canExecute, Shell.ShowError);
    protected AsyncCommand Command(Func<object?, CancellationToken, Task> execute, Predicate<object?>? canExecute = null) => new(execute, canExecute, Shell.ShowError);
}
