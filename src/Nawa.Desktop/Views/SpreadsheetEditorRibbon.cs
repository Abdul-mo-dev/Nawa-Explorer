using System.Globalization;
using System.Text.Json.Nodes;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;

namespace Nawa.Desktop.Views;

internal sealed partial class SpreadsheetEditorSurface
{
    private readonly List<(Button Button, Func<bool> Selected)> ribbonChecks = [];
    private ComboBox? ribbonFont, ribbonSize, ribbonNumber;
    private TextBox? ribbonFontEntry, ribbonSizeEntry;
    private bool refreshingRibbon;
    private static readonly string[] NumberCodes = ["General", "#,##0.00", "$#,##0.00", "0.00%", "yyyy-mm-dd", "@"];

    private Control Toolbar()
    {
        ribbonFont = RibbonField(new ComboBox { Name = "NawaSheetFont" }, 142, L("Font", "フォント", "الخط"));
        ribbonSize = RibbonField(new ComboBox { Name = "NawaSheetFontSize" }, 64, L("Font size", "フォント サイズ", "حجم الخط"));
        ribbonNumber = RibbonField(new ComboBox { Name = "NawaSheetNumberFormat" }, 128, L("Number format", "表示形式", "تنسيق الأرقام"));
        var fontField = EditableChoice(ribbonFont, "fontFamily", 142, out ribbonFontEntry);
        var sizeField = EditableChoice(ribbonSize, "fontSize", 64, out ribbonSizeEntry);
        ribbonFont.SelectionChanged += async (_, _) => { if (!refreshingRibbon && ribbonFont.SelectedItem is string font) await Guard(() => Format(new() { ["fontFamily"] = font })); };
        ribbonSize.SelectionChanged += async (_, _) => { if (!refreshingRibbon && double.TryParse(ribbonSize.SelectedItem?.ToString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var size)) await Guard(() => Format(new() { ["fontSize"] = size })); };
        ribbonNumber.SelectionChanged += async (_, _) => { if (!refreshingRibbon && ribbonNumber.SelectedIndex is >= 0 and < 6) await Guard(() => Format(new() { ["numberFormat"] = NumberCodes[ribbonNumber.SelectedIndex] })); };
        var tabs = new List<TabItem>
        {
            NativeRibbon.Tab(L("Home", "ホーム", "الصفحة الرئيسية"),
                NativeRibbon.AiGroup(vm),
                NativeRibbon.Section(L("Clipboard", "クリップボード", "الحافظة"), "paste",
                    BigEdit(L("Paste", "貼り付け", "لصق"), "paste", () => Clipboard(Key.V), "NawaSheetPaste"),
                    NativeRibbon.Column(SmallEdit(L("Cut", "切り取り", "قص"), "cut", () => Clipboard(Key.X)),
                        NativeRibbon.Small(ViewAction(L("Copy", "コピー", "نسخ"), () => Clipboard(Key.C)), "copy"),
                        NativeRibbon.Small(EditMenu(L("Paste special", "形式を選択して貼り付け", "لصق خاص"), PasteSpecialMenu), "paste")),
                    Checked(SmallEdit(L("Format painter", "書式のコピー", "نسخ التنسيق"), "format-painter", ToggleFormatPainter), () => FormatPainterRanges.TryGetValue(vm, out _))),
                NativeRibbon.Section(L("Font", "フォント", "الخط"), "font",
                    NativeRibbon.Rows([fontField, sizeField],
                        [FormatToggle(L("Bold", "太字", "عريض"), "bold", "bold"), FormatToggle(L("Italic", "斜体", "مائل"), "italic", "italic"), FormatToggle(L("Underline", "下線", "تسطير"), "underline", "underline"),
                        NativeRibbon.Icon(EditMenu(L("Borders", "罫線", "حدود"), BordersMenu), "borders"),
                        NativeRibbon.Icon(EditMenu(L("Fill color", "塗りつぶしの色", "لون التعبئة"), () => CellColorMenu("background")), "fill-color"),
                        NativeRibbon.Icon(EditMenu(L("Font color", "フォントの色", "لون الخط"), () => CellColorMenu("foreground")), "font-color")])),
                NativeRibbon.Section(L("Alignment", "配置", "المحاذاة"), "align-left",
                    NativeRibbon.Rows([
                        Alignment(L("Top align", "上揃え", "محاذاة أعلى"), "align-top", "verticalAlignment", "top"), Alignment(L("Middle align", "上下中央揃え", "محاذاة وسط عمودي"), "align-middle", "verticalAlignment", "center"), Alignment(L("Bottom align", "下揃え", "محاذاة أسفل"), "align-bottom", "verticalAlignment", "bottom"),
                        FormatToggle(L("Wrap text", "折り返す", "التفاف النص"), "wrap-text", "wrapText")], [
                        Alignment(L("Align left", "左揃え", "محاذاة يسار"), "align-left", "horizontalAlignment", "left"), Alignment(L("Center", "中央揃え", "توسيط"), "align-center", "horizontalAlignment", "center"), Alignment(L("Align right", "右揃え", "محاذاة يمين"), "align-right", "horizontalAlignment", "right"),
                        NativeRibbon.Icon(EditMenu(L("Merge cells", "セルを結合", "دمج الخلايا"), MergeMenu), "merge-cells")])),
                NativeRibbon.Section(L("Number", "数値", "رقم"), "number-format",
                    NativeRibbon.Column(ribbonNumber, NativeRibbon.Row(
                        IconEdit(L("Currency format", "通貨表示", "تنسيق العملة"), "currency", () => Format(new() { ["numberFormat"] = "$#,##0.00" })),
                        IconEdit(L("Percent format", "パーセント表示", "تنسيق النسبة المئوية"), "percent", () => Format(new() { ["numberFormat"] = "0.00%" })),
                        NativeRibbon.Icon(EditMenu(L("Format cells", "セルの書式設定", "تنسيق الخلايا"), FormatMenu), "number-format")))),
                NativeRibbon.Section(L("Styles", "スタイル", "أنماط"), "cell-styles",
                    NativeRibbon.Gallery(CellStyle(L("Heading", "見出し", "عنوان"), "#E8EFFA", "#1D3557", true, 76), CellStyle(L("Total", "集計", "إجمالي"), "#FFFFFF", "#1D3557", true, 68, "thin")),
                    NativeRibbon.Column(NativeRibbon.Small(EditMenu(L("Conditional", "条件付き書式", "تنسيق شرطي"), ConditionalMenu), "conditional-format"), NativeRibbon.Small(EditMenu(L("Cell styles", "セルのスタイル", "أنماط الخلايا"), CellStylesMenu), "cell-styles"))),
                NativeRibbon.Section(L("Cells", "セル", "الخلايا"), "insert-cells", NativeRibbon.Column(
                    NativeRibbon.Small(EditMenu(L("Insert", "挿入", "إدراج"), () => CellStructureMenu(false)), "insert-cells"),
                    NativeRibbon.Small(EditMenu(L("Delete", "削除", "حذف"), () => CellStructureMenu(true)), "delete-cells"),
                    NativeRibbon.Small(EditMenu(L("Format", "書式", "تنسيق"), SheetMenu), "sheet"))),
                NativeRibbon.Section(L("Editing", "編集", "تحرير"), "find", NativeRibbon.Column(
                    NativeRibbon.Small(EditMenu(L("Sort & filter", "並べ替えとフィルター", "فرز وتصفية"), DataMenu), "sort"),
                    NativeRibbon.Small(Menu(L("Find & replace", "検索と置換", "بحث واستبدال"), ExtraDataTools), "find"),
                    SmallEdit(L("Clear contents", "内容のクリア", "مسح المحتوى"), "clear", () => Run("clear_cells", new() { ["range"] = BoundedSelection() }))))),
            NativeRibbon.Tab(L("Insert", "挿入", "إدراج"),
                NativeRibbon.Section(L("Tables", "表", "جداول"), "pivot-table", BigMenu(L("Pivot table", "ピボットテーブル", "جدول محوري"), "pivot-table", PivotMenu)),
                NativeRibbon.Section(L("Illustrations", "図", "الرسومات"), "picture", BigMenu(L("Pictures", "画像", "صور"), "picture", PicturesMenu)),
                NativeRibbon.Section(L("Charts", "グラフ", "مخططات"), "chart", BigMenu(L("Chart", "グラフ", "مخطط"), "chart", ChartMenu)),
                NativeRibbon.Section(L("Filters", "フィルター", "عوامل التصفية"), "slicer", BigMenu(L("Slicer", "スライサー", "مقسم بيانات"), "slicer", SlicerMenu))),
            NativeRibbon.Tab(L("Page Layout", "ページレイアウト", "تخطيط الصفحة"),
                NativeRibbon.Section(L("Page setup", "ページ設定", "إعداد الصفحة"), "page-setup", NativeRibbon.Large(Menu(L("Paper & margins", "用紙と余白", "الورق والهوامش"), PageLayoutMenu), "page-setup")),
                NativeRibbon.Section(L("Print", "印刷", "طباعة"), "pdf", NativeRibbon.Large(ViewAction(L("Export PDF", "PDF を出力", "تصدير PDF"), ExportPdf), "pdf"))),
            NativeRibbon.Tab(L("Formulas", "数式", "صيغ"),
                NativeRibbon.Section(L("Function library", "関数ライブラリ", "مكتبة الدوال"), "function", BigEdit(L("Sum above", "上のセルを合計", "جمع ما سبق"), "sum", SumAbove), BigMenu(L("Array formulas", "配列数式", "صيغ المصفوفة"), "function", ArrayFormulaMenu)),
                NativeRibbon.Section(L("Defined names", "定義された名前", "الأسماء المعرفة"), "named-range", BigMenu(L("Named ranges", "名前付き範囲", "نطاقات مسماة"), "named-range", NamedRangeMenu)),
                NativeRibbon.Section(L("Formula auditing", "ワークシート分析", "تدقيق الصيغ"), "trace", NativeRibbon.Large(Menu(L("Trace references", "参照の追跡", "تتبع المراجع"), TraceMenu), "trace")),
                NativeRibbon.Section(L("Calculation", "計算", "الحساب"), "calculate", BigEdit(L("Calculate now", "再計算", "الحساب الآن"), "calculate", () => Run("recalculate", new())))),
            NativeRibbon.Tab(L("Data", "データ", "بيانات"),
                NativeRibbon.Section(L("Get data", "データの取得", "الحصول على البيانات"), "table", BigMenu(L("Import CSV / TSV", "CSV・TSV を取り込む", "استيراد CSV / TSV"), "table", ImportMenu)),
                NativeRibbon.Section(L("Sort & filter", "並べ替えとフィルター", "فرز وتصفية"), "filter", BigMenu(L("Sort / filter", "並べ替え／フィルター", "فرز وتصفية"), "filter", DataMenu)),
                NativeRibbon.Section(L("Data tools", "データツール", "أدوات البيانات"), "validation", BigMenu(L("Clean & transform", "整理と変換", "تنظيف وتحويل"), "table", ExtraDataTools), BigMenu(L("Validation", "入力規則", "التحقق"), "validation", ValidationMenu)),
                NativeRibbon.Section(L("Forecast", "予測", "التنبؤ"), "goal-seek", BigMenu(L("Goal Seek", "ゴールシーク", "البحث عن الهدف"), "goal-seek", GoalSeekMenu))),
            NativeRibbon.Tab(L("View", "表示", "عرض"),
                NativeRibbon.Section(L("Window & zoom", "ウィンドウとズーム", "النافذة والتكبير"), "zoom", NativeRibbon.Large(Menu(L("Zoom / freeze panes", "ズーム／枠の固定", "تكبير وتثبيت الأجزاء"), ViewMenu), "freeze-panes")),
                NativeRibbon.Section(L("Worksheet", "ワークシート", "ورقة العمل"), "sheet", BigMenu(L("Manage sheets", "シートを管理", "إدارة الأوراق"), "sheet", SheetMenu)))
        };
        if ((grid.SelectedImage is not null || CurrentFloatingObject() is not null) && tabs[0].Content is ScrollViewer { Content: StackPanel home }) foreach (var group in home.Children.Skip(1)) group.IsEnabled = false;
        if (ContextualTab() is { } context) tabs.Add(context);
        return NativeRibbon.Create("NawaSheetsRibbon", L("Collapse / expand ribbon", "リボンを折りたたむ／展開", "طي الشريط أو توسيعه"), RibbonStates.GetOrCreateValue(vm), tabs.ToArray());
    }

    private T RibbonField<T>(T control, double width, string label) where T : Control
    { NativeRibbon.Field(control, width); AutomationProperties.SetName(control, label); ToolTip.SetTip(control, label); control.IsEnabled = !formula.IsReadOnly; return control; }
    private Control EditableChoice(ComboBox choice, string property, double width, out TextBox editor)
    {
        var input = new TextBox { Name = choice.Name + "Entry", MinWidth = 0, MinHeight = 24, Height = 26, Padding = new(4, 2), BorderThickness = new(1, 1, 0, 1), IsEnabled = !formula.IsReadOnly };
        AutomationProperties.SetName(input, AutomationProperties.GetName(choice));
        var panel = new Grid { ColumnDefinitions = new("*,23"), Width = width, Height = 26 };
        choice.Width = choice.MinWidth = 23; choice.Height = 26; choice.Padding = new(0); choice.HorizontalContentAlignment = HorizontalAlignment.Right;
        panel.Children.Add(input); Grid.SetColumn(choice, 1); panel.Children.Add(choice);
        async Task ApplyTyped()
        {
            if (refreshingRibbon || formula.IsReadOnly || string.Equals(input.Text?.Trim(), choice.SelectedItem?.ToString(), StringComparison.OrdinalIgnoreCase)) return;
            var value = input.Text?.Trim() ?? "";
            if (property == "fontSize")
            {
                if (!double.TryParse(value, NumberStyles.Float, CultureInfo.CurrentCulture, out var size) || !double.IsFinite(size) || size is < 1 or > 409) throw new ArgumentException(L("Font size must be between 1 and 409 points.", "フォント サイズは 1～409 ポイントです。", "يجب أن يكون حجم الخط بين 1 و409 نقطة."));
                await Format(new() { [property] = size });
            }
            else { if (value.Length is < 1 or > 100) throw new ArgumentException(L("Enter a font family name.", "フォント名を入力してください。", "أدخل اسم عائلة الخط.")); await Format(new() { [property] = value }); }
        }
        input.KeyDown += async (_, e) => { if (e.Key == Key.Enter) { e.Handled = true; await Guard(ApplyTyped); grid.Focus(); } else if (e.Key == Key.Escape) { input.Text = choice.SelectedItem?.ToString(); grid.Focus(); e.Handled = true; } };
        input.LostFocus += async (_, _) => { if (!choice.IsDropDownOpen && VisualRoot is not null) await Guard(ApplyTyped); };
        editor = input; return panel;
    }
    private Button EditButton(string title, Func<Task> action, string? name = null)
    { var button = Action(title, action); button.IsEnabled = !formula.IsReadOnly; if (name is not null) button.Name = name; return button; }
    private Button EditMenu(string title, Func<Control> content)
    { var button = Menu(title, content); button.IsEnabled = !formula.IsReadOnly; return button; }
    private Button BigEdit(string title, string icon, Func<Task> action, string? name = null) => NativeRibbon.Large(EditButton(title, action, name), icon);
    private Button SmallEdit(string title, string icon, Func<Task> action) => NativeRibbon.Small(EditButton(title, action), icon);
    private Button IconEdit(string title, string icon, Func<Task> action) => NativeRibbon.Icon(EditButton(title, action), icon);
    private Button BigMenu(string title, string icon, Func<Control> content) => NativeRibbon.Large(EditMenu(title, content), icon);
    private Button Checked(Button button, Func<bool> selected) { ribbonChecks.Add((button, selected)); return button; }
    private Button FormatToggle(string title, string icon, string property) => Checked(IconEdit(title, icon, () => Format(new() { [property] = !Flag(grid.CellStyle, property) })), () => Flag(grid.CellStyle, property));
    private Button Alignment(string title, string icon, string property, string value) => Checked(IconEdit(title, icon, () => Format(new() { [property] = value })), () => S(grid.CellStyle, property) == value);

    private void RefreshRibbonSelection()
    {
        if (ribbonFont is null || ribbonSize is null || ribbonNumber is null) return;
        refreshingRibbon = true;
        try
        {
            var font = S(grid.CellStyle, "fontFamily", "Calibri");
            ribbonFont.ItemsSource = new[] { font, "Calibri", "Arial", "Aptos", "Cambria", "Times New Roman", "Noto Sans", "Noto Sans CJK JP", "Noto Naskh Arabic", "Yu Gothic" }.Distinct(StringComparer.OrdinalIgnoreCase).ToArray(); ribbonFont.SelectedItem = font;
            if (ribbonFontEntry is not null) ribbonFontEntry.Text = font;
            var size = S(grid.CellStyle, "fontSize", "11"); ribbonSize.ItemsSource = new[] { "8", "9", "10", "11", "12", "14", "16", "18", "20", "24", "28", "32", "36", "48", "72", size }.Distinct().OrderBy(s => double.TryParse(s, CultureInfo.InvariantCulture, out var number) ? number : 11).ToArray(); ribbonSize.SelectedItem = size;
            if (ribbonSizeEntry is not null) ribbonSizeEntry.Text = size;
            var code = S(grid.CellStyle, "numberFormat", "General"); var index = Array.IndexOf(NumberCodes, code);
            var labels = new[] { L("General", "標準", "عام"), L("Number", "数値", "رقم"), L("Currency", "通貨", "عملة"), L("Percentage", "パーセント", "نسبة مئوية"), L("Date", "日付", "تاريخ"), L("Text", "文字列", "نص") };
            ribbonNumber.ItemsSource = index >= 0 ? labels : [.. labels, code]; ribbonNumber.SelectedIndex = index >= 0 ? index : 6;
            foreach (var (button, selected) in ribbonChecks) { if (selected()) { if (!button.Classes.Contains("ribbon-checked")) button.Classes.Add("ribbon-checked"); } else button.Classes.Remove("ribbon-checked"); }
        }
        finally { refreshingRibbon = false; }
    }

    private Control MergeMenu() => NativeRibbon.Column(
        SmallEdit(L("Merge cells", "セルを結合", "دمج الخلايا"), "merge-cells", () => Run("merge_cells", new() { ["range"] = grid.Selection })),
        SmallEdit(L("Unmerge cells", "セル結合を解除", "إلغاء دمج الخلايا"), "table", () => Run("unmerge_cells", new() { ["range"] = grid.Selection })));
    private Control BordersMenu()
    {
        var names = new[] { L("No border", "枠なし", "بلا حدود"), L("Thin borders", "細い罫線", "حدود رفيعة"), L("Medium borders", "中太罫線", "حدود متوسطة"), L("Thick borders", "太い罫線", "حدود سميكة"), L("Dashed borders", "破線", "حدود متقطعة"), L("Dotted borders", "点線", "حدود منقطة"), L("Double borders", "二重線", "حدود مزدوجة") };
        return NativeRibbon.Column(new[] { "none", "thin", "medium", "thick", "dashed", "dotted", "double" }.Select((value, index) => (Control)SmallEdit(names[index], "borders", () => Format(new() { ["border"] = value }))).ToArray());
    }
    private Control CellStructureMenu(bool delete)
    {
        var prefix = delete ? "delete_" : "insert_";
        return NativeRibbon.Column(SmallEdit(delete ? L("Delete sheet rows", "シートの行を削除", "حذف صفوف الورقة") : L("Insert sheet rows", "シートの行を挿入", "إدراج صفوف الورقة"), delete ? "delete-cells" : "insert-cells", () => Run(prefix + "rows", new() { ["index"] = grid.SelectedRange.R1, ["count"] = grid.SelectedRange.R2 - grid.SelectedRange.R1 + 1 })),
            SmallEdit(delete ? L("Delete sheet columns", "シートの列を削除", "حذف أعمدة الورقة") : L("Insert sheet columns", "シートの列を挿入", "إدراج أعمدة الورقة"), delete ? "delete-cells" : "insert-cells", () => Run(prefix + "columns", new() { ["index"] = grid.SelectedRange.C1, ["count"] = grid.SelectedRange.C2 - grid.SelectedRange.C1 + 1 })));
    }
    private Control CellColorMenu(string key)
    {
        var palette = new WrapPanel { Width = 216, Orientation = Orientation.Horizontal };
        foreach (var color in new[] { "#000000", "#FFFFFF", "#44546A", "#E7E6E6", "#4472C4", "#ED7D31", "#A5A5A5", "#FFC000", "#5B9BD5", "#70AD47", "#C00000", "#FF0000", "#FFFF00", "#00B050", "#00B0F0", "#0070C0", "#7030A0", "#F2CEEF" })
        {
            var button = EditButton(color, () => Format(new() { [key] = color })); button.Content = new Border { Background = Brush.Parse(color), Width = 18, Height = 18, BorderBrush = Brush.Parse("#808080"), BorderThickness = new(1) }; button.Width = button.Height = 30; button.MinHeight = 30; button.Padding = new(4); button.Margin = new(3); ToolTip.SetTip(button, color); button.Classes.Add("ribbon-gallery-item"); palette.Children.Add(button);
        }
        var custom = new TextBox { Text = S(grid.CellStyle, key, key == "foreground" ? "#000000" : "#FFFFFF"), Width = 130, MaxLength = 9 };
        var content = NativeUi.Stack(palette, Field(L("Custom color", "その他の色", "لون مخصص"), custom), Action(L("Apply color", "色を適用", "تطبيق اللون"), () => Format(new() { [key] = custom.Text })));
        if (key == "background") content.Children.Add(Action(L("No fill", "塗りつぶしなし", "بلا تعبئة"), () => Format(new() { ["background"] = "" })));
        return content;
    }
    private Button CellStyle(string title, string background, string foreground, bool bold, double width = 108, string border = "none")
    {
        var button = EditButton(title, () => Format(new() { ["background"] = background, ["foreground"] = foreground, ["bold"] = bold, ["italic"] = false, ["underline"] = false, ["border"] = border }));
        button.Width = width; button.Height = 56; button.MinHeight = 56; button.Padding = new(3); button.Classes.Add("ribbon-gallery-item");
        button.Content = new Border { Background = Brush.Parse(background), BorderBrush = Brush.Parse(foreground), BorderThickness = border == "none" ? new(0) : new(0, 0, 0, 2), Padding = new(5, 9), Child = new TextBlock { Text = title, FontSize = 11, FontWeight = bold ? FontWeight.Bold : FontWeight.Normal, Foreground = Brush.Parse(foreground), TextWrapping = TextWrapping.NoWrap, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center } };
        ToolTip.SetTip(button, title); return button;
    }
    private Control CellStylesMenu() => new WrapPanel { Width = 350, Orientation = Orientation.Horizontal, Children = {
        CellStyle(L("Normal", "標準", "عادي"), "#FFFFFF", "#222222", false), CellStyle(L("Heading", "見出し", "عنوان"), "#E8EFFA", "#1D3557", true), CellStyle(L("Total", "集計", "إجمالي"), "#FFFFFF", "#1D3557", true, border: "thin"),
        CellStyle(L("Good", "良い", "جيد"), "#C6EFCE", "#006100", false), CellStyle(L("Bad", "悪い", "سيئ"), "#FFC7CE", "#9C0006", false), CellStyle(L("Neutral", "どちらでもない", "محايد"), "#FFEB9C", "#9C6500", false) } };
    private Task SumAbove()
    {
        if (grid.State.Row <= 1) throw new ArgumentException(L("Select a result cell below the numbers.", "数値の下にある結果セルを選択してください。", "حدد خلية نتيجة أسفل الأرقام."));
        return Run("set_cell", new() { ["address"] = grid.Address, ["formula"] = "SUM(" + Nawa.Desktop.Controls.SpreadsheetGrid.ColumnName(grid.State.Column) + "1:" + Nawa.Desktop.Controls.SpreadsheetGrid.ColumnName(grid.State.Column) + (grid.State.Row - 1) + ")" });
    }
}
