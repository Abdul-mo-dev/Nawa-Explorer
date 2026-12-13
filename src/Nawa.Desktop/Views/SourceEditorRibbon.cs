using System.Net;
using System.Text.RegularExpressions;
using System.Runtime.CompilerServices;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Media;
using Nawa.Presentation.ViewModels;

namespace Nawa.Desktop.Views;

public sealed partial class SourceDocumentView
{
    private readonly List<TextBox> sourceEditors = [];
    private readonly List<(Button Button, int Mode)> sourceModeButtons = [];
    private static readonly ConditionalWeakTable<DocumentTabViewModel, NativeRibbon.State> RibbonStates = new();
    private Control SourceRibbon()
    {
        var markdown = vm.Kind == "markdown";
        Button Snippet(string label, string icon, string before, string after = "", string fallback = "", bool large = false)
        {
            var button = Button(label, () => icon switch
            {
                "bullets" => FormatSource(editor => editor.ToggleBullet(), before, after, fallback),
                "numbering" => FormatSource(editor => editor.ToggleNumbering(), before, after, fallback),
                "quote" => FormatSource(editor => editor.ToggleQuote(), before, after, fallback),
                _ => InsertSource(before, after, fallback)
            });
            return large ? NativeRibbon.Large(button, icon) : NativeRibbon.Small(button, icon);
        }
        var bold = NativeRibbon.Icon(Button(L("Bold", "太字", "عريض"), () => FormatSource(editor => editor.ToggleBold(), markdown ? "**" : "<strong>", markdown ? "**" : "</strong>", L("Text", "文字", "نص"))), "bold");
        var italic = NativeRibbon.Icon(Button(L("Italic", "斜体", "مائل"), () => FormatSource(editor => editor.ToggleItalic(), markdown ? "*" : "<em>", markdown ? "*" : "</em>", L("Text", "文字", "نص"))), "italic");
        var strike = NativeRibbon.Icon(Button(L("Strike", "取り消し線", "يتوسطه خط"), () => FormatSource(editor => editor.ToggleStrikethrough(), markdown ? "~~" : "<s>", markdown ? "~~" : "</s>", L("Text", "文字", "نص"))), "strike");
        var inlineCode = NativeRibbon.Icon(Button(L("Inline code", "インラインコード", "شيفرة مضمنة"), () => InsertSource(markdown ? "`" : "<code>", markdown ? "`" : "</code>", "code")), "code");
        bold.Name = "NawaSourceBold"; italic.Name = "NawaSourceItalic"; strike.Name = "NawaSourceStrike"; inlineCode.Name = "NawaSourceInlineCode";
        var ribbon = NativeRibbon.Create(markdown ? "NawaMarkdownRibbon" : "NawaHtmlRibbon", L("Collapse / expand ribbon", "リボンを折りたたむ／展開", "طي الشريط أو توسيعه"), RibbonStates.GetValue(vm, _ => new()),
            NativeRibbon.Tab(L("Home", "ホーム", "الصفحة الرئيسية"),
                NativeRibbon.AiGroup(vm),
                NativeRibbon.Section(L("Document", "文書", "المستند"), "source", SourceModeButton(1, "preview", true), NativeRibbon.Column(SourceModeButton(0, "source"), SourceModeButton(2, "split"))),
                NativeRibbon.Section(L("Text", "文字", "النص"), "bold", NativeRibbon.Column(NativeRibbon.Small((Button)SourceHeadingMenu(), "heading"), NativeRibbon.Row(bold, italic, strike, inlineCode))),
                NativeRibbon.Section(L("Paragraph", "段落", "الفقرة"), "bullets", NativeRibbon.Column(
                    Snippet(L("Bullets", "箇条書き", "قائمة نقطية"), "bullets", markdown ? "\n- " : "\n<ul><li>", markdown ? "\n" : "</li></ul>\n", L("List item", "項目", "عنصر")),
                    Snippet(L("Numbering", "番号", "ترقيم"), "numbering", markdown ? "\n1. " : "\n<ol><li>", markdown ? "\n" : "</li></ol>\n", L("List item", "項目", "عنصر")),
                    Snippet(L("Quote", "引用", "اقتباس"), "quote", markdown ? "\n> " : "\n<blockquote>", markdown ? "\n" : "</blockquote>\n", L("Quotation", "引用文", "اقتباس")))),
                NativeRibbon.Section(L("Editing", "編集", "تحرير"), "search", NativeRibbon.Column(NativeRibbon.Small((Button)SourceFindMenu(), "search"),
                    NativeRibbon.Row(NativeRibbon.Icon(Button(L("Undo source", "ソースを元に戻す", "تراجع عن المصدر"), async () => { await SourceHistoryAsync(false); }), "undo"), NativeRibbon.Icon(Button(L("Redo source", "ソースをやり直す", "إعادة المصدر"), async () => { await SourceHistoryAsync(true); }), "redo"))))),
            NativeRibbon.Tab(L("Insert", "挿入", "إدراج"),
                HtmlToolsGroup(),
                NativeRibbon.Section(L("Table", "表", "جدول"), "table", NativeRibbon.Large(SourceTableMenu(), "table")),
                NativeRibbon.Section(L("Illustrations", "図", "الرسوم التوضيحية"), "image", NativeRibbon.Large(SourceImageMenu(), "image"),
                    markdown ? Snippet("Mermaid", "diagram", "\n```mermaid\n", "\n```\n", "flowchart TD\n    A[Start] --> B[Finish]", true) : Snippet(L("Section", "セクション", "قسم"), "section", "\n<section>\n", "\n</section>\n", "<h2>Section</h2>\n<p>Content</p>", true)),
                NativeRibbon.Section(L("Content", "内容", "المحتوى"), "code", NativeRibbon.Column(
                    NativeRibbon.Small(SourceLinkMenu(), "link"),
                    Snippet(L("Code block", "コードブロック", "كتلة شيفرة"), "code", markdown ? "\n```text\n" : "\n<pre><code>", markdown ? "\n```\n" : "</code></pre>\n", "code"),
                    Snippet(L("Divider", "区切り線", "فاصل"), "divider", markdown ? "\n\n---\n\n" : "\n<hr>\n"))),
                NativeRibbon.Section(markdown ? L("Symbols", "記号", "الرموز") : L("Page elements", "ページ要素", "عناصر الصفحة"), markdown ? "equation" : "section", NativeRibbon.Column(
                    markdown ? Snippet(L("Equation", "数式", "معادلة"), "equation", "\n$$\n", "\n$$\n", "E = mc^2") : Snippet(L("Button", "ボタン", "زر"), "button", "<button type=\"button\">", "</button>", L("Button", "ボタン", "زر")),
                    markdown ? Snippet(L("Task list", "タスクリスト", "قائمة مهام"), "task-list", "\n- [ ] ", "\n", L("Task", "タスク", "مهمة")) : NativeRibbon.Small(Button(L("Page skeleton", "ページのひな形", "هيكل الصفحة"), InsertHtmlSkeleton), "html")))),
            NativeRibbon.Tab(L("View", "表示", "عرض"),
                NativeRibbon.Section(L("Document mode", "文書の表示", "وضع المستند"), "preview", SourceModeButton(0, "source", true), SourceModeButton(1, "preview", true), NativeRibbon.Column(SourceModeButton(2, "split"), SourceModeButton(3, "format"))),
                SourceLinksGroup(), NativeRibbon.Section(L("Preview", "プレビュー", "معاينة"), "settings", NativeRibbon.Large(PreviewOptions(), "settings")),
                NativeRibbon.Section(L("Export", "出力", "تصدير"), "download", NativeRibbon.Large(Button("PDF", ExportSourcePdf), "pdf"), NativeRibbon.Column(NativeRibbon.Small(Button("DOCX", () => vm.ExportAsync("docx")), "docx"), markdown ? NativeRibbon.Small(Button("HTML", () => vm.ExportAsync("html")), "html") : NativeRibbon.Small(Button(L("Text", "テキスト", "نص"), () => vm.ExportAsync("txt")), "text")))));
        RefreshSourceModeButtons(); return ribbon;
    }
    private Control SourceLinksGroup()
    {
        var group = NativeRibbon.Section(L("Linked documents", "関連文書", "المستندات المرتبطة"), "graph",
            NativeRibbon.Large(Button(L("Graph", "グラフ", "الرسم البياني"), () => ShowMarkdownLinks(false)), "graph"), NativeRibbon.Small(SourceOutlineMenu(), "outline"), NativeRibbon.Small(Button(L("Backlinks", "バックリンク", "الروابط الواردة"), () => ShowMarkdownLinks(true)), "backlinks"));
        group.IsVisible = vm.Kind == "markdown"; return group;
    }
    private Button SourceModeButton(int mode, string icon, bool large = false)
    {
        var label = mode switch { 0 => L("Source", "ソース", "المصدر"), 1 => L("Preview", "プレビュー", "معاينة"), 2 => L("Split", "分割", "تقسيم"), _ => L("Formatted", "書式付き", "منسّق") };
        var button = Button(label, () => ShowSourceMode(mode)); button.Name = "NawaSourceMode" + mode + "_" + sourceModeButtons.Count;
        sourceModeButtons.Add((button, mode)); return large ? NativeRibbon.Large(button, icon) : NativeRibbon.Small(button, icon);
    }
    private void RefreshSourceModeButtons()
    { foreach (var (button, mode) in sourceModeButtons) button.Classes.Set("ribbon-checked", tabs.SelectedIndex == mode); }
    private Button PreviewOptions()
    {
        var remoteCheck = new CheckBox { Name = "NawaPreviewRemoteContent", Content = L("Load remote content", "外部コンテンツを読み込む", "تحميل المحتوى البعيد"), IsChecked = remote };
        remoteControls.Add(remoteCheck); remoteCheck.IsCheckedChanged += (_, _) => ChangeOptions(remoteCheck.IsChecked == true, scripts);
        var controls = NativeUi.Stack(remoteCheck);
        if (vm.Kind == "html")
        {
            var scriptCheck = new CheckBox { Name = "NawaPreviewScripts", Content = L("Run document scripts", "文書のスクリプトを実行", "تشغيل نصوص المستند البرمجية"), IsChecked = scripts };
            scriptControls.Add(scriptCheck); scriptCheck.IsCheckedChanged += (_, _) => ChangeOptions(remote, scriptCheck.IsChecked == true); controls.Children.Add(scriptCheck);
            controls.Children.Add(new TextBlock { Text = L("Scripts and remote requests are off by default. Saved documents may load local assets only from their own folder; unsaved documents have no local asset base. Preview is limited to 2 MB including assets.", "スクリプトと外部通信は初期状態では無効です。保存済み文書は自身のフォルダー内の素材のみ読み込み、未保存文書にはローカル素材の基準フォルダーがありません。素材込みのプレビュー上限は 2 MB です。", "تكون النصوص البرمجية والطلبات البعيدة معطّلة افتراضيًا. تقرأ المستندات المحفوظة الأصول من مجلدها فقط، ولا تملك المستندات غير المحفوظة أساسًا محليًا للأصول. حد المعاينة مع الأصول 2 ميجابايت."), TextWrapping = TextWrapping.Wrap, MaxWidth = 360, FontSize = 12 });
            openPreviewLink = Button(L("Open selected link", "選択したリンクを開く", "فتح الرابط المحدد"), () => { if (selectedPreviewLink is not null && vm.OpenLink.CanExecute(selectedPreviewLink)) vm.OpenLink.Execute(selectedPreviewLink); return Task.CompletedTask; });
            openPreviewLink.IsEnabled = selectedPreviewLink is not null; controls.Children.Add(openPreviewLink);
        }
        else controls.Children.Add(new TextBlock { Text = L("PDF preserves the native preview with selectable text, diagrams, equations and vector drawing.", "PDF はネイティブのプレビューを選択可能な文字、図、数式、ベクター描画で保持します。", "يحفظ PDF المعاينة الأصلية بنص قابل للتحديد ومخططات ومعادلات ورسومات متجهة."), TextWrapping = TextWrapping.Wrap, MaxWidth = 360, FontSize = 12 });
        return new Button { Name = "NawaSourcePreviewOptions", Content = L("Preview options", "プレビュー設定", "خيارات المعاينة"), Flyout = new Flyout { Content = controls } };
    }
    private Task ShowMarkdownLinks(bool backlinks) { tabs.SelectedIndex = 4; ActivateTab(); linksView?.SelectBacklinks(backlinks); return Task.CompletedTask; }
    private Task ShowSourceMode(int index) { tabs.SelectedIndex = index; ActivateTab(); return Task.CompletedTask; }
    private TextBox SourceBox()
    {
        if (vm.GetEditorDraft(FormattedDraftKey).Length > 0) throw new InvalidOperationException(L("Apply or discard the formatted draft before editing source.", "ソースを編集する前に書式の下書きを適用または破棄してください。", "طبّق المسودة المنسقة أو تجاهلها قبل تحرير المصدر."));
        if (tabs.SelectedIndex is not (0 or 2)) { tabs.SelectedIndex = 0; ActivateTab(); }
        var box = tabs.SelectedIndex == 2 ? sourceEditors.Last() : sourceEditors.First();
        if (box.IsReadOnly || !vm.CanSave) throw new InvalidOperationException(L("This document is read-only.", "この文書は読み取り専用です。", "هذا المستند للقراءة فقط."));
        return box;
    }
    private Task InsertSource(string before, string after = "", string fallback = "")
    {
        if (vm.Kind == "html" && tabs.SelectedIndex is 1 or 2 && selectedHtmlElement is { } element)
        {
            CommitHtmlEdit(Nawa.Documents.HtmlElementEditing.InsertAfter(vm.Content, element, before + fallback + after));
            foreach (var inspector in htmlInspectors) inspector.Refresh(element.Start); return Task.CompletedTask;
        }
        if (tabs.SelectedIndex == 3 && markdownComposer is not null && markdownComposer.ActiveSourceEditor is null)
        { markdownComposer.AppendBlock(before + fallback + after); return Task.CompletedTask; }
        var box = tabs.SelectedIndex == 3 && markdownComposer?.ActiveSourceEditor is { } raw ? raw : SourceBox(); var original = box.Text ?? ""; var start = Math.Clamp(Math.Min(box.SelectionStart, box.SelectionEnd), 0, original.Length); var end = Math.Clamp(Math.Max(box.SelectionStart, box.SelectionEnd), start, original.Length);
        var text = end == start ? fallback : original[start..end];
        box.SelectedText = before + text + after; box.SelectionStart = start + before.Length; box.SelectionEnd = start + before.Length + text.Length; box.Focus();
        return Task.CompletedTask;
    }
    private Control SourceHeadingMenu()
    {
        var button = new Button { Content = L("Heading", "見出し", "عنوان") };
        button.Flyout = new Flyout { Content = NativeUi.Stack(Enumerable.Range(1, 6).Select(level => (Control)Button(L("Heading ", "見出し ", "عنوان ") + level, () => FormatSource(editor => editor.SetHeading(level), vm.Kind == "markdown" ? "\n" + new string('#', level) + " " : "\n<h" + level + ">", vm.Kind == "markdown" ? "\n" : "</h" + level + ">\n", L("Heading", "見出し", "عنوان")))).ToArray()) };
        return button;
    }
    private Control SourceFindMenu()
    {
        var find = new TextBox { MinWidth = 280, PlaceholderText = L("Find", "検索", "بحث") }; var replace = new TextBox { MinWidth = 280, PlaceholderText = L("Replace with", "置換後", "استبدال بـ") };
        var matchCase = new CheckBox { Content = L("Match case", "大文字と小文字を区別", "مطابقة حالة الأحرف") };
        var result = new TextBlock();
        return new Button { Content = L("Find / replace", "検索／置換", "البحث والاستبدال"), Flyout = new Flyout { Content = NativeUi.Stack(find, replace, matchCase, result,
            Button(L("Find next", "次を検索", "البحث عن التالي"), () =>
            {
                var box = SourceBox(); var text = box.Text ?? ""; var query = find.Text ?? ""; if (query.Length == 0) return Task.CompletedTask;
                var comparison = matchCase.IsChecked == true ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
                var index = text.IndexOf(query, Math.Clamp(Math.Max(box.SelectionStart, box.SelectionEnd), 0, text.Length), comparison); if (index < 0) index = text.IndexOf(query, comparison);
                if (index >= 0) { box.SelectionStart = index; box.SelectionEnd = index + query.Length; box.Focus(); result.Text = ""; } else result.Text = L("No match", "一致する文字列はありません", "لا توجد مطابقة");
                return Task.CompletedTask;
            }), Button(L("Replace all", "すべて置換", "استبدال الكل"), () =>
            {
                var box = SourceBox(); var query = find.Text ?? ""; if (query.Length == 0) return Task.CompletedTask;
                var text = box.Text ?? ""; var updated = text.Replace(query, replace.Text ?? "", matchCase.IsChecked == true ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase);
                box.SelectAll(); box.SelectedText = updated; return Task.CompletedTask;
            })) } };
    }
    private Task InsertHtmlSkeleton()
    {
        if (!string.IsNullOrWhiteSpace(vm.Content) && !Regex.IsMatch(vm.Content, @"^\s*(?:<!doctype[^>]*>\s*)?<html[^>]*>\s*<head>[\s\S]*?</head>\s*<body>\s*</body>\s*</html>\s*$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1)))
            throw new InvalidOperationException(L("A page skeleton can only replace an empty document.", "ページのひな形は空の文書にのみ挿入できます。", "يمكن إدراج هيكل الصفحة في مستند فارغ فقط."));
        var box = SourceBox(); box.SelectAll(); box.SelectedText = "<!doctype html>\n<html lang=\"" + vm.Text.Language + "\"><head><meta charset=\"utf-8\"><meta name=\"viewport\" content=\"width=device-width,initial-scale=1\"><title>" + WebUtility.HtmlEncode(vm.Title) + "</title></head>\n<body>\n<main>\n<h1>" + WebUtility.HtmlEncode(L("New page", "新しいページ", "صفحة جديدة")) + "</h1>\n<p></p>\n</main>\n</body></html>\n";
        return Task.CompletedTask;
    }
    private Task ExportSourcePdf() => ExportPdfAsync();
}
