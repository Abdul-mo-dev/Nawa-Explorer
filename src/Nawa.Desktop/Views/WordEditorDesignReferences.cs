using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Media;
using Nawa.Documents;
using ProEdit.Documents;
using ProEdit.Editing;

namespace Nawa.Desktop.Views;

public sealed partial class WordEditorView
{
    private Button WordMenu(string label, Func<Control> content)
    {
        var flyout = new Flyout { Placement = PlacementMode.Bottom };
        var button = new Button { Content = label, Flyout = flyout };
        flyout.Opening += (_, _) =>
        {
            if (!loaded) return;
            try { flyout.Content = new ScrollViewer { Content = content(), MaxHeight = 560, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Auto }; }
            catch (Exception error) { vm.ReportError(error); }
        };
        return button;
    }
    private Control ThemeMenu()
    {
        var themes = new ComboBox { ItemsSource = OfficeThemePresets.All.Select(theme => theme.Name).ToArray(), SelectedIndex = 0, MinWidth = 240 };
        var heading = new TextBox { Text = OfficeThemePresets.All[0].HeadingFont, Width = 240 }; var bodyFont = new TextBox { Text = OfficeThemePresets.All[0].BodyFont, Width = 240 }; var eastAsia = new TextBox { Text = "Yu Gothic", Width = 240 };
        OfficeThemePreset Selected() => OfficeThemePresets.All[Math.Clamp(themes.SelectedIndex, 0, OfficeThemePresets.All.Count - 1)];
        themes.SelectionChanged += (_, _) => { var theme = Selected(); heading.Text = theme.HeadingFont; bodyFont.Text = theme.BodyFont; eastAsia.Text = theme.EastAsianFont; };
        var gallery = new UniformGrid { Columns = 2 };
        foreach (var preset in OfficeThemePresets.All)
        {
            var swatches = new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal, Spacing = 2 };
            foreach (var color in preset.Colors.Where(color => color.Key.StartsWith("accent", StringComparison.Ordinal)).Select(color => color.Value))
                swatches.Children.Add(new Border { Width = 16, Height = 12, Background = Brush.Parse("#" + color) });
            var tile = Action(preset.Name, () => NativeAction(() => NativeWordAuthoring.ApplyTheme(editor.DocumentHost, preset.Id)));
            tile.Content = NativeUi.Stack(new TextBlock { Text = preset.Name, FontSize = 16, FontFamily = new FontFamily(preset.HeadingFont) }, swatches);
            tile.Margin = new Avalonia.Thickness(3); tile.Classes.Add("ribbon-gallery-item"); ToolTip.SetTip(tile, preset.Name); gallery.Children.Add(tile);
        }
        return NativeUi.Stack(gallery, new TextBlock { Text = L("Theme preset", "テーマのプリセット", "إعداد النسق") }, themes,
            NativeUi.Row(Action(L("Apply theme", "テーマを適用", "تطبيق النسق"), () => NativeAction(() => NativeWordAuthoring.ApplyTheme(editor.DocumentHost, Selected().Id))),
                Action(L("Colors only", "配色のみ", "الألوان فقط"), () => NativeAction(() => NativeWordAuthoring.ApplyTheme(editor.DocumentHost, Selected().Id, fonts: false)))),
            new TextBlock { Text = L("Heading font", "見出しのフォント", "خط العناوين") }, heading, new TextBlock { Text = L("Body font", "本文のフォント", "خط النص") }, bodyFont,
            new TextBlock { Text = L("East Asian font", "東アジアのフォント", "خط شرق آسيا") }, eastAsia,
            Action(L("Apply font pair", "フォントの組み合わせを適用", "تطبيق زوج الخطوط"), () => NativeAction(() => NativeWordAuthoring.ApplyFonts(editor.DocumentHost, heading.Text ?? "", bodyFont.Text ?? "", eastAsia.Text ?? ""))),
            new TextBlock { Text = L("Themes update document defaults and built-in styles. Explicit character formatting can override a theme; unavailable fonts use fallback fonts.", "テーマは文書の既定値と組み込みスタイルを更新します。文字に直接設定した書式はテーマより優先されます。利用できないフォントは代替フォントになります。", "تحدّث الأنساق الإعدادات الافتراضية والأنماط المضمنة. قد يتجاوز تنسيق الأحرف المباشر النسق، وتُستخدم خطوط بديلة عند غياب الخط."), TextWrapping = TextWrapping.Wrap, MaxWidth = 430 });
    }
    private Control WatermarkMenu()
    {
        var text = new TextBox { Text = L("DRAFT", "下書き", "مسودة"), MaxLength = 200, MinWidth = 300 }; var diagonal = new CheckBox { Content = L("Diagonal", "斜め", "قطري"), IsChecked = true };
        var size = new NumericUpDown { Value = 48, Minimum = 8, Maximum = 120, Width = 100 }; var color = new TextBox { Text = "#C7CBD1", Width = 120 };
        var presets = new ComboBox { ItemsSource = new[] { L("Draft", "下書き", "مسودة"), L("Confidential", "機密", "سري"), L("Sample", "サンプル", "عينة"), L("Do not copy", "コピー禁止", "ممنوع النسخ") }, SelectedIndex = 0, MinWidth = 240 };
        presets.SelectionChanged += (_, _) => text.Text = presets.SelectedItem?.ToString();
        return NativeUi.Stack(presets, text, diagonal, NativeUi.Row(new TextBlock { Text = L("Size (pt)", "サイズ（pt）", "الحجم (نقطة)") }, size, color),
            Action(L("Apply watermark", "透かしを適用", "تطبيق العلامة المائية"), () => NativeAction(() => NativeWordAuthoring.SetWatermark(editor.DocumentHost, text.Text ?? "", diagonal.IsChecked == true, (float)(size.Value ?? 48), color.Text ?? "#C7CBD1"))),
            Action(L("Remove Nawa watermark", "Nawa の透かしを削除", "إزالة علامة Nawa المائية"), () => NativeAction(() => NativeWordAuthoring.SetWatermark(editor.DocumentHost, ""))));
    }
    private Control PageBorderMenu()
    {
        var color = new TextBox { Text = "#64748B", Width = 120 }; var width = new NumericUpDown { Minimum = .5m, Maximum = 20, Increment = .5m, Value = 1, Width = 100 };
        return NativeUi.Stack(new TextBlock { Text = L("Border color and width (px)", "罫線の色と太さ（px）", "لون الحد وعرضه (بكسل)") }, NativeUi.Row(color, width),
            Action(L("Apply page border", "ページ罫線を適用", "تطبيق حدود الصفحة"), () => NativeAction(() => NativeWordAuthoring.SetPageBorder(editor.DocumentHost, true, OfficeThemePresets.Color(color.Text ?? ""), (float)(width.Value ?? 1)))),
            Action(L("Remove page border", "ページ罫線を削除", "إزالة حدود الصفحة"), () => NativeAction(() => NativeWordAuthoring.SetPageBorder(editor.DocumentHost, false, OfficeThemePresets.Color("#000000")))));
    }
    private Control CitationMenu()
    {
        var choices = new ComboBox { MinWidth = 370 }; var tag = new TextBox { Width = 200, MaxLength = 80 }; var kind = new ComboBox { ItemsSource = new[] { "Book", "JournalArticle", "InternetSite", "Report", "Misc" }, SelectedIndex = 0, MinWidth = 200 };
        var author = new TextBox { MinWidth = 370 }; var title = new TextBox { MinWidth = 370 }; var year = new TextBox { Width = 120 }; var publisher = new TextBox { MinWidth = 370 }; var url = new TextBox { MinWidth = 370 };
        string? editing = null;
        void Load(string? id)
        {
            var source = id is null ? null : editor.DocumentHost.Document.CitationSources.FindByTag(id); editing = source?.Tag;
            tag.Text = source?.Tag ?? "Source" + (editor.DocumentHost.Document.CitationSources.Sources.Count + 1); kind.SelectedItem = source?.SourceType ?? "Book";
            author.Text = source?.GetField("Author") ?? ""; title.Text = source?.GetField("Title") ?? ""; year.Text = source?.GetField("Year") ?? ""; publisher.Text = source?.GetField("Publisher") ?? ""; url.Text = source?.GetField("URL") ?? "";
        }
        choices.ItemsSource = editor.DocumentHost.Document.CitationSources.Sources.Select(source => source.Tag).ToArray(); choices.SelectionChanged += (_, _) => Load(choices.SelectedItem as string); Load(null);
        Control Field(string label, Control value) => NativeUi.Stack(new TextBlock { Text = label }, value);
        return NativeUi.Stack(choices, Action(L("New source", "出典を追加", "مصدر جديد"), () => { choices.SelectedIndex = -1; Load(null); return Task.CompletedTask; }),
            NativeUi.Row(Field(L("Tag", "タグ", "الوسم"), tag), Field(L("Type", "種類", "النوع"), kind)), Field(L("Author", "著者", "المؤلف"), author), Field(L("Title", "タイトル", "العنوان"), title),
            Field(L("Year", "年", "السنة"), year), Field(L("Publisher", "発行元", "الناشر"), publisher), Field("URL", url),
            Action(L("Save source", "出典を保存", "حفظ المصدر"), async () =>
            {
                var source = new CitationSource { Tag = tag.Text ?? "", SourceType = kind.SelectedItem?.ToString() ?? "Book", Guid = Guid.NewGuid().ToString("B") };
                foreach (var (key, value) in new[] { ("Author", author.Text), ("Title", title.Text), ("Year", year.Text), ("Publisher", publisher.Text), ("URL", url.Text) }) source.SetField(key, value ?? "");
                await NativeAction(() => NativeWordAuthoring.SaveCitationSource(editor.DocumentHost, source, editing == source.Tag));
                choices.ItemsSource = editor.DocumentHost.Document.CitationSources.Sources.Select(item => item.Tag).ToArray(); choices.SelectedItem = source.Tag;
            }),
            Action(L("Insert citation", "引用を挿入", "إدراج اقتباس"), () => NativeAction(() => NativeWordAuthoring.InsertCitation(editor.DocumentHost, tag.Text ?? ""))),
            new TextBlock { Text = L("Sources are stored in this document. Native field display uses basic author/year references; review the final citation style.", "出典はこの文書に保存されます。ネイティブ表示は著者・年の簡易形式です。最終的な引用形式を確認してください。", "تُحفظ المصادر داخل هذا المستند. يستخدم العرض الأصلي مراجع مبسطة للمؤلف والسنة؛ راجع نمط الاقتباس النهائي."), TextWrapping = TextWrapping.Wrap, MaxWidth = 420 });
    }
    private Control IndexMenu()
    {
        var term = new TextBox { Text = CaptureSelection()?["text"]?.GetValue<string>() ?? "", MinWidth = 300, MaxLength = 200 };
        return NativeUi.Stack(new TextBlock { Text = L("Index entry", "索引項目", "مدخل الفهرس") }, term,
            Action(L("Mark entry after selection", "選択範囲の後に索引を登録", "وضع علامة بعد التحديد"), () => NativeAction(() => NativeWordAuthoring.MarkIndexEntry(editor.DocumentHost, term.Text ?? ""))),
            Action(L("Insert index", "索引を挿入", "إدراج الفهرس"), () => NativeAction(() => NativeWordAuthoring.InsertIndex(editor.DocumentHost))));
    }
    private Control CrossReferenceMenu()
    {
        var name = new TextBox { MinWidth = 240, PlaceholderText = L("Bookmark name", "ブックマーク名", "اسم الإشارة المرجعية") };
        var bookmarks = new ComboBox { ItemsSource = NativeWordEditingActions.Paragraphs(editor.DocumentHost.Document).SelectMany(paragraph => paragraph.Inlines).OfType<BookmarkStartInline>().Select(bookmark => bookmark.Name).Distinct().ToArray(), MinWidth = 240, SelectedIndex = 0 };
        var page = new CheckBox { Content = L("Reference page number", "ページ番号を参照", "الإشارة إلى رقم الصفحة") };
        return NativeUi.Stack(name, Action(L("Insert bookmark", "ブックマークを挿入", "إدراج إشارة مرجعية"), async () => { await NativeAction(() => NativeWordAuthoring.InsertBookmark(editor.DocumentHost, name.Text ?? "")); bookmarks.ItemsSource = NativeWordEditingActions.Paragraphs(editor.DocumentHost.Document).SelectMany(paragraph => paragraph.Inlines).OfType<BookmarkStartInline>().Select(bookmark => bookmark.Name).Distinct().ToArray(); bookmarks.SelectedItem = name.Text; }), bookmarks, page,
            Action(L("Insert cross-reference", "相互参照を挿入", "إدراج مرجع تبادلي"), () => Execute(EditorInsertCommandIds.Links.CrossReference, new EditorCrossReferenceInsertRequest(bookmarks.SelectedItem?.ToString(), page.IsChecked == true, true))));
    }
}
