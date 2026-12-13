using System.Net;
using System.Text.RegularExpressions;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;

namespace Nawa.Desktop.Views;

public sealed partial class SourceDocumentView
{
    private readonly List<TextBox> sourceEditors = [];
    private Control SourceRibbon()
    {
        var markdown = vm.Kind == "markdown";
        Button Snippet(string label, string before, string after = "", string fallback = "") => Button(label, () => InsertSource(before, after, fallback));
        Control Group(string label, params Control[] controls) => NativeRibbon.Group(label, controls);
        return NativeRibbon.Create(markdown ? "NawaMarkdownRibbon" : "NawaHtmlRibbon", L("Collapse / expand ribbon", "リボンを折りたたむ／展開", "طي الشريط أو توسيعه"),
            NativeRibbon.Tab(L("Home", "ホーム", "الصفحة الرئيسية"),
                Group(L("Text", "文字", "النص"), Snippet(L("Bold", "太字", "عريض"), markdown ? "**" : "<strong>", markdown ? "**" : "</strong>", L("Text", "文字", "نص")),
                    Snippet(L("Italic", "斜体", "مائل"), markdown ? "*" : "<em>", markdown ? "*" : "</em>", L("Text", "文字", "نص")),
                    Snippet(L("Strike", "取り消し線", "يتوسطه خط"), markdown ? "~~" : "<s>", markdown ? "~~" : "</s>", L("Text", "文字", "نص")),
                    Snippet(L("Inline code", "インラインコード", "شيفرة مضمنة"), markdown ? "`" : "<code>", markdown ? "`" : "</code>", "code")),
                Group(L("Paragraph", "段落", "الفقرة"), SourceHeadingMenu(), Snippet(L("Bullets", "箇条書き", "قائمة نقطية"), markdown ? "\n- " : "\n<ul><li>", markdown ? "\n" : "</li></ul>\n", L("List item", "項目", "عنصر")),
                    Snippet(L("Numbering", "番号", "ترقيم"), markdown ? "\n1. " : "\n<ol><li>", markdown ? "\n" : "</li></ol>\n", L("List item", "項目", "عنصر")),
                    Snippet(L("Quote", "引用", "اقتباس"), markdown ? "\n> " : "\n<blockquote>", markdown ? "\n" : "</blockquote>\n", L("Quotation", "引用文", "اقتباس"))),
                Group(L("Editing", "編集", "تحرير"), SourceFindMenu(), Button(L("Undo source", "ソースを元に戻す", "تراجع عن المصدر"), () => { SourceBox().Undo(); return Task.CompletedTask; }), Button(L("Redo source", "ソースをやり直す", "إعادة المصدر"), () => { SourceBox().Redo(); return Task.CompletedTask; }))),
            NativeRibbon.Tab(L("Insert", "挿入", "إدراج"), Group(L("Content", "内容", "المحتوى"),
                Snippet(L("Table", "表", "جدول"), markdown ? "\n| Column 1 | Column 2 |\n| --- | --- |\n| " : "\n<table><thead><tr><th>Column 1</th><th>Column 2</th></tr></thead><tbody><tr><td>", markdown ? " | Value |\n" : "</td><td>Value</td></tr></tbody></table>\n", "Value"),
                Snippet(L("Link", "リンク", "رابط"), markdown ? "[" : "<a href=\"https://example.com\">", markdown ? "](https://example.com)" : "</a>", L("Link text", "リンクの文字", "نص الرابط")),
                Snippet(L("Image", "画像", "صورة"), markdown ? "![" : "<img src=\"image.png\" alt=\"", markdown ? "](image.png)" : "\">", L("Image description", "画像の説明", "وصف الصورة")),
                Snippet(L("Code block", "コードブロック", "كتلة شيفرة"), markdown ? "\n```text\n" : "\n<pre><code>", markdown ? "\n```\n" : "</code></pre>\n", "code"), Snippet(L("Divider", "区切り線", "فاصل"), markdown ? "\n\n---\n\n" : "\n<hr>\n")),
                Group(markdown ? L("Diagrams and math", "図と数式", "المخططات والمعادلات") : L("Page elements", "ページ要素", "عناصر الصفحة"),
                    markdown ? Snippet("Mermaid", "\n```mermaid\n", "\n```\n", "flowchart TD\n    A[Start] --> B[Finish]") : Snippet(L("Section", "セクション", "قسم"), "\n<section>\n", "\n</section>\n", "<h2>Section</h2>\n<p>Content</p>"),
                    markdown ? Snippet(L("Equation", "数式", "معادلة"), "\n$$\n", "\n$$\n", "E = mc^2") : Snippet(L("Button", "ボタン", "زر"), "<button type=\"button\">", "</button>", L("Button", "ボタン", "زر")),
                    markdown ? Snippet(L("Task list", "タスクリスト", "قائمة مهام"), "\n- [ ] ", "\n", L("Task", "タスク", "مهمة")) : Button(L("Page skeleton", "ページのひな形", "هيكل الصفحة"), InsertHtmlSkeleton))),
            NativeRibbon.Tab(L("View", "表示", "عرض"), Group(L("Document mode", "文書の表示", "وضع المستند"),
                Button(L("Source", "ソース", "المصدر"), () => ShowSourceMode(0)), Button(L("Preview", "プレビュー", "معاينة"), () => ShowSourceMode(1)), Button(L("Split", "分割", "تقسيم"), () => ShowSourceMode(2)), Button(L("Formatted", "書式付き", "منسّق"), () => ShowSourceMode(3))),
                SourceLinksGroup(), Group(L("Export", "出力", "تصدير"), Button("DOCX", () => vm.ExportAsync("docx")), Button("PDF", ExportSourcePdf), markdown ? Button("HTML", () => vm.ExportAsync("html")) : Button(L("Text", "テキスト", "نص"), () => vm.ExportAsync("txt")))));
    }
    private Control SourceLinksGroup()
    {
        var group = NativeRibbon.Group(L("Linked documents", "関連文書", "المستندات المرتبطة"),
            Button(L("Graph", "グラフ", "الرسم البياني"), () => ShowMarkdownLinks(false)), Button(L("Backlinks", "バックリンク", "الروابط الواردة"), () => ShowMarkdownLinks(true)));
        group.IsVisible = vm.Kind == "markdown"; return group;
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
        var box = SourceBox(); var original = box.Text ?? ""; var start = Math.Clamp(Math.Min(box.SelectionStart, box.SelectionEnd), 0, original.Length); var end = Math.Clamp(Math.Max(box.SelectionStart, box.SelectionEnd), start, original.Length);
        var text = end == start ? fallback : original[start..end];
        box.SelectedText = before + text + after; box.SelectionStart = start + before.Length; box.SelectionEnd = start + before.Length + text.Length; box.Focus();
        return Task.CompletedTask;
    }
    private Control SourceHeadingMenu()
    {
        var button = new Button { Content = L("Heading", "見出し", "عنوان") };
        button.Flyout = new Flyout { Content = NativeUi.Stack(Enumerable.Range(1, 6).Select(level => (Control)Button(L("Heading ", "見出し ", "عنوان ") + level, () => InsertSource(vm.Kind == "markdown" ? "\n" + new string('#', level) + " " : "\n<h" + level + ">", vm.Kind == "markdown" ? "\n" : "</h" + level + ">\n", L("Heading", "見出し", "عنوان")))).ToArray()) };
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
