using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Nawa.Documents;
using ProEdit.Controls.Skia;
using ProEdit.Controls.Skia.Avalonia;
using ProEdit.Documents;
using ProEdit.Editing;

namespace Nawa.Desktop.Views;

public sealed partial class WordEditorView
{
    private Button ColorPalette(string label, string initial, Func<string, Task> apply, Button? reset = null)
    {
        var value = new TextBox { Text = initial, Width = 130, MaxLength = 9 };
        AutomationProperties.SetName(value, L("Custom color", "ユーザー設定の色", "لون مخصص"));
        var button = new Button { Content = label };
        var colors = new UniformGrid { Columns = 10, HorizontalAlignment = HorizontalAlignment.Left };
        foreach (var color in new[] {
            "#FFFFFF", "#111827", "#E7E6E6", "#44546A", "#4472C4", "#ED7D31", "#A5A5A5", "#FFC000", "#70AD47", "#7030A0",
            "#F2F2F2", "#7F7F7F", "#D0CECE", "#D6DCE4", "#D9E2F3", "#FBE4D5", "#EDEDED", "#FFF2CC", "#E2EFD9", "#E4DFEC",
            "#D9D9D9", "#595959", "#AEAAAA", "#ADB9CA", "#8EAADB", "#F4B183", "#C9C9C9", "#FFD966", "#A9D18E", "#B4A7D6",
            "#C00000", "#FF0000", "#FFC000", "#FFFF00", "#92D050", "#00B050", "#00B0F0", "#0070C0", "#002060", "#7030A0" })
        {
            var swatch = Action(color, async () => { value.Text = color; await apply(color); button.Flyout?.Hide(); });
            swatch.Content = new Border { Background = Brush.Parse(color), Width = 17, Height = 17, BorderBrush = new SolidColorBrush(Color.FromArgb(90, 100, 100, 100)), BorderThickness = new(1) };
            swatch.Width = swatch.Height = 23; swatch.MinWidth = swatch.MinHeight = 23; swatch.Padding = new(2); swatch.Margin = new(1); ToolTip.SetTip(swatch, color); colors.Children.Add(swatch);
        }
        var content = NativeUi.Stack(new TextBlock { Text = label, FontWeight = FontWeight.SemiBold }, colors,
            NativeUi.Row(value, Action(L("Apply", "適用", "تطبيق"), async () => { await apply(value.Text ?? initial); button.Flyout?.Hide(); })));
        if (reset is not null) { reset.Click += (_, _) => button.Flyout?.Hide(); content.Children.Add(reset); }
        button.Flyout = new Flyout { Content = content, Placement = PlacementMode.Bottom }; return button;
    }
    private Button FontColorPalette(bool highlight) => ColorPalette(highlight ? L("Highlight", "蛍光ペン", "تمييز") : L("Text color", "文字色", "لون النص"), highlight ? "#FFF59D" : "#232425",
        color => Execute(highlight ? EditorHomeCommandIds.Font.HighlightSet : EditorHomeCommandIds.Font.ColorSet, DocColorOf(color)));

    private Button ParagraphSpacing()
    {
        var multiple = new NumericUpDown { Minimum = .5m, Maximum = 5, Increment = .25m, Value = 1.15m, Width = 100 };
        var before = new NumericUpDown { Minimum = 0, Maximum = 240, Value = 0, Width = 100 }; var after = new NumericUpDown { Minimum = 0, Maximum = 240, Value = 8, Width = 100 };
        var presets = new StackPanel { Spacing = 2 };
        foreach (var spacing in new[] { 1f, 1.15f, 1.5f, 2f, 2.5f, 3f })
            presets.Children.Add(Cmd(spacing.ToString("0.##", System.Globalization.CultureInfo.CurrentCulture), EditorHomeCommandIds.Paragraph.LineSpacingSet, EditorLineSpacingRequest.FromMultiple(spacing)));
        return WordPopup(L("Paragraph spacing", "段落の間隔", "تباعد الفقرات"), presets,
            new TextBlock { Text = L("Line spacing (multiple)", "行間（倍数）", "تباعد الأسطر (مضاعف)") }, multiple,
            new TextBlock { Text = L("Space before / after (pt)", "段落前／後（pt）", "المسافة قبل وبعد (نقطة)") }, NativeUi.Row(before, after),
            Action(L("Apply", "適用", "تطبيق"), async () =>
            {
                await Execute(EditorHomeCommandIds.Paragraph.LineSpacingSet, EditorLineSpacingRequest.FromMultiple((float)(multiple.Value ?? 1.15m)));
                await Execute(EditorHomeCommandIds.Paragraph.DialogApply, default(EditorParagraphDialogOptions) with { SpacingBefore = (float)(before.Value ?? 0), SpacingAfter = (float)(after.Value ?? 8) });
            }));
    }
    private Control[] DesignTools()
    {
        var pageColor = ColorPalette(L("Page color", "ページの色", "لون الصفحة"), "#FFFFFF", color => NativeAction(() => NativeWordEditingActions.Run(editor.DocumentHost, session =>
            { var value = DocColorOf(color); session.Document.SectionProperties.PageBackgroundColor = value; foreach (var section in session.Document.Sections) section.Properties.PageBackgroundColor = value; })),
            Action(L("White background", "白い背景", "خلفية بيضاء"), () => NativeAction(() => NativeWordEditingActions.Run(editor.DocumentHost, session =>
            { session.Document.SectionProperties.PageBackgroundColor = null; foreach (var section in session.Document.Sections) section.Properties.PageBackgroundColor = null; }))));
        return [
            NativeRibbon.Section(L("Themes", "テーマ", "الأنساق"), "styles", WordLarge(WordMenu(L("Themes / fonts / colors", "テーマ／フォント／配色", "الأنساق والخطوط والألوان"), ThemeMenu), "styles")),
            NativeRibbon.Section(L("Document formatting", "文書の書式", "تنسيق المستند"), "paragraph", WordLarge((Button)ParagraphSpacing(), "line-spacing"),
                WordLarge(Cmd(L("Clear selected formatting", "選択部分の書式をクリア", "مسح تنسيق التحديد"), EditorHomeCommandIds.Font.ClearFormatting), "clear-format")),
            NativeRibbon.Section(L("Page background", "ページの背景", "خلفية الصفحة"), "watermark", WordLarge(WordMenu(L("Watermark", "透かし", "علامة مائية"), WatermarkMenu), "watermark"),
                WordLarge(pageColor, "font-color"), WordLarge(WordMenu(L("Page borders", "ページ罫線", "حدود الصفحة"), PageBorderMenu), "borders"))];
    }
    private Control[] ReferencesTools()
    {
        var levels = new NumericUpDown { Minimum = 1, Maximum = 6, Value = 3, Width = 80 };
        var contents = WordPopup(L("Table of contents", "目次", "جدول المحتويات"), new TextBlock { Text = L("Heading levels", "見出しレベル", "مستويات العناوين") }, levels,
            Action(L("Insert contents", "目次を挿入", "إدراج المحتويات"), () => Execute(EditorReferencesCommandIds.TableOfContents.Insert, new EditorTocInsertRequest((int)(levels.Value ?? 3), true, true))));
        var caption = new TextBox { Text = L("Figure", "図", "شكل"), Width = 220 }; var title = new TextBox { Width = 300, PlaceholderText = L("Caption text", "図表番号の説明", "نص التسمية التوضيحية") };
        var captions = WordPopup(L("Insert caption", "図表番号を挿入", "إدراج تسمية توضيحية"), new TextBlock { Text = L("Label", "ラベル", "التسمية") }, caption, title,
            Action(L("Insert caption", "図表番号を挿入", "إدراج تسمية توضيحية"), () => Execute(EditorReferencesCommandIds.Captions.InsertCaption, new EditorCaptionInsertRequest(caption.Text, title.Text))));
        return [
            NativeRibbon.Section(L("Table of contents", "目次", "جدول المحتويات"), "index", WordLarge(contents, "index"), WordSmall(Cmd(L("Update contents", "目次を更新", "تحديث المحتويات"), EditorReferencesCommandIds.TableOfContents.Update), "refresh")),
            NativeRibbon.Section(L("Notes", "脚注", "الحواشي"), "footnote", WordLarge(Cmd(L("Insert footnote", "脚注を挿入", "إدراج حاشية سفلية"), EditorReferencesCommandIds.Notes.InsertFootnote), "footnote"), WordLarge(Cmd(L("Insert endnote", "文末脚注を挿入", "إدراج حاشية ختامية"), EditorReferencesCommandIds.Notes.InsertEndnote), "endnote")),
            NativeRibbon.Section(L("Citations", "引用文献", "الاقتباسات"), "citation", WordLarge(WordMenu(L("Sources / citation", "出典／引用", "المصادر والاقتباس"), CitationMenu), "citation"), WordLarge(Action(L("Bibliography", "参考文献", "قائمة المراجع"), () => NativeAction(() => NativeWordAuthoring.InsertBibliography(editor.DocumentHost))), "bibliography")),
            NativeRibbon.Section(L("Captions", "図表番号", "التسميات التوضيحية"), "caption", WordLarge(captions, "caption"), WordLarge(WordMenu(L("Cross-reference", "相互参照", "مرجع تبادلي"), CrossReferenceMenu), "link")),
            NativeRibbon.Section(L("Index", "索引", "الفهرس"), "index", WordLarge(WordMenu(L("Index", "索引", "فهرس"), IndexMenu), "index")),
            NativeRibbon.Section("Zotero", "citation", WordLarge(WordMenu("Zotero", ZoteroMenu), "citation")),
            NativeRibbon.Section(L("Fields", "フィールド", "الحقول"), "refresh", NativeRibbon.Column(WordSmall(Cmd(L("Update all fields", "すべてのフィールドを更新", "تحديث جميع الحقول"), EditorReferencesCommandIds.Fields.UpdateAll), "refresh"), WordSmall(Cmd(L("Update page numbers", "ページ番号を更新", "تحديث أرقام الصفحات"), EditorReferencesCommandIds.Fields.UpdatePageNumbers), "page-number")))];
    }
    private Control[] ViewTools()
    {
        var zoom = new Slider { Name = "NawaWordZoom", Minimum = 25, Maximum = 250, Value = 100, Width = 145, Height = 26 };
        var zoomLabel = new TextBlock { Text = "100%", HorizontalAlignment = HorizontalAlignment.Center, FontSize = 11 };
        zoom.ValueChanged += (_, _) => { editor.DocumentHost.ZoomToPercent((float)zoom.Value); zoomLabel.Text = $"{zoom.Value:0}%"; };
        wordFormattingMarks = new CheckBox { Name = "NawaWordFormattingMarks", Content = L("Formatting marks", "編集記号", "علامات التنسيق"), FontSize = 12, MinHeight = 26 };
        wordFormattingMarks.IsCheckedChanged += (_, _) => { if (!refreshingWordRibbon) { editor.ShowInvisibles = wordFormattingMarks.IsChecked == true; RefreshWordRibbon(); } };
        return [
            NativeRibbon.Section(L("Show", "表示", "إظهار"), "paragraph", wordFormattingMarks),
            NativeRibbon.Section(L("Zoom", "ズーム", "التكبير"), "zoom", NativeRibbon.Column(zoom, zoomLabel), WordLarge(Action("100%", () => { editor.DocumentHost.ZoomToPercent(100); zoom.Value = 100; return Task.CompletedTask; }), "zoom", editing: false)),
            NativeRibbon.Section(L("Page movement", "ページ表示", "عرض الصفحة"), "page-width", WordLarge(Action(L("Page width", "ページ幅", "عرض الصفحة"), () => { editor.ZoomMode = ProEditDocumentZoomMode.PageWidth; return Task.CompletedTask; }), "page-width", editing: false),
                WordLarge(Action(L("Whole page", "ページ全体", "الصفحة كاملة"), () => { editor.ZoomMode = ProEditDocumentZoomMode.WholePage; return Task.CompletedTask; }), "whole-page", editing: false)),
            NativeRibbon.Section(L("Export", "出力", "تصدير"), "export", WordLarge(Action("PDF", ExportPdf), "export", editing: false), WordLarge(Action("Markdown", () => vm.ExportAsync("md")), "export", editing: false), WordLarge(Action("HTML", () => vm.ExportAsync("html")), "export", editing: false))];
    }
}
