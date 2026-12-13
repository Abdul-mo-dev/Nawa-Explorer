using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Nawa.Documents;
using ProEdit.Controls.Skia;
using ProEdit.Controls.Skia.Avalonia;
using ProEdit.Documents;
using ProEdit.Editing;
using ProEdit.Primitives;

namespace Nawa.Desktop.Views;

public sealed partial class WordEditorView
{
    private ProEditDocumentEditor? storyEditor;
    private string? storyIdentity;
    private Guid? storyShapeId;
    private int storySection, storyPage;
    private bool storyFooter, storyCommitting;
    private string storyVariant = "default";
    private long storyCommittedVersion;
    private readonly Canvas storyOverlay = new() { Name = "NawaWordStoryOverlay", IsHitTestVisible = true, ClipToBounds = true };
    private Border? storyFrame;
    private bool arrangingStory;

    private Control CreateWordStoryWorkspace(Control viewport)
    {
        var workspace = new Grid { Name = "NawaWordWorkspace", ClipToBounds = true };
        workspace.Children.Add(viewport); workspace.Children.Add(storyOverlay);
        documentEditor.LayoutUpdated += (_, _) => PositionStoryEditor();
        return workspace;
    }
    private void WordDocumentPointer(object? sender, PointerPressedEventArgs args)
    {
        if (!loaded || !args.GetCurrentPoint(documentEditor).Properties.IsLeftButtonPressed) return;
        if (storyEditor is not null) CloseStoryEditor();
        if (args.ClickCount != 2 || !vm.CanSave) return;
        var point = args.GetPosition(documentEditor); var host = documentEditor.DocumentHost;
        var documentPoint = host.ScreenToDocument((float)point.X, (float)point.Y);
        var page = host.Layout.Pages.FirstOrDefault(p => documentPoint.X >= p.Bounds.X && documentPoint.X <= p.Bounds.Right && documentPoint.Y >= p.Bounds.Y && documentPoint.Y <= p.Bounds.Bottom);
        if (page is not null && (documentPoint.Y < page.ContentBounds.Y || documentPoint.Y > page.ContentBounds.Bottom))
        {
            var section = page.Index < host.Layout.PageSections.Count ? host.Layout.PageSections[page.Index].SectionIndex : 0;
            var footer = documentPoint.Y > page.ContentBounds.Bottom;
            var properties = host.Document.GetSection(Math.Clamp(section, 0, host.Document.SectionCount - 1)).Properties;
            var firstPage = host.Layout.PageSections.Take(page.Index).All(p => p.SectionIndex != section);
            var variant = firstPage && properties.DifferentFirstPageHeaderFooter == true ? "first" : host.Document.EvenAndOddHeaders && page.Index % 2 == 1 ? "even" : "default";
            OpenHeaderFooter(footer, variant, section, page.Index); args.Handled = true; return;
        }
        if (NativeWordExperience.SelectedInline(host) is ShapeInline) { OpenShapeStory(); args.Handled = true; }
    }

    private Control[] HeaderFooterTools() => [
        NativeRibbon.Section(L("Header & Footer", "ヘッダーとフッター", "الرأس والتذييل"), "header", WordLarge(HeaderFooterButton(false), "header"), WordLarge(HeaderFooterButton(true), "footer")),
        NativeRibbon.Section(L("Insert", "挿入", "إدراج"), "page-number", WordLarge(Action(L("Page Number", "ページ番号", "رقم الصفحة"), () => InsertStoryField("PAGE")), "page-number"),
            WordLarge(Action(L("Number of Pages", "ページ数", "عدد الصفحات"), () => InsertStoryField("NUMPAGES")), "page-number"),
            WordLarge(Action(L("Date", "日付", "التاريخ"), () => InsertStoryField("DATE")), "calendar"), WordLarge(Action(L("Picture", "画像", "صورة"), InsertImage), "image")),
        NativeRibbon.Section(L("Navigation", "ナビゲーション", "التنقل"), "header", NativeRibbon.Column(
            WordSmall(Action(L("Previous Section", "前のセクション", "المقطع السابق"), () => { OpenHeaderFooter(storyFooter, storyVariant, Math.Max(0, storySection - 1)); return Task.CompletedTask; }), "chevron-left"),
            WordSmall(Action(L("Next Section", "次のセクション", "المقطع التالي"), () => { OpenHeaderFooter(storyFooter, storyVariant, Math.Min(documentEditor.DocumentHost.Document.SectionCount - 1, storySection + 1)); return Task.CompletedTask; }), "chevron-right")),
            WordLarge(Action(L("Link to Previous", "前と同じヘッダー／フッター", "ارتباط بالسابق"), ToggleStoryLink), "link")),
        NativeRibbon.Section(L("Options", "オプション", "خيارات"), "settings", WordLarge(WordMenu(L("Header/Footer Options", "ヘッダー／フッターのオプション", "خيارات الرأس والتذييل"), HeaderFooterOptions), "settings")),
        NativeRibbon.Section(L("Close", "閉じる", "إغلاق"), "close", WordLarge(Action(L("Close Header and Footer", "ヘッダーとフッターを閉じる", "إغلاق الرأس والتذييل"), () => { CloseStoryEditor(); return Task.CompletedTask; }), "close", editing: false))];

    private void OpenHeaderFooter(bool footer, string variant = "default", int? sectionIndex = null, int? pageIndex = null)
    {
        if (!loaded || !vm.CanSave) return;
        CloseWordFlyouts();
        CloseStoryEditor(); var host = documentEditor.DocumentHost;
        var section = sectionIndex ?? (host.Layout.ParagraphSectionIndices.TryGetValue(host.EditorSession.Caret.ParagraphIndex, out var selected) ? selected : 0);
        storySection = Math.Clamp(section, 0, Math.Max(0, host.Document.SectionCount - 1)); storyFooter = footer; storyVariant = variant;
        storyPage = pageIndex ?? Enumerable.Range(0, host.Layout.PageSections.Count).FirstOrDefault(i => host.Layout.PageSections[i].SectionIndex == storySection);
        storyShapeId = null; storyIdentity = $"{(footer ? "footer" : "header")}:{storySection}:{variant}";
        var effective = ResolveEffectiveHeaderFooter(host.Document, storySection, footer, variant);
        OpenStory(effective.Blocks, footer ? L("Footer", "フッター", "تذييل الصفحة") : L("Header", "ヘッダー", "رأس الصفحة"));
        if (wordTabs is not null) wordTabs.SelectedItem = headerFooterTab;
    }
    private void OpenShapeStory()
    {
        if (!loaded || !vm.CanSave || SelectedWordObject() is not ShapeInline shape) return;
        var id = shape.Id; CloseStoryEditor(); storyShapeId = id; storyIdentity = "shape:" + id;
        storyPage = TryShapeBounds(id, out _, out var page) ? page : 0;
        OpenStory(shape.TextBox?.Blocks ?? [], L("Shape text", "図形のテキスト", "نص الشكل"));
        if (wordTabs is not null) wordTabs.SelectedItem = shapeFormatTab;
    }
    private void OpenStory(IReadOnlyList<Block> blocks, string label)
    {
        var source = NativeWordExperience.CreateStoryDocument(documentEditor.DocumentHost.Document, blocks);
        var child = new ProEditDocumentEditor { Name = "NawaWordRichStoryEditor", Document = source, IsReadOnly = !vm.CanSave, ZoomMode = ProEditDocumentZoomMode.PageWidth };
        child.DocumentHost.UsePagination = false; child.DocumentHost.ShowRuler = false; child.DocumentHost.ShowNavigationPane = false;
        NativeDocumentFonts.Apply(child.DocumentHost);
        storyEditor = child; storyCommittedVersion = child.DocumentHost.EditorSession.DirtyVersion;
        child.DocumentHost.EditorSession.Changed += StoryChanged; child.AddHandler(KeyDownEvent, OnKeyDown, RoutingStrategies.Tunnel);
        child.AddHandler(PointerPressedEvent, BeginWordPointerSelection, RoutingStrategies.Tunnel);
        child.AddHandler(PointerReleasedEvent, EndWordPointerSelection, RoutingStrategies.Bubble, handledEventsToo: true);
        var close = NativeRibbon.Icon(Action(L("Close editing area", "編集領域を閉じる", "إغلاق منطقة التحرير"), () => { CloseStoryEditor(); return Task.CompletedTask; }), "close");
        var header = new Grid { ColumnDefinitions = new("*,Auto"), Height = 25, Background = Brushes.AliceBlue };
        header.Children.Add(new TextBlock { Text = label + (storyShapeId is null ? " · " + L("Section", "セクション", "مقطع") + " " + (storySection + 1) : ""), Margin = new(6, 2), Foreground = Brushes.DarkSlateBlue, FontSize = 11 });
        Grid.SetColumn(close, 1); header.Children.Add(close);
        var panel = new Grid { RowDefinitions = new("25,*") }; panel.Children.Add(header); Grid.SetRow(child, 1); panel.Children.Add(child);
        storyFrame = new Border { Name = "NawaWordStoryFrame", Child = panel, Background = Brushes.White, BorderBrush = Brushes.SteelBlue, BorderThickness = new(1), BoxShadow = new BoxShadows(new BoxShadow { Blur = 6, Color = Color.FromArgb(45, 0, 0, 0) }) };
        storyOverlay.Children.Add(storyFrame); PositionStoryEditor();
        wordFontListReady = false; RefreshWordRibbon(); Dispatcher.UIThread.Post(() => child.Focus(), DispatcherPriority.Input);
    }
    private void StoryChanged(object? sender, EventArgs args)
    {
        if (storyEditor is null || storyCommitting) return;
        if (storyEditor.DocumentHost.EditorSession is IEditorChangeInfo { LastChangeKind: EditorChangeKind.Content }) CommitStoryEditor();
        RefreshWordRibbon();
    }
    private void CommitStoryEditor()
    {
        if (storyEditor is not { } child || storyCommitting || child.DocumentHost.EditorSession.DirtyVersion == storyCommittedVersion) return;
        storyCommitting = true;
        try
        {
            var source = child.DocumentHost.Document;
            NativeWordEditingActions.Run(documentEditor.DocumentHost, session =>
            {
                IList<Block> blocks;
                if (storyShapeId is { } id)
                {
                    var shape = NativeWordEditingActions.Paragraphs(session.Document).SelectMany(p => p.Inlines.Concat(p.FloatingObjects.Select(f => f.Content))).OfType<ShapeInline>().FirstOrDefault(s => s.Id == id)
                        ?? throw new InvalidOperationException("The edited shape no longer exists.");
                    shape.TextBox ??= new ShapeTextBox(); blocks = shape.TextBox.Blocks;
                }
                else
                {
                    var target = ResolveHeaderFooter(session.Document, storySection, storyFooter, storyVariant); target.IsDefined = true; blocks = target.Blocks;
                }
                blocks.Clear(); foreach (var block in source.Blocks) blocks.Add(DocumentClone.CloneBlock(block));
                NativeWordExperience.CopyStoryResources(source, session.Document);
            });
            storyCommittedVersion = child.DocumentHost.EditorSession.DirtyVersion;
        }
        finally { storyCommitting = false; }
    }
    private void RefreshStoryAfterHistory()
    {
        if (storyEditor is not { } child) return;
        IReadOnlyList<Block> blocks;
        if (storyShapeId is { } id)
        {
            var shape = NativeWordEditingActions.Paragraphs(documentEditor.DocumentHost.Document).SelectMany(p => p.Inlines.Concat(p.FloatingObjects.Select(f => f.Content))).OfType<ShapeInline>().FirstOrDefault(s => s.Id == id);
            if (shape is null) { CloseStoryEditor(); return; }
            blocks = shape.TextBox?.Blocks ?? [];
        }
        else
        {
            if (storySection >= documentEditor.DocumentHost.Document.SectionCount) { CloseStoryEditor(); return; }
            var effective = ResolveEffectiveHeaderFooter(documentEditor.DocumentHost.Document, storySection, storyFooter, storyVariant);
            blocks = effective.Blocks;
        }
        var selection = child.DocumentHost.EditorSession.Selection;
        child.DocumentHost.EditorSession.Changed -= StoryChanged;
        child.Document = NativeWordExperience.CreateStoryDocument(documentEditor.DocumentHost.Document, blocks);
        NativeDocumentFonts.Apply(child.DocumentHost);
        var maxParagraph = child.DocumentHost.Document.ParagraphCount - 1;
        if (selection.Start.ParagraphIndex <= maxParagraph && selection.End.ParagraphIndex <= maxParagraph)
            child.DocumentHost.EditorSession.SetSelection(selection);
        storyCommittedVersion = child.DocumentHost.EditorSession.DirtyVersion;
        child.DocumentHost.EditorSession.Changed += StoryChanged;
        wordFontListReady = false; RefreshWordRibbon();
    }
    private void CloseStoryEditor()
    {
        if (storyEditor is not { } child) return;
        CommitStoryEditor(); StopFormatPainter(); child.DocumentHost.EditorSession.Changed -= StoryChanged;
        storyEditor = null; storyIdentity = null; storyShapeId = null;
        if (storyFrame is not null) storyOverlay.Children.Remove(storyFrame); storyFrame = null;
        child.DocumentHost.Dispose(); wordFontListReady = false;
        if (loaded) { RefreshWordRibbon(); documentEditor.Focus(); }
    }
    private static HeaderFooter ResolveHeaderFooter(Document document, int sectionIndex, bool footer, string variant)
    {
        var section = document.GetSection(Math.Clamp(sectionIndex, 0, Math.Max(0, document.SectionCount - 1)));
        return (footer, variant) switch { (true, "first") => section.FirstFooter, (false, "first") => section.FirstHeader,
            (true, "even") => section.EvenFooter, (false, "even") => section.EvenHeader, (true, _) => section.Footer, _ => section.Header };
    }
    private static HeaderFooter ResolveEffectiveHeaderFooter(Document document, int sectionIndex, bool footer, string variant)
    {
        var result = ResolveHeaderFooter(document, sectionIndex, footer, variant);
        for (var previous = sectionIndex - 1; !result.IsDefined && previous >= 0; previous--) result = ResolveHeaderFooter(document, previous, footer, variant);
        return result;
    }
    private void PositionStoryEditor()
    {
        if (storyFrame is null || storyEditor is null || arrangingStory || documentEditor.DocumentHost.Layout.Pages.Count == 0) return;
        arrangingStory = true;
        try
        {
            var host = documentEditor.DocumentHost; var page = host.Layout.Pages[Math.Clamp(storyPage, 0, host.Layout.Pages.Count - 1)];
            var rect = storyFooter ? new DocRect(page.ContentBounds.X, page.ContentBounds.Bottom, page.ContentBounds.Width, Math.Max(65, page.Bounds.Bottom - page.ContentBounds.Bottom))
                : new DocRect(page.ContentBounds.X, page.Bounds.Y + 12, page.ContentBounds.Width, Math.Max(65, page.ContentBounds.Y - page.Bounds.Y - 12));
            if (storyShapeId is { } id && TryShapeBounds(id, out var objectBounds, out _)) rect = objectBounds;
            var screen = host.DocumentToScreen(rect.X, rect.Y);
            var position = documentEditor.TranslatePoint(new Point(screen.X, screen.Y), storyOverlay) ?? new Point(10, 10);
            var width = Math.Clamp(rect.Width * host.Zoom, 180, Math.Max(180, storyOverlay.Bounds.Width - 12));
            var height = Math.Clamp(rect.Height * host.Zoom + 25, 100, Math.Max(100, storyOverlay.Bounds.Height * .55));
            Canvas.SetLeft(storyFrame, Math.Clamp(position.X, 0, Math.Max(0, storyOverlay.Bounds.Width - width)));
            Canvas.SetTop(storyFrame, Math.Clamp(position.Y, 0, Math.Max(0, storyOverlay.Bounds.Height - height)));
            storyFrame.Width = width; storyFrame.Height = height;
        }
        finally { arrangingStory = false; }
    }
    private bool TryShapeBounds(Guid id, out DocRect bounds, out int pageIndex)
    {
        var layout = documentEditor.DocumentHost.Layout;
        if (layout.FloatingObjects.FirstOrDefault(f => f.Object.Content is ShapeInline shape && shape.Id == id) is { } floating)
        { bounds = floating.Bounds; pageIndex = floating.PageIndex; return true; }
        for (var i = 0; i < layout.Lines.Count; i++)
        {
            var line = layout.Lines[i];
            if (line.Shapes.FirstOrDefault(s => s.Shape.Id == id) is not { } shape) continue;
            bounds = new DocRect(line.X + shape.X, line.Y + line.Ascent - shape.Height, shape.Width, shape.Height);
            pageIndex = layout.LineIndex.GetPageForLine(i); return true;
        }
        bounds = default; pageIndex = 0; return false;
    }
    private Control HeaderFooterOptions()
    {
        var section = documentEditor.DocumentHost.Document.GetSection(storySection); var first = new CheckBox { Content = L("Different First Page", "先頭ページのみ別指定", "صفحة أولى مختلفة"), IsChecked = section.Properties.DifferentFirstPageHeaderFooter == true };
        var even = new CheckBox { Content = L("Different Odd and Even Pages", "奇数／偶数ページ別指定", "صفحات فردية وزوجية مختلفة"), IsChecked = documentEditor.DocumentHost.Document.EvenAndOddHeaders };
        var offset = new NumericUpDown { Minimum = 0, Maximum = 5, Increment = .1m, Value = (decimal)((storyFooter ? section.Properties.FooterOffset : section.Properties.HeaderOffset) ?? 48) / 96, Width = 120 };
        return NativeUi.Stack(first, even, new TextBlock { Text = L("Distance from page edge (inches)", "ページ端からの距離（インチ）", "المسافة من حافة الصفحة (بوصة)") }, offset,
            Action(L("Apply", "適用", "تطبيق"), () =>
            {
                NativeWordEditingActions.Run(documentEditor.DocumentHost, s => { var properties = s.Document.GetSection(storySection).Properties; properties.DifferentFirstPageHeaderFooter = first.IsChecked == true; s.Document.EvenAndOddHeaders = even.IsChecked == true; if (storyFooter) properties.FooterOffset = (float)(offset.Value ?? .5m) * 96; else properties.HeaderOffset = (float)(offset.Value ?? .5m) * 96; });
                PositionStoryEditor(); return Task.CompletedTask;
            }), NativeUi.Row(Action(L("Default", "標準", "افتراضي"), () => { OpenHeaderFooter(storyFooter, "default", storySection); return Task.CompletedTask; }),
                Action(L("First Page", "先頭ページ", "الصفحة الأولى"), () => { OpenHeaderFooter(storyFooter, "first", storySection); return Task.CompletedTask; }),
                Action(L("Even Pages", "偶数ページ", "الصفحات الزوجية"), () => { OpenHeaderFooter(storyFooter, "even", storySection); return Task.CompletedTask; })));
    }
    private Task ToggleStoryLink()
    {
        if (storySection == 0) return Task.CompletedTask;
        var section = storySection; var footer = storyFooter; var variant = storyVariant; CloseStoryEditor();
        NativeWordEditingActions.Run(documentEditor.DocumentHost, s =>
        {
            var target = ResolveHeaderFooter(s.Document, section, footer, variant);
            if (target.IsDefined) { target.Blocks.Clear(); target.IsDefined = false; }
            else { var previous = ResolveEffectiveHeaderFooter(s.Document, section - 1, footer, variant); target.Blocks.Clear(); foreach (var block in previous.Blocks) target.Blocks.Add(DocumentClone.CloneBlock(block)); target.IsDefined = true; }
        }); OpenHeaderFooter(footer, variant, section); return Task.CompletedTask;
    }
    private Task InsertStoryField(string code)
    {
        if (storyEditor is null) return Task.CompletedTask;
        return NativeAction(() => NativeWordEditingActions.Run(editor.DocumentHost, session =>
        {
            session.InsertInlines([new FieldStartInline(code), new FieldSeparatorInline(), new RunInline(code == "DATE" ? DateTime.Now.ToString("d", System.Globalization.CultureInfo.CurrentCulture) : "1"), new FieldEndInline()]);
        }));
    }
}
