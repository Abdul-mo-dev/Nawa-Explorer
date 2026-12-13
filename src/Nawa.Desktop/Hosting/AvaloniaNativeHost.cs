using System.Diagnostics;
using System.Text.Json.Nodes;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Nawa.Core.Contracts;
using Nawa.Presentation.Services;

namespace Nawa.Desktop.Hosting;

public sealed class AvaloniaDispatcher : IUiDispatcher
{
    public async Task InvokeAsync(Func<Task> action, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (Dispatcher.UIThread.CheckAccess()) await action();
        else await Dispatcher.UIThread.InvokeAsync(action);
    }
}

public sealed class AvaloniaNativeHost : IUserInteraction, INativeHost
{
    public Window? Owner { get; set; }
    public string Language { get; set; } = System.Globalization.CultureInfo.CurrentUICulture.TwoLetterISOLanguageName;
    public string? DefaultSaveDirectory { get; set; }
    public Func<string, JsonObject, CancellationToken, Task<JsonNode?>>? InvokeApplication { get; set; }
    public bool IsDesktop => true;
    private Window Window => (Application.Current?.ApplicationLifetime as Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime)?.Windows.FirstOrDefault(window => window.IsActive)
        ?? Owner ?? throw new InvalidOperationException("The application window is not ready.");

    public Task<bool> ConfirmAsync(string title, string message, CancellationToken cancellationToken = default)
        => OnUi(async () => await ChoiceAsync(title, message, [(Local("Cancel", "キャンセル", "إلغاء"), false), (Local("Continue", "続行", "متابعة"), true)], false, cancellationToken));
    public Task<SaveChangesDecision> ConfirmSaveAsync(string title, string message, CancellationToken cancellationToken = default)
        => OnUi(async () => await ChoiceAsync(title, message, [(Local("Cancel", "キャンセル", "إلغاء"), SaveChangesDecision.Cancel), (Local("Discard", "破棄", "تجاهل"), SaveChangesDecision.Discard), (Local("Save", "保存", "حفظ"), SaveChangesDecision.Save)], SaveChangesDecision.Cancel, cancellationToken));

    public Task<IReadOnlyList<string>> OpenFilesAsync(FileDialogRequest request, bool multiple = false, CancellationToken cancellationToken = default) => OnUi<IReadOnlyList<string>>(async () =>
    {
        cancellationToken.ThrowIfCancellationRequested();
        var options = new FilePickerOpenOptions { Title = request.Title, AllowMultiple = multiple, FileTypeFilter = Filters(request), SuggestedStartLocation = await Folder(string.IsNullOrWhiteSpace(request.InitialDirectory) ? DefaultSaveDirectory : request.InitialDirectory) };
        var files = await Window.StorageProvider.OpenFilePickerAsync(options); cancellationToken.ThrowIfCancellationRequested();
        return files.Select(file => file.TryGetLocalPath()).Where(path => path is not null).Cast<string>().ToArray();
    });

    public Task<string?> SaveFileAsync(FileDialogRequest request, CancellationToken cancellationToken = default) => OnUi(async () =>
    {
        cancellationToken.ThrowIfCancellationRequested();
        var extension = Path.GetExtension(request.SuggestedName)?.TrimStart('.');
        var file = await Window.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions { Title = request.Title, SuggestedFileName = request.SuggestedName, DefaultExtension = string.IsNullOrEmpty(extension) ? null : extension, SuggestedStartLocation = await Folder(string.IsNullOrWhiteSpace(request.InitialDirectory) ? DefaultSaveDirectory : request.InitialDirectory), FileTypeChoices = Filters(request), ShowOverwritePrompt = true });
        cancellationToken.ThrowIfCancellationRequested(); return file?.TryGetLocalPath();
    });

    public Task<string?> PickFolderAsync(string title, string? initialDirectory = null, CancellationToken cancellationToken = default) => OnUi(async () =>
    {
        cancellationToken.ThrowIfCancellationRequested();
        var folders = await Window.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = title, AllowMultiple = false, SuggestedStartLocation = await Folder(initialDirectory) });
        cancellationToken.ThrowIfCancellationRequested(); return folders.FirstOrDefault()?.TryGetLocalPath();
    });

    public Task CopyTextAsync(string text, CancellationToken cancellationToken = default) => OnUi(async () =>
    {
        cancellationToken.ThrowIfCancellationRequested();
        var clipboard = TopLevel.GetTopLevel(Window)?.Clipboard ?? throw new NotSupportedException("The system clipboard is unavailable.");
        await clipboard.SetTextAsync(text); return true;
    });

    public Task OpenExternalAsync(Uri uri, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!uri.IsAbsoluteUri || uri.Scheme is not ("http" or "https" or "mailto")) throw new ArgumentException("Only HTTP, HTTPS and mail links can open from application content.");
        using var process = Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true });
        if (process is null) throw new IOException("The system browser could not start.");
        return Task.CompletedTask;
    }

    public Task RevealAsync(string path, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested(); path = Path.GetFullPath(path);
        var folder = Directory.Exists(path) ? path : Path.GetDirectoryName(path)!;
        if (!Directory.Exists(folder)) throw new DirectoryNotFoundException(folder);
        using var process = Process.Start(new ProcessStartInfo(folder) { UseShellExecute = true });
        if (process is null) throw new IOException("The system file manager could not start.");
        return Task.CompletedTask;
    }

    public Task OpenMediaAsync(string path, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested(); path = Path.GetFullPath(path);
        if (!File.Exists(path)) throw new FileNotFoundException("The selected media file does not exist.", path);
        var extension = Path.GetExtension(path).ToLowerInvariant();
        if (extension is not (".mp3" or ".wav" or ".flac" or ".ogg" or ".m4a" or ".aac" or ".wma" or ".opus" or ".mp4" or ".m4v" or ".mov" or ".mkv" or ".webm" or ".avi" or ".wmv" or ".mpeg" or ".mpg"))
            throw new ArgumentException("Only audio and video files can open through this action.");
        using var process = Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
        if (process is null) throw new IOException("The system media player could not start.");
        return Task.CompletedTask;
    }

    public async Task<JsonNode?> InvokeAsync(string operation, JsonObject args, CancellationToken ct = default)
    {
        switch (operation)
        {
            case "dialog.open":
                if ((args["properties"] as JsonArray)?.Any(value => value?.GetValue<string>() == "openDirectory") == true)
                {
                    var folder = await PickFolderAsync(args.Text("title") ?? "Choose folder", args.Text("defaultPath"), ct);
                    return new JsonObject { ["canceled"] = folder is null, ["filePaths"] = folder is null ? new JsonArray() : new JsonArray(folder) };
                }
                var files = await OpenFilesAsync(new(args.Text("title") ?? Local("Open file", "ファイルを開く", "فتح ملف"), InitialDirectory: args.Text("defaultPath"), Filters: ParseFilters(args)), (args["properties"] as JsonArray)?.Any(value => value?.GetValue<string>() == "multiSelections") == true, ct);
                return new JsonObject { ["canceled"] = files.Count == 0, ["filePaths"] = new JsonArray(files.Select(path => (JsonNode?)JsonValue.Create(path)).ToArray()) };
            case "dialog.save":
                var defaultPath = args.Text("defaultPath") ?? args.Text("path") ?? "document";
                var path = await SaveFileAsync(new(args.Text("title") ?? Local("Save file", "ファイルを保存", "حفظ الملف"), Path.GetFileName(defaultPath), Path.IsPathRooted(defaultPath) ? Path.GetDirectoryName(defaultPath) : null, ParseFilters(args)), ct);
                return new JsonObject { ["canceled"] = path is null, ["filePath"] = path };
            case "shell.openExternal": await OpenExternalAsync(new Uri(args.Required("url")), ct); return JsonValue.Create(true);
            case "shell.reveal": await RevealAsync(args.Required("path"), ct); return JsonValue.Create(true);
            case "clipboard.write": await CopyTextAsync(args.Text("text") ?? "", ct); return JsonValue.Create(true);
            case "document.print":
                var encoded = args.Required("base64"); if (encoded.Length > 90_000_000) throw new InvalidDataException("The print snapshot exceeds 64 MB.");
                if (args.Text("mime") != "application/pdf") throw new ArgumentException("Native printing requires a rendered PDF snapshot.");
                var receipt = await OnUi(() => Printing.NativePrintService.PrintPdfAsync(Window, Convert.FromBase64String(encoded), Path.GetFileName(args.Text("path") ?? "Nawa"), Language, ct));
                return new JsonObject { ["submitted"] = receipt.Submitted, ["cancelled"] = receipt.Cancelled, ["jobId"] = receipt.JobId, ["pages"] = receipt.Pages };
            default: throw new NotSupportedException("Unknown native operation: " + operation);
        }
    }

    public Task<string?> RequestVaultPasswordAsync(bool existing, string? error = null) => OnUi(async () =>
    {
        var password = new TextBox { PasswordChar = '●', PlaceholderText = existing ? Local("Vault password", "保管庫のパスワード", "كلمة مرور الخزنة") : Local("At least 12 characters", "12文字以上", "12 حرفًا على الأقل"), MinWidth = 300 };
        var description = new TextBlock { Text = existing ? Local("Unlock this profile’s saved model and account credentials.", "このプロファイルに保存されたモデルとアカウントの認証情報を解除します。", "افتح بيانات اعتماد النماذج والحسابات المحفوظة في هذا الملف الشخصي.") : Local("Create a password to encrypt saved model and account credentials on this computer.", "このコンピューターに保存する認証情報を暗号化するためのパスワードを作成します。", "أنشئ كلمة مرور لتشفير بيانات اعتماد النماذج والحسابات على هذا الجهاز."), TextWrapping = TextWrapping.Wrap };
        var confirm = new Button { Content = existing ? Local("Unlock", "ロック解除", "فتح") : Local("Create vault", "保管庫を作成", "إنشاء خزنة"), HorizontalAlignment = HorizontalAlignment.Right, IsDefault = true };
        var panel = new StackPanel { Margin = new(24), Spacing = 16, Children = { description, password } };
        if (!string.IsNullOrEmpty(error)) panel.Children.Add(new TextBlock { Text = error, Foreground = Brushes.IndianRed, TextWrapping = TextWrapping.Wrap });
        panel.Children.Add(confirm);
        var dialog = new Window { Title = Local("Nawa · Credential vault", "Nawa · 認証情報の保管庫", "نواة · خزنة بيانات الاعتماد"), FlowDirection = Language == "ar" ? FlowDirection.RightToLeft : FlowDirection.LeftToRight, Width = 440, SizeToContent = SizeToContent.Height, CanResize = false, Content = panel, WindowStartupLocation = WindowStartupLocation.CenterOwner };
        confirm.Click += (_, _) => dialog.Close(password.Text);
        return await dialog.ShowDialog<string?>(Window);
    });

    private async Task<T> ChoiceAsync<T>(string title, string message, (string Label, T Value)[] choices, T cancel, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var panel = new StackPanel { Margin = new(24), Spacing = 20 };
        panel.Children.Add(new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap, MaxWidth = 500 });
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right }; panel.Children.Add(buttons);
        var dialog = new Window { Title = title, Width = 560, SizeToContent = SizeToContent.Height, CanResize = false, FlowDirection = Language == "ar" ? FlowDirection.RightToLeft : FlowDirection.LeftToRight, WindowStartupLocation = WindowStartupLocation.CenterOwner, Content = panel };
        foreach (var (label, value) in choices) { var button = new Button { Content = label, MinWidth = 85 }; button.Click += (_, _) => dialog.Close(value); buttons.Children.Add(button); }
        using var registration = ct.Register(() => Dispatcher.UIThread.Post(() => dialog.Close(cancel)));
        var result = await dialog.ShowDialog<T>(Window); ct.ThrowIfCancellationRequested(); return result;
    }
    private Task<IStorageFolder?> Folder(string? directory)
    {
        if (!string.IsNullOrWhiteSpace(directory) && File.Exists(directory)) directory = Path.GetDirectoryName(directory);
        return string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory) ? Task.FromResult<IStorageFolder?>(null) : Window.StorageProvider.TryGetFolderFromPathAsync(directory);
    }
    private string Local(string en, string ja, string ar) => Language switch { "ja" => ja, "ar" => ar, _ => en };
    private static IReadOnlyList<FileTypeFilter>? ParseFilters(JsonObject args) => (args["filters"] as JsonArray)?.OfType<JsonObject>().Select(value => new FileTypeFilter(value.Text("name") ?? "Files", (value["extensions"] as JsonArray)?.Select(extension => extension?.GetValue<string>() ?? "*").ToArray() ?? ["*"])).ToArray();
    private static IReadOnlyList<FilePickerFileType>? Filters(FileDialogRequest request) => request.Filters?.Select(filter => new FilePickerFileType(filter.Name) { Patterns = filter.Extensions.Select(ext => ext == "*" ? "*" : "*." + ext.TrimStart('.', '*')).ToArray() }).ToArray();
    private static async Task<T> OnUi<T>(Func<Task<T>> action) => Dispatcher.UIThread.CheckAccess() ? await action() : await Dispatcher.UIThread.InvokeAsync(action);
}
