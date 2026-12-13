using System.Windows.Input;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Threading;
using Markdig;
using MarkView.Avalonia;

namespace Nawa.Desktop.Controls;

public sealed class MarkdownLinkEventArgs(string target) : EventArgs { public string Target { get; } = target; }

/// <summary>Native, selectable Markdown, diagrams, math, SVG and code. Navigation stays in Nawa.</summary>
public sealed class MarkdownPresenter : UserControl
{
    public static readonly StyledProperty<string?> TextProperty = AvaloniaProperty.Register<MarkdownPresenter, string?>(nameof(Text));
    public static readonly StyledProperty<ICommand?> FollowLinkCommandProperty = AvaloniaProperty.Register<MarkdownPresenter, ICommand?>(nameof(FollowLinkCommand));
    public static readonly StyledProperty<Uri?> DocumentBaseUriProperty = AvaloniaProperty.Register<MarkdownPresenter, Uri?>(nameof(DocumentBaseUri));
    public static readonly StyledProperty<bool> AllowRemoteImagesProperty = AvaloniaProperty.Register<MarkdownPresenter, bool>(nameof(AllowRemoteImages));
    private readonly MarkdownViewer viewer;
    private bool pending;
    public string? Text { get => GetValue(TextProperty); set => SetValue(TextProperty, value); }
    public ICommand? FollowLinkCommand { get => GetValue(FollowLinkCommandProperty); set => SetValue(FollowLinkCommandProperty, value); }
    public Uri? DocumentBaseUri { get => GetValue(DocumentBaseUriProperty); set => SetValue(DocumentBaseUriProperty, value); }
    public bool AllowRemoteImages { get => GetValue(AllowRemoteImagesProperty); set => SetValue(AllowRemoteImagesProperty, value); }
    public event EventHandler<MarkdownLinkEventArgs>? LinkClicked;

    public MarkdownPresenter()
    {
        viewer = new MarkdownViewer { IsImageZoomEnabled = true, AutoScrollToEnd = false, UrlTransform = ResolveUrl };
        viewer.Resources["MarkdownCodeFontFamily"] = Avalonia.Media.FontFamily.Parse("Cascadia Code, Consolas, DejaVu Sans Mono, Liberation Mono, Menlo, Inter");
        viewer.UseSvg().UseMermaid().UseMath().UseTextMateHighlighting();
        viewer.Pipeline = new MarkdownPipelineBuilder().UseAdvancedExtensions().UseMathematics().UseMathBracketDelimiters().DisableHtml().Build();
        ScrollViewer.SetVerticalScrollBarVisibility(viewer, ScrollBarVisibility.Disabled);
        ScrollViewer.SetHorizontalScrollBarVisibility(viewer, ScrollBarVisibility.Disabled);
        viewer.LinkClicked += (_, args) =>
        {
            args.Handled = true;
            if (FollowLinkCommand?.CanExecute(args.Url) == true) FollowLinkCommand.Execute(args.Url);
            LinkClicked?.Invoke(this, new(args.Url));
        };
        Content = viewer;
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property != TextProperty && change.Property != DocumentBaseUriProperty && change.Property != AllowRemoteImagesProperty || pending) return;
        pending = true;
        Dispatcher.UIThread.Post(() =>
        {
            pending = false;
            var text = Text ?? "";
            viewer.BaseUri = DocumentBaseUri;
            viewer.UrlTransform = (url, kind) => ResolveUrl(url, kind);
            viewer.Markdown = text.Length <= 2_000_000 ? text : text[..2_000_000];
        }, DispatcherPriority.Background);
    }

    private string? ResolveUrl(string url, MarkdownUrlKind kind)
    {
        if (kind == MarkdownUrlKind.Link) return url;
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)) return null;
        if (uri.Scheme == "avares") return uri.Host == "Nawa" ? url : null;
        if (uri.Scheme == "data") return url.Length <= 12_000_000 && url.StartsWith("data:image/", StringComparison.OrdinalIgnoreCase) ? url : null;
        if (uri.Scheme is "http" or "https") return AllowRemoteImages && uri.UserInfo.Length == 0 ? url : null;
        if (!uri.IsFile || DocumentBaseUri is not { IsFile: true } baseUri) return null;
        var root = Path.GetFullPath(baseUri.LocalPath);
        if (!Path.EndsInDirectorySeparator(root)) root = Path.GetDirectoryName(root)!;
        var path = Path.GetFullPath(uri.LocalPath);
        var relative = Path.GetRelativePath(root, path);
        if (Path.IsPathRooted(relative) || relative == ".." || relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal)) return null;
        try
        {
            FileSystemInfo info = new FileInfo(path); if (!info.Exists || (info.Attributes & FileAttributes.ReparsePoint) != 0 || ((FileInfo)info).Length > 16 * 1024 * 1024) return null;
            for (var folder = Path.GetDirectoryName(path); folder is not null; folder = Path.GetDirectoryName(folder))
            {
                if ((File.GetAttributes(folder) & FileAttributes.ReparsePoint) != 0) return null;
                if (string.Equals(folder, root, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal)) break;
            }
            return url;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return null; }
    }
}
