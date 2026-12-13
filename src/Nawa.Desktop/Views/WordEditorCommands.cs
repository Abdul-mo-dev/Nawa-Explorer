using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Nawa.Documents;
using ProEdit.Documents;
using ProEdit.Editing;

namespace Nawa.Desktop.Views;

public sealed partial class WordEditorView
{
    private Button WordPopup(string label, params Control[] content) => new() { Content = label, Flyout = new Flyout { Content = NativeUi.Stack(content), Placement = PlacementMode.Bottom } };

    private Control[] Insert()
    {
        var rows = new NumericUpDown { Minimum = 1, Maximum = 100, Value = 3, Width = 84, ShowButtonSpinner = false };
        var columns = new NumericUpDown { Minimum = 1, Maximum = 30, Value = 3, Width = 84, ShowButtonSpinner = false };
        AutomationProperties.SetName(rows, L("Rows", "行数", "الصفوف")); AutomationProperties.SetName(columns, L("Columns", "列数", "الأعمدة"));
        var table = new Button { Content = L("Table", "表", "جدول"), Name = "NawaWordInsertTable" };
        var grid = new UniformGrid { Columns = 8, Rows = 5, HorizontalAlignment = HorizontalAlignment.Left };
        var tableHint = new TextBlock { Text = L("Insert table", "表の挿入", "إدراج جدول"), FontWeight = FontWeight.SemiBold };
        var cells = new List<(Button Button, int Row, int Column)>();
        for (var row = 1; row <= 5; row++) for (var column = 1; column <= 8; column++)
        {
            var rowCount = row; var columnCount = column;
            var cell = Action($"{column} × {row}", async () => { await Execute(EditorInsertCommandIds.Tables.InsertTable, new EditorTableInsertRequest(rowCount, columnCount)); table.Flyout?.Hide(); });
            cell.Content = null; cell.Width = cell.Height = 22; cell.MinHeight = cell.MinWidth = 22; cell.Padding = new(0); cell.Margin = new(1); cell.BorderThickness = new(1); cell.BorderBrush = Brushes.Gray;
            ToolTip.SetTip(cell, $"{column} × {row}");
            cell.PointerEntered += (_, _) => { tableHint.Text = $"{columnCount} × {rowCount}"; foreach (var item in cells) item.Button.Classes.Set("ribbon-checked", item.Row <= rowCount && item.Column <= columnCount); };
            cells.Add((cell, row, column)); grid.Children.Add(cell);
        }
        table.Flyout = new Flyout { Content = NativeUi.Stack(tableHint, grid,
            new TextBlock { Text = L("Rows × columns", "行 × 列", "صفوف × أعمدة") }, NativeUi.Row(rows, columns),
            Action(L("Insert", "挿入", "إدراج"), async () => { await Execute(EditorInsertCommandIds.Tables.InsertTable, new EditorTableInsertRequest((int)(rows.Value ?? 3), (int)(columns.Value ?? 3))); table.Flyout?.Hide(); })) };
        var link = new TextBox { PlaceholderText = "https://", Width = 280 };
        var linkButton = WordPopup(L("Link", "リンク", "رابط"), link, Action(L("Insert link", "リンクを挿入", "إدراج رابط"), async () =>
        {
            if (!Uri.TryCreate(link.Text, UriKind.Absolute, out var uri) || uri.Scheme is not ("https" or "http" or "mailto")) throw new ArgumentException(L("Enter a web or email address.", "Web またはメールのアドレスを入力してください。", "أدخل عنوان ويب أو بريد إلكتروني."));
            await Execute(EditorInsertCommandIds.Links.Hyperlink, new EditorHyperlinkInsertRequest(uri.ToString(), null, null, null));
        }));
        return [
            NativeRibbon.Section(L("Pages", "ページ", "الصفحات"), "page-break", WordLarge(Cmd(L("Page break", "改ページ", "فاصل صفحة"), EditorInsertCommandIds.Pages.PageBreak), "page-break")),
            NativeRibbon.Section(L("Tables", "表", "الجداول"), "table", WordLarge(table, "table")),
            NativeRibbon.Section(L("Illustrations", "図", "الرسوم التوضيحية"), "image", WordLarge(Action(L("Picture", "画像", "صورة"), InsertImage), "image"),
                WordSmall(Action(L("Picture properties", "画像のプロパティ", "خصائص الصورة"), PictureProperties), "settings", available: () => NativeWordEditingActions.Images(editor.DocumentHost.Document).Count > 0)),
            NativeRibbon.Section(L("Links", "リンク", "الروابط"), "link", WordLarge(linkButton, "link"), WordLarge(WordMenu(L("Cross-reference", "相互参照", "مرجع تبادلي"), CrossReferenceMenu), "citation")),
            NativeRibbon.Section(L("Header & footer", "ヘッダーとフッター", "الرأس والتذييل"), "header", WordLarge(HeaderFooterButton(false), "header"), WordLarge(HeaderFooterButton(true), "footer"),
                WordLarge(Cmd(L("Page number", "ページ番号", "رقم الصفحة"), EditorInsertCommandIds.HeaderFooter.PageNumber, new EditorPageNumberInsertRequest(true, true)), "page-number")),
            NativeRibbon.Section(L("Text & symbols", "テキストと記号", "النص والرموز"), "equation", WordLarge((Button)EquationTools(), "equation"), WordLarge((Button)ContentControlTools(), "paragraph"))];
    }

    private Button HeaderFooterButton(bool footer)
    {
        var title = footer ? L("Footer", "フッター", "تذييل الصفحة") : L("Header", "ヘッダー", "رأس الصفحة");
        var input = new TextBox { MinWidth = 300, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, PlaceholderText = title };
        var button = new Button { Content = title };
        button.Flyout = new Flyout { Content = NativeUi.Stack(input, Action(L("Apply", "適用", "تطبيق"), async () =>
        {
            await Execute(footer ? EditorInsertCommandIds.HeaderFooter.Footer : EditorInsertCommandIds.HeaderFooter.Header, new EditorHeaderFooterUpdateRequest(new Block[] { new ParagraphBlock(input.Text ?? "") }));
            button.Flyout?.Hide();
        })) }; return button;
    }

    private Control[] LayoutTools() => [
        NativeRibbon.Section(L("Page setup", "ページ設定", "إعداد الصفحة"), "margins",
            WordLarge(WordPopup(L("Margins", "余白", "الهوامش"),
                Cmd(L("Normal margins", "標準の余白", "هوامش عادية"), EditorLayoutCommandIds.PageSetup.Margins, new EditorPageMarginsRequest(96, 96, 96, 96)),
                Cmd(L("Narrow margins", "狭い余白", "هوامش ضيقة"), EditorLayoutCommandIds.PageSetup.Margins, new EditorPageMarginsRequest(48, 48, 48, 48))), "margins"),
            WordLarge(WordPopup(L("Orientation", "印刷の向き", "الاتجاه"),
                Cmd(L("Portrait", "縦", "عمودي"), EditorLayoutCommandIds.PageSetup.Orientation, new EditorPageOrientationRequest(PageOrientation.Portrait)),
                Cmd(L("Landscape", "横", "أفقي"), EditorLayoutCommandIds.PageSetup.Orientation, new EditorPageOrientationRequest(PageOrientation.Landscape))), "orientation"),
            WordLarge(WordPopup(L("Size", "サイズ", "الحجم"),
                Cmd("A4", EditorLayoutCommandIds.PageSetup.Size, new EditorPageSizeRequest(793.7f, 1122.52f)), Cmd("Letter", EditorLayoutCommandIds.PageSetup.Size, new EditorPageSizeRequest(816, 1056))), "paper-size"),
            WordLarge(WordPopup(L("Columns", "段組み", "الأعمدة"),
                Cmd(L("One column", "1 段組み", "عمود واحد"), EditorLayoutCommandIds.PageSetup.Columns, new EditorColumnLayoutRequest(1)),
                Cmd(L("Two columns", "2 段組み", "عمودان"), EditorLayoutCommandIds.PageSetup.Columns, new EditorColumnLayoutRequest(2))), "columns")),
        NativeRibbon.Section(L("Paragraph", "段落", "الفقرة"), "paragraph", WordLarge((Button)ParagraphSpacing(), "line-spacing"), NativeRibbon.Column(
            WordSmall(Cmd(L("Indent", "インデントを増やす", "زيادة المسافة البادئة"), EditorHomeCommandIds.Paragraph.IndentIncrease), "indent"),
            WordSmall(Cmd(L("Outdent", "インデントを減らす", "تقليل المسافة البادئة"), EditorHomeCommandIds.Paragraph.IndentDecrease), "outdent")))];

    private Control[] TableTools() => [
        NativeRibbon.Section(L("Rows & columns", "行と列", "الصفوف والأعمدة"), "table", NativeRibbon.Column(
            WordSmall(Cmd(L("Row above", "上に行", "صف أعلاه"), EditorTableCommandIds.Rows.InsertAbove), "table-row"),
            WordSmall(Cmd(L("Row below", "下に行", "صف أدناه"), EditorTableCommandIds.Rows.InsertBelow), "table-row")), NativeRibbon.Column(
            WordSmall(Cmd(L("Column left", "左に列", "عمود يسار"), EditorTableCommandIds.Columns.InsertLeft), "table-column"),
            WordSmall(Cmd(L("Column right", "右に列", "عمود يمين"), EditorTableCommandIds.Columns.InsertRight), "table-column")),
            WordLarge(WordPopup(L("Delete", "削除", "حذف"), Cmd(L("Delete row", "行を削除", "حذف صف"), EditorTableCommandIds.Rows.Delete), Cmd(L("Delete column", "列を削除", "حذف عمود"), EditorTableCommandIds.Columns.Delete)), "cut")),
        NativeRibbon.Section(L("Merge", "結合", "دمج"), "table-merge", WordLarge(Cmd(L("Merge cells", "セルを結合", "دمج خلايا"), EditorTableCommandIds.Merge.Cells), "table-merge"),
            WordLarge(Cmd(L("Split cells", "セルを分割", "تقسيم خلايا"), EditorTableCommandIds.Merge.Split), "table-split")),
        NativeRibbon.Section(L("Cell size", "セルのサイズ", "حجم الخلية"), "table", WordLarge(Cmd(L("Fit contents", "内容に合わせる", "ملاءمة المحتوى"), EditorTableCommandIds.Layout.AutoFitContents), "table")),
        NativeRibbon.Section(L("Table style", "表のスタイル", "نمط الجدول"), "borders", WordLarge((Button)TableAppearance(), "borders"),
            WordLarge(Cmd(L("Repeat header", "見出し行を繰り返す", "تكرار رأس الجدول"), EditorTableCommandIds.Layout.RepeatHeaderRows), "header"))];

    private Control[] Review() => [
        NativeRibbon.Section(L("Comments", "コメント", "التعليقات"), "comment", WordLarge((Button)CommentTools(), "comment")),
        NativeRibbon.Section(L("Tracking", "変更履歴", "التعقّب"), "track-changes", WordButton(Cmd(L("Track changes", "変更履歴", "تعقّب التغييرات"), EditorReviewCommandIds.Tracking.TrackChangesToggle), "track-changes", 2, selected: _ => editor.DocumentHost.Document.TrackChangesEnabled)),
        NativeRibbon.Section(L("Changes", "変更", "التغييرات"), "accept", WordLarge(Cmd(L("Accept change", "変更を承諾", "قبول التغيير"), EditorReviewCommandIds.Changes.Accept), "accept"),
            WordLarge(Cmd(L("Reject change", "変更を拒否", "رفض التغيير"), EditorReviewCommandIds.Changes.Reject), "reject"), NativeRibbon.Column(
                WordSmall(Cmd(L("Accept all", "すべて承諾", "قبول الكل"), EditorReviewCommandIds.Changes.AcceptAll), "accept"),
                WordSmall(Cmd(L("Reject all", "すべて拒否", "رفض الكل"), EditorReviewCommandIds.Changes.RejectAll), "reject"))),
        NativeRibbon.Section(L("Editing", "編集", "تحرير"), "search", WordLarge(FindReplaceMenu(false), "search", editing: false), WordLarge(FindReplaceMenu(true), "replace")),
        NativeRibbon.Section(L("History", "履歴", "المحفوظات"), "undo", NativeRibbon.Column(WordSmall(Cmd(L("Undo typing", "入力を元に戻す", "تراجع عن الكتابة"), EditorHomeCommandIds.Editing.Undo), "undo"),
            WordSmall(Cmd(L("Redo typing", "入力をやり直す", "إعادة الكتابة"), EditorHomeCommandIds.Editing.Redo), "redo")))];
}
