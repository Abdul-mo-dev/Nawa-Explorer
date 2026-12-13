using System.ComponentModel;
using System.Text.Json.Nodes;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.Styling;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Themes.Fluent;
using Nawa.Core;
using Nawa.Core.Contracts;
using Nawa.Desktop.Hosting;
using Nawa.Desktop.Views;
using Nawa.Documents;
using Nawa.Licensing;
using Nawa.Platform;
using Nawa.Presentation.ViewModels;

namespace Nawa.Desktop;

public sealed class App : Application
{
    private NawaApplication? runtime;
    private ProtectedSecretStore? secrets;
    private ShellViewModel? shell;
    private SettingsWindow? settingsWindow;
    private FileStream? profileLock;
    private bool closeAllowed, closePending, settingsCloseAllowed, settingsClosePending;
    private readonly AvaloniaNativeHost native = new();

    public override void Initialize()
    {
        Styles.Add(new FluentTheme());
        Styles.Add(new StyleInclude(new Uri("avares://MarkView.Avalonia/")) { Source = new Uri("avares://MarkView.Avalonia/Themes/MarkdownTheme.axaml") });
        Styles.Add(new StyleInclude(new Uri("avares://Nawa/")) { Source = new Uri("avares://Nawa/Themes/NawaTheme.axaml") });
        var icon = new WindowIcon(Avalonia.Platform.AssetLoader.Open(new Uri("avares://Nawa/Assets/Nawa.ico")));
        Styles.Add(new Style(selector => selector.OfType<Window>()) { Setters = { new Setter(Window.IconProperty, icon) } });
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            desktop.ShutdownMode = ShutdownMode.OnMainWindowClose;
            desktop.Exit += (_, _) => { profileLock?.Dispose(); secrets?.Dispose(); };
            var startup = new Window { Title = "Nawa", Width = 520, Height = 240, WindowStartupLocation = WindowStartupLocation.CenterScreen, Content = StartupContent() };
            desktop.MainWindow = startup; native.Owner = startup;
            startup.Opened += async (_, _) => await StartAsync(desktop, startup);
        }
        base.OnFrameworkInitializationCompleted();
    }

    private async Task StartAsync(IClassicDesktopStyleApplicationLifetime desktop, Window startup)
    {
        try
        {
            var directory = Path.GetFullPath(Environment.GetEnvironmentVariable("NAWA_DATA_DIR") ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "NawaStandalone"));
            Directory.CreateDirectory(directory);
            try { profileLock = new FileStream(Path.Combine(directory, "instance.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
            catch (IOException error) { throw new IOException(L("This Nawa profile is already open or cannot be locked. Close the other instance before opening it again.", "この Nawa プロファイルは使用中か、ロックできません。別のウィンドウを閉じてから開いてください。", "ملف نواة هذا مفتوح بالفعل أو يتعذر قفله. أغلق النسخة الأخرى قبل فتحه مجددًا."), error); }
            var settingsPath = Path.Combine(directory, "settings.json");
            if (File.Exists(settingsPath))
            {
                try { var language = JsonNode.Parse(await File.ReadAllTextAsync(settingsPath))?["language"]?.GetValue<string>(); if (language is "en" or "ja" or "ar") native.Language = language; }
                catch (Exception error) when (error is System.Text.Json.JsonException or InvalidOperationException) { /* Core reports corrupt settings without changing the file. */ }
            }
            startup.FlowDirection = native.Language == "ar" ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
            startup.Content = StartupContent();
            if (!await ApproveAsync(startup)) { desktop.Shutdown(1); return; }
            if (ProtectedSecretStore.NeedsPassphrase)
            {
                string? error = null;
                while (secrets is null)
                {
                    var password = await native.RequestVaultPasswordAsync(ProtectedSecretStore.HasVault(directory), error);
                    if (password is null) { desktop.Shutdown(); return; }
                    try { secrets = await ProtectedSecretStore.OpenAsync(directory, password); }
                    catch (Exception ex) when (ex is System.Security.Cryptography.CryptographicException or ArgumentException) { error = ex.Message; }
                }
            }
            else secrets = await ProtectedSecretStore.OpenAsync(directory);
            var environment = new NawaEnvironment(directory, AppContext.BaseDirectory, Path.Combine(AppContext.BaseDirectory, "Content"));
            runtime = await NawaApplication.CreateAsync(environment, native, secrets, context => new DocumentModule(context.NativeHost, context.Events, context.Workspace.RecordRecentAsync, Path.Combine(context.Environment.DataDirectory, "recovery")));
            native.InvokeApplication = (method, input, ct) => runtime.InvokeAsync(method, input, ct);
            shell = new(runtime, native, new AvaloniaDispatcher());
            await shell.InitializeAsync();
            var window = new MainWindow(shell); native.Owner = window; desktop.MainWindow = window;
            shell.SettingsRequested += OpenSettings;
            shell.RecoveryRequested += model => new RecoveryWindow(model).ShowDialog(window);
            shell.PropertyChanged += AppearanceChanged;
            ApplyAppearance();
            window.Closing += async (_, e) =>
            {
                if (closeAllowed) return;
                e.Cancel = true;
                if (closePending) return;
                closePending = true;
                window.IsEnabled = false;
                if (settingsWindow is not null) settingsWindow.IsEnabled = false;
                try
                {
                    if (!await shell.CanCloseAsync()) return;
                    await shell.DisposeAsync();
                    await runtime.DisposeAsync();
                    secrets.Dispose();
                    profileLock?.Dispose(); profileLock = null;
                    settingsCloseAllowed = closeAllowed = true;
                    settingsWindow?.Close();
                    window.Close();
                }
                catch (Exception error) { shell.ShowError(error); }
                finally { closePending = false; if (!closeAllowed) { window.IsEnabled = true; if (settingsWindow is not null) settingsWindow.IsEnabled = true; } }
            };
            window.Show(); startup.Close();
            await shell.StartRecoveryAsync();
            foreach (var path in desktop.Args ?? []) if (File.Exists(path)) await shell.OpenDocumentAsync(Path.GetFullPath(path));
        }
        catch (Exception error)
        {
            if (runtime is not null) { try { await runtime.DisposeAsync(); } catch { } }
            secrets?.Dispose();
            profileLock?.Dispose(); profileLock = null;
            startup.Title = L("Nawa could not start", "Nawa を起動できませんでした", "تعذّر بدء نواة");
            startup.Content = new StackPanel { Margin = new(24), Spacing = 16, Children = { new TextBlock { Text = startup.Title, FontSize = 22, FontWeight = FontWeight.SemiBold }, new TextBlock { Text = error.Message, TextWrapping = TextWrapping.Wrap } } };
        }
    }

    private string L(string en, string ja, string ar) => native.Language switch { "ja" => ja, "ar" => ar, _ => en };
    private Control StartupContent() => new StackPanel { Margin = new(32), Spacing = 14, Children = { new TextBlock { Text = "Nawa", FontSize = 32, FontWeight = FontWeight.SemiBold }, new TextBlock { Text = L("Starting your workspace…", "ワークスペースを起動中…", "جارٍ بدء مساحة العمل…") }, new ProgressBar { IsIndeterminate = true } } };

    private void OpenSettings(SettingsViewModel model)
    {
        if (settingsWindow is not null) { if (settingsWindow.WindowState == WindowState.Minimized) settingsWindow.WindowState = WindowState.Normal; settingsWindow.Activate(); return; }
        settingsCloseAllowed = false;
        var window = new SettingsWindow(model); settingsWindow = window;
        window.Closing += async (_, e) =>
        {
            if (settingsCloseAllowed) return;
            e.Cancel = true;
            if (settingsClosePending) return;
            settingsClosePending = true;
            try { if (await model.CanCloseAsync()) { settingsCloseAllowed = true; window.Close(); } }
            catch (Exception error) { shell?.ShowError(error); }
            finally { settingsClosePending = false; }
        };
        window.Closed += (_, _) => settingsWindow = null;
        window.Show(native.Owner!);
    }

    private void AppearanceChanged(object? sender, PropertyChangedEventArgs args) { if (args.PropertyName is nameof(ShellViewModel.Theme) or nameof(ShellViewModel.IsRightToLeft)) ApplyAppearance(); }
    private void ApplyAppearance()
    {
        if (shell is null) return;
        native.Language = shell.Text.Language;
        native.DefaultSaveDirectory = shell.Preferences.Text("defaultSaveDirectory");
        RequestedThemeVariant = shell.Theme switch { "light" => ThemeVariant.Light, "dark" => ThemeVariant.Dark, _ => ThemeVariant.Default };
    }

    private async Task<bool> ApproveAsync(Window owner)
    {
#if DEBUG
        await Task.CompletedTask;
        return true; // Existing source-development policy; production Windows builds enforce signed PC approval below.
#else
        if (!OperatingSystem.IsWindows()) return true; // Existing policy covers packaged Windows releases.
        var authority = ApprovalAuthority.LoadEmbedded();
        var directory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Nawa", "Licensing", authority.AuthorityId);
        var approval = new OfflineApprovalService(authority, new WindowsDeviceIdentity(), directory);
        if (approval.Status().Approved) return true;
        var window = new ApprovalWindow(approval, native);
        if (!await window.ShowDialog<bool>(owner)) return false;
        return approval.Status().Approved;
#endif
    }
}
