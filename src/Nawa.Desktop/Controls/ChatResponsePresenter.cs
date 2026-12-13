using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using Nawa.Desktop.Views;
using Nawa.Presentation.Infrastructure;
using Nawa.Presentation.ViewModels;

namespace Nawa.Desktop.Controls;

/// <summary>Native Markdown plus bounded, static HTML/CSS reply previews and editable source.</summary>
public sealed class ChatResponsePresenter : UserControl, IDisposable
{
    public static readonly StyledProperty<string?> TextProperty = AvaloniaProperty.Register<ChatResponsePresenter, string?>(nameof(Text));
    private readonly ShellViewModel shell;
    private readonly StackPanel stack = new() { Spacing = 10 };
    private readonly List<(ChatResponsePart Part, Control View)> parts = [];
    private bool pending, disposed;
    public string? Text { get => GetValue(TextProperty); set => SetValue(TextProperty, value); }
    public event EventHandler<MarkdownLinkEventArgs>? LinkClicked;
    public ChatResponsePresenter(ShellViewModel shell) { this.shell = shell; Content = stack; }
    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property != TextProperty || pending || disposed) return;
        pending = true;
        Dispatcher.UIThread.Post(() => { pending = false; if (!disposed) Render(); }, DispatcherPriority.Background);
    }
    private void Render()
    {
        var next = ChatResponseParts.Parse(Text ?? ""); var views = new List<(ChatResponsePart Part, Control View)>();
        for (var index = 0; index < next.Count; index++)
        {
            var part = next[index]; Control view;
            if (index < parts.Count && parts[index].Part.Kind == part.Kind && (part.Kind == "markdown" || parts[index].Part == part)) view = parts[index].View;
            else if (part.Kind == "html") view = new StaticHtmlPreview(shell, part);
            else
            {
                var markdown = new MarkdownPresenter(); markdown.LinkClicked += (_, args) => LinkClicked?.Invoke(this, args); view = markdown;
            }
            if (view is MarkdownPresenter text) text.Text = part.Content;
            views.Add((part, view));
        }
        foreach (var old in parts.Where(old => !views.Any(current => ReferenceEquals(current.View, old.View)))) if (old.View is IDisposable disposable) disposable.Dispose();
        if (!parts.Select(part => part.View).SequenceEqual(views.Select(part => part.View)))
        { stack.Children.Clear(); foreach (var (_, view) in views) stack.Children.Add(view); }
        parts.Clear(); parts.AddRange(views);
    }
    public void Dispose()
    {
        if (disposed) return; disposed = true;
        foreach (var (_, view) in parts) if (view is IDisposable disposable) disposable.Dispose();
        stack.Children.Clear(); parts.Clear();
    }

    private sealed class StaticHtmlPreview : UserControl, IDisposable
    {
        private readonly ShellViewModel shell;
        private readonly ChatResponsePart part;
        private readonly NativeWebView web = new();
        private readonly TextBlock status;
        private readonly Expander source;
        private bool disposed, hostNavigationPending, loaded;
        private string identity = "";
        public StaticHtmlPreview(ShellViewModel shell, ChatResponsePart part)
        {
            this.shell = shell; this.part = part; Name = "NawaChatHtmlPreview";
            status = NativeUi.Key(shell.Text, "staticPreviewUnavailable", "muted"); status.Margin = new(16); status.IsVisible = false;
            var frame = new Grid { Height = 340, MinWidth = 0, ClipToBounds = true }; frame.Children.Add(web); frame.Children.Add(status);
            var preview = new Expander { Header = NativeUi.Key(shell.Text, "staticHtmlPreview", "label"), IsExpanded = true, Content = frame, HorizontalAlignment = HorizontalAlignment.Stretch };
            var code = new TextBox { Name = "NawaChatHtmlSource", Text = part.Content + (part.Css.Length > 0 ? "\n\n/* CSS */\n" + part.Css : ""), IsReadOnly = true, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 100, MaxHeight = 280, FontFamily = FontFamily.Parse("Cascadia Code,Consolas,DejaVu Sans Mono,monospace"), FlowDirection = FlowDirection.LeftToRight };
            ScrollViewer.SetVerticalScrollBarVisibility(code, ScrollBarVisibility.Auto);
            source = new Expander { Header = NativeUi.Key(shell.Text, "staticPreviewSource"), Content = code, HorizontalAlignment = HorizontalAlignment.Stretch };
            var open = NativeUi.Action(shell.Text, "openResponseInEditor", new AsyncCommand(async () =>
            {
                await shell.OpenSourceDraftAsync("html", part.HtmlDocument, shell.Text["chatResponseDocument"] + ".html");
            }, onError: shell.ShowError), css: "quiet", icon: "file"); open.Name = "NawaOpenResponseInEditor";
            Content = NativeUi.Card(NativeUi.Stack(preview, NativeUi.Key(shell.Text, "staticPreviewHint", "muted"), source, open));
            web.NavigationStarted += (_, args) =>
            {
                var url = args.Request;
                if (hostNavigationPending && (url is null || url.Scheme == "about" && url.AbsolutePath == "blank" || url.Scheme == "data" && url.OriginalString.Contains(identity, StringComparison.Ordinal)))
                { hostNavigationPending = false; return; }
                args.Cancel = true;
            };
            web.NewWindowRequested += (_, args) => args.Handled = true;
            web.EnvironmentRequested += (_, args) => args.EnableDevTools = false;
            web.PropertyChanged += (_, args) =>
            {
                if (args.Property == NativeWebView.AdapterInfoProperty && web.AdapterInfo is Avalonia.Platform.DetailedWebViewAdapterInfo info && (!info.IsInstalled || !info.IsSupported || !string.IsNullOrEmpty(info.UnavailableReason))) Unavailable();
            };
            AttachedToVisualTree += (_, _) => Dispatcher.UIThread.Post(() => { if (!loaded) Navigate(); }, DispatcherPriority.Background);
            shell.PropertyChanged += AppearanceChanged; shell.Text.Changed += LanguageChanged;
        }
        private void AppearanceChanged(object? sender, PropertyChangedEventArgs args)
        { if (args.PropertyName == nameof(ShellViewModel.Theme)) Navigate(); }
        private void LanguageChanged() => Navigate();
        private void Navigate()
        {
            if (disposed || TopLevel.GetTopLevel(web) is null) return;
            try
            {
                identity = Guid.NewGuid().ToString("N");
                var html = ChatHtmlPreviewPolicy.Prepare(part.Content, part.Css, ActualThemeVariant == ThemeVariant.Dark, shell.Text.Language, identity);
                hostNavigationPending = true; loaded = true; web.NavigateToString(html);
            }
            catch (Exception error) when (error is InvalidOperationException or NotSupportedException or IOException or ArgumentException) { Unavailable(); }
        }
        private void Unavailable() { web.IsVisible = false; status.IsVisible = true; source.IsExpanded = true; }
        public void Dispose()
        {
            if (disposed) return; disposed = true;
            shell.PropertyChanged -= AppearanceChanged; shell.Text.Changed -= LanguageChanged;
            try { web.Stop(); } catch (Exception error) when (error is InvalidOperationException or NotSupportedException) { }
            Content = null;
        }
    }
}
