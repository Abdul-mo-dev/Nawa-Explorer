using System.Text.Json.Nodes;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.Threading;
using AvaloniaRichEditor.Controls;
using Markdig;
using Nawa.Desktop.Controls;
using Nawa.Documents;
using Nawa.Presentation.ViewModels;

namespace Nawa.Desktop.Views;

/// <summary>
/// A rendered Markdown document with a native editor for the active block. Rich edits replace
/// only that block; code, math, diagrams, metadata and unknown extensions retain exact source.
/// </summary>
internal sealed class MarkdownBlockComposer : UserControl
{
    private static readonly MarkdownPipeline Pipeline = new MarkdownPipelineBuilder().UseAdvancedExtensions().Build();
    private readonly DocumentTabViewModel vm;
    private readonly StackPanel blocks = new() { Spacing = 6, Margin = new(22, 14), MaxWidth = 1000 };
    private readonly List<string> undo = [], redo = [];
    private readonly List<(MarkdownSourceBlock Block, Border Host)> items = [];
    private string source;
    private MarkdownSourceBlock? active;
    private Border? activeHost;
    private TextBox? rawEditor;
    private RichEditor? richEditor;
    private bool changing, loading;
    private DateTime lastChange;
    private int lastBlock = -1;
    public event Action? HistoryChanged;
    public bool IsChanging => changing;
    public bool CanUndo => undo.Count > 0;
    public bool CanRedo => redo.Count > 0;
    public RichEditor? ActiveRichEditor => richEditor;
    public TextBox? ActiveSourceEditor => rawEditor;

    public MarkdownBlockComposer(DocumentTabViewModel model)
    {
        vm = model; source = vm.Content; Name = "NawaMarkdownComposer";
        Content = new ScrollViewer { Content = blocks, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        AddHandler(KeyDownEvent, OnKeyDown, RoutingStrategies.Tunnel);
        Rebuild();
    }

    public void Synchronize()
    {
        if (changing || source == vm.Content) return;
        source = vm.Content; undo.Clear(); redo.Clear(); Rebuild(); HistoryChanged?.Invoke();
    }

    private string L(string en, string ja, string ar) => vm.Text.Language switch { "ja" => ja, "ar" => ar, _ => en };
    private void Rebuild()
    {
        renderedSourceLength = source.Length;
        active = null; activeHost = null; rawEditor = null; richEditor = null;
        items.Clear(); blocks.Children.Clear();
        foreach (var block in MarkdownBlockMap.Parse(source))
        {
            var host = new Border { Name = "NawaMarkdownBlock", Padding = new(6), MinHeight = 32, BorderThickness = new(1), BorderBrush = Brushes.Transparent, CornerRadius = new(3), Focusable = true };
            items.Add((block, host));
            RenderBlock(host, block);
            host.DoubleTapped += (_, e) => { if (activeHost != host) { Activate(block, host, false); e.Handled = true; } };
            host.KeyDown += (_, e) => { if (activeHost != host && e.Key is Key.Enter or Key.F2) { Activate(block, host, e.Key == Key.F2); e.Handled = true; } };
            var edit = new MenuItem { Header = L("Edit block", "ブロックを編集", "تحرير الفقرة") };
            edit.Click += (_, _) => Activate(block, host, false);
            var raw = new MenuItem { Header = L("Edit block source", "ブロックのソースを編集", "تحرير مصدر الفقرة") };
            raw.Click += (_, _) => Activate(block, host, true);
            var ask = new MenuItem { Header = L("Ask Nawa about this block", "このブロックを Nawa に質問", "اسأل نوى عن هذه الفقرة") };
            ask.Click += async (_, _) => { Activate(block, host, false); await vm.StartEditorTaskAsync(L("Explain this Markdown block.", "この Markdown ブロックを説明してください。", "اشرح هذه الفقرة من Markdown."), true); };
            var remove = new MenuItem { Header = L("Delete block", "ブロックを削除", "حذف الفقرة"), IsEnabled = vm.CanSave };
            remove.Click += (_, _) => { Activate(block, host, true); ChangeActive(""); Rebuild(); };
            host.ContextMenu = new ContextMenu { ItemsSource = new object[] { edit, raw, ask, new Separator(), remove } };
            ToolTip.SetTip(host, L("Double-click to edit · F2 to edit source", "ダブルクリックで編集 · F2 でソースを編集", "انقر مرتين للتحرير · F2 لتحرير المصدر"));
            blocks.Children.Add(host);
        }
        var add = new Button { Name = "NawaMarkdownAddParagraph", Content = L("Add paragraph", "段落を追加", "إضافة فقرة"), HorizontalAlignment = HorizontalAlignment.Left, IsEnabled = vm.CanSave, Margin = new(6, 4) };
        add.Classes.Add("quiet");
        add.Click += (_, _) => AppendBlock(""); blocks.Children.Add(add);
        if (source.Length == 0) Dispatcher.UIThread.Post(() => { if (source.Length == 0 && active is null && items.Count > 0) Activate(items[0].Block, items[0].Host, false); });
    }

    private void RenderBlock(Border host, MarkdownSourceBlock block)
    {
        var presenter = new MarkdownPresenter { Text = block.Source, FollowLinkCommand = vm.OpenLink, AllowRemoteImages = false,
            DocumentBaseUri = Uri.TryCreate(vm.Path, UriKind.Absolute, out var uri) ? uri : null };
        host.Child = presenter;
        if (string.IsNullOrWhiteSpace(block.Source)) host.Child = new TextBlock { Text = L("Write a paragraph…", "段落を入力…", "اكتب فقرة…"), Opacity = .5, MinHeight = 24 };
        if (block.Kind is "YamlFrontMatterBlock" or "SourceBlock")
        {
            var label = new TextBlock { Text = block.Source, FontFamily = FontFamily.Parse("Cascadia Code,Consolas,monospace"), FontSize = 12, TextWrapping = TextWrapping.Wrap, Opacity = .8 };
            host.Child = label;
        }
    }

    private void Activate(MarkdownSourceBlock block, Border host, bool asSource)
    {
        if (!vm.CanSave) return;
        if (activeHost == host && (asSource ? rawEditor is not null : richEditor is not null || rawEditor is not null)) return;
        if (activeHost == host && active is not null) block = active;
        // Source offsets after an edit are resolved from the current document, not retained
        // event closures from the old render. Rebuilding also makes inserted sub-blocks visible.
        if (active is not null && activeHost != host)
        {
            var index = items.FindIndex(item => item.Host == host);
            var oldIndex = items.FindIndex(item => item.Host == activeHost);
            var target = index > oldIndex ? block.Start + source.Length - renderedSourceLength : block.Start;
            Rebuild();
            var item = items.FirstOrDefault(item => item.Block.Start >= target);
            if (item.Host is null) item = items[^1];
            block = item.Block; host = item.Host;
        }
        active = block; activeHost = host; rawEditor = null; richEditor = null; lastBlock = -1;
        host.Bind(Border.BorderBrushProperty, new DynamicResourceExtension("NawaAccent"));
        if (asSource || SourceFormattingPolicy.Restriction("markdown", block.Source) is not null)
        {
            rawEditor = new TextBox { Name = "NawaMarkdownBlockSource", Text = block.Source, AcceptsReturn = true, AcceptsTab = true, TextWrapping = TextWrapping.NoWrap,
                ClearSelectionOnLostFocus = false, FontFamily = FontFamily.Parse("Cascadia Code,Consolas,monospace"), MinHeight = 64, FontSize = 14 };
            AutomationProperties.SetName(rawEditor, L("Markdown block source", "Markdown ブロックのソース", "مصدر فقرة Markdown"));
            rawEditor.TextChanged += (_, _) => { if (!loading) ChangeActive(rawEditor.Text ?? ""); };
            host.Child = rawEditor; rawEditor.Focus();
        }
        else
        {
            richEditor = new RichEditor { Name = "NawaMarkdownBlockRich", ShowFormattingMenu = false, AllowLocalFileImages = false, AllowRemoteImagesOnPaste = false,
                AllowImages = false, AllowRichPaste = true, DefaultFontFamily = FontFamily.Parse("Inter"), DefaultFontSize = 16, MinHeight = 60, ShowPageBoundaries = false };
            richEditor.Bind(RichEditor.DefaultForegroundProperty, new DynamicResourceExtension("NawaText"));
            richEditor.LoadHtml(Markdown.ToHtml(block.Source, Pipeline));
            richEditor.TextChanged += (_, _) =>
            {
                if (loading || richEditor is null) return;
                var generated = new ReverseMarkdown.Converter(new ReverseMarkdown.Config { GithubFlavored = true }).Convert(richEditor.ToHtml()).TrimEnd('\r', '\n');
                ChangeActive(generated);
            };
            host.Child = richEditor;
            Dispatcher.UIThread.Post(() => { richEditor?.FocusEditor(); richEditor?.FocusDocumentEnd(); });
        }
        host.BringIntoView();
    }
    private int renderedSourceLength;

    private void ChangeActive(string replacement)
    {
        if (active is null || loading || replacement == active.Source) return;
        try
        {
            var next = MarkdownBlockMap.Replace(source, active, replacement);
            if (lastBlock != active.Start || (DateTime.UtcNow - lastChange).TotalMilliseconds > 900) PushUndo();
            lastBlock = active.Start; lastChange = DateTime.UtcNow;
            active = active with { Length = replacement.Length, Source = replacement };
            SetSource(next); HistoryChanged?.Invoke();
        }
        catch (Exception error) { vm.ReportError(error); }
    }

    private void SetSource(string value)
    {
        changing = true;
        try { source = value; vm.Content = value; }
        finally { changing = false; }
    }
    private void PushUndo()
    {
        undo.Add(source); redo.Clear();
        while (undo.Count > 100 || undo.Sum(item => (long)item.Length) > 10_000_000) undo.RemoveAt(0);
    }
    public bool History(bool forward)
    {
        var from = forward ? redo : undo; var to = forward ? undo : redo;
        if (from.Count == 0) return false;
        to.Add(source); var previous = from[^1]; from.RemoveAt(from.Count - 1);
        loading = true;
        try { SetSource(previous); Rebuild(); lastBlock = -1; }
        finally { loading = false; }
        HistoryChanged?.Invoke(); return true;
    }
    public void AppendBlock(string markdown)
    {
        if (!vm.CanSave) return;
        PushUndo();
        var prefix = source.Length == 0 ? "" : source + (source.EndsWith("\n\n", StringComparison.Ordinal) ? "" : source.EndsWith('\n') ? "\n" : "\n\n");
        // A blank paragraph has no AST range; use a transient empty block at the insertion point.
        SetSource(prefix + markdown); Rebuild();
        if (markdown.Length == 0)
        {
            var block = new MarkdownSourceBlock(source.Length, 0, "ParagraphBlock", "");
            var host = new Border { Name = "NawaMarkdownBlock", Padding = new(6), MinHeight = 64, BorderThickness = new(1) };
            items.Add((block, host)); blocks.Children.Insert(blocks.Children.Count - 1, host); Activate(block, host, false);
        }
        else if (items.Count > 0) Activate(items[^1].Block, items[^1].Host, false);
        HistoryChanged?.Invoke();
    }
    public bool Format(Action<RichEditor> action)
    {
        if (richEditor is null) return false;
        action(richEditor); richEditor.FocusEditor(); return true;
    }
    public void Reveal(int offset)
    {
        Rebuild(); var item = items.FirstOrDefault(item => item.Block.Start <= offset && item.Block.End >= offset);
        item.Host?.BringIntoView(); item.Host?.Focus();
    }
    public void ReplaceSelection(JsonObject selection, string replacement)
    {
        var start = selection["start"]!.GetValue<int>(); var length = selection["length"]!.GetValue<int>();
        var block = new MarkdownSourceBlock(start, length, "SourceBlock", selection["text"]!.GetValue<string>());
        var next = MarkdownBlockMap.Replace(source, block, replacement);
        PushUndo(); SetSource(next); Rebuild(); HistoryChanged?.Invoke();
    }
    public JsonObject? CaptureSelection()
    {
        if (active is null) return null;
        var start = active.Start; var text = active.Source; var scope = "block";
        if (rawEditor is not null && rawEditor.SelectionStart != rawEditor.SelectionEnd)
        {
            var first = Math.Min(rawEditor.SelectionStart, rawEditor.SelectionEnd); var last = Math.Max(rawEditor.SelectionStart, rawEditor.SelectionEnd);
            start += first; text = active.Source[first..last]; scope = "text";
        }
        if (text.Length == 0) return null;
        if (text.Length > 64000) throw new InvalidOperationException("Choose a Markdown block or source selection of at most 64,000 characters.");
        return new JsonObject { ["documentId"] = vm.Id, ["kind"] = "markdown", ["revision"] = vm.Revision, ["draftGeneration"] = vm.DraftGeneration,
            ["scope"] = scope, ["start"] = start, ["length"] = text.Length, ["text"] = text };
    }
    private void OnKeyDown(object? sender, KeyEventArgs e)
    {
        if ((e.KeyModifiers & (KeyModifiers.Control | KeyModifiers.Meta)) != 0 && e.Key is Key.Z or Key.Y)
        { History(e.Key == Key.Y || e.KeyModifiers.HasFlag(KeyModifiers.Shift)); e.Handled = true; }
        else if (e.Key == Key.Escape && active is not null) { Rebuild(); e.Handled = true; }
    }
}
