using System.Globalization;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json.Nodes;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Nawa.Desktop.Controls;
using Nawa.Documents;
using Nawa.Presentation.ViewModels;

namespace Nawa.Desktop.Views;

/// <summary>Native worksheet editor with a virtual grid, formula bar, range tools and worksheet tabs.</summary>
public sealed class SpreadsheetEditorView : UserControl, IPdfDocumentEditor
{
    private readonly DocumentTabViewModel vm;
    private bool attached, queued;
    public SpreadsheetEditorView(DocumentTabViewModel model)
    {
        vm = model; Content = new SpreadsheetEditorSurface(vm);
        AttachedToVisualTree += (_, _) => { if (attached) return; attached = true; vm.PropertyChanged += Changed; vm.Text.Changed += Queue; Queue(); };
        DetachedFromVisualTree += (_, _) => { attached = false; vm.PropertyChanged -= Changed; vm.Text.Changed -= Queue; };
    }
    private void Changed(object? sender, PropertyChangedEventArgs args) { if (args.PropertyName is nameof(DocumentTabViewModel.Structure) or nameof(DocumentTabViewModel.SelectedWorksheet)) Queue(); }
    private void Queue()
    {
        if (queued) return; queued = true;
        Dispatcher.UIThread.Post(() => { queued = false; if (!attached) return; var focus = IsKeyboardFocusWithin; var next = new SpreadsheetEditorSurface(vm); Content = next; if (focus) next.FocusGrid(); }, DispatcherPriority.Background);
    }
    public async Task<byte[]> GetPdfAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested(); if (vm.HasLocalDraft) await vm.ApplyDraftsAsync();
        var id = vm.SelectedWorksheet?.Id ?? vm.Worksheets.FirstOrDefault()?.Id ?? throw new InvalidOperationException("Select a worksheet before printing.");
        var state = SpreadsheetEditorSurface.StateFor(vm, id); var structure = (JsonObject)vm.Structure.DeepClone(); var options = state.PrintOptions; var title = vm.Title; var language = vm.Text.Language; var bytes = await vm.ReadBytesAsync();
        return await Task.Run(() => SpreadsheetPdfRenderer.Render(structure, state.PrintAllSheets ? null : id, title, options, language, cancellationToken, bytes), cancellationToken);
    }
}

internal sealed partial class SpreadsheetEditorSurface : UserControl
{
    private static readonly ConditionalWeakTable<DocumentTabViewModel, Dictionary<string, SpreadsheetViewState>> SavedStates = new();
    private static readonly ConditionalWeakTable<DocumentTabViewModel, NativeRibbon.State> RibbonStates = new();
    internal static SpreadsheetViewState StateFor(DocumentTabViewModel vm, string id)
    { var states = SavedStates.GetOrCreateValue(vm); if (!states.TryGetValue(id, out var state)) states[id] = state = new(); return state; }
    private readonly DocumentTabViewModel vm;
    private readonly SpreadsheetGrid grid;
    private readonly WorksheetViewModel selected;
    private readonly JsonObject sheet;
    private readonly TextBox address = new() { Width = 130, MinHeight = 30, FlowDirection = FlowDirection.LeftToRight };
    private readonly TextBox formula = new() { Name = "NawaSpreadsheetFormula", MinHeight = 30, HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly TextBlock status = new() { VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap };
    private bool updatingFormula;
    private string editOriginal = "";
    public SpreadsheetEditorSurface(DocumentTabViewModel model)
    {
        vm = model; DataContext = vm;
        var worksheet = vm.SelectedWorksheet ?? vm.Worksheets.FirstOrDefault();
        if (worksheet is null) { selected = null!; Content = Label(L("No worksheets", "シートがありません", "لا توجد أوراق عمل")); grid = null!; sheet = new(); return; }
        selected = worksheet;
        sheet = (vm.Structure["sheets"] as JsonArray)?.OfType<JsonObject>().FirstOrDefault(s => S(s, "id") == selected.Id) ?? new();
        var state = StateFor(vm, selected.Id);
        grid = new(selected, sheet, state); grid.SelectionChanged += SelectionChanged;
        formula.IsReadOnly = !vm.CanSave || Flag(sheet, "protected");
        grid.CanEdit = !formula.IsReadOnly;
        AutomationProperties.SetName(formula, L("Cell value or formula", "セルの値または数式", "قيمة الخلية أو الصيغة"));
        AutomationProperties.SetName(address, L("Cell or range address", "セルまたは範囲", "عنوان الخلية أو النطاق"));
        // TextChanged is deferred by the native TextBox. Capture the property
        // change synchronously so Apply/Save always sees the latest keystroke.
        formula.PropertyChanged += (_, change) => { if (change.Property == TextBox.TextProperty && !updatingFormula && !formula.IsReadOnly) { vm.SetCellDraft(selected.Id, grid.Address, formula.Text ?? ""); grid.RefreshCells(); } };
        formula.KeyDown += async (_, e) =>
        {
            if (e.Key == Key.Escape) { formula.Text = editOriginal; grid.Focus(); e.Handled = true; }
            else if (e.Key is Key.Enter or Key.Tab) { var row = grid.State.Row; var col = grid.State.Column; var backwards = e.KeyModifiers.HasFlag(KeyModifiers.Shift); grid.Select(row + (e.Key == Key.Enter ? backwards ? -1 : 1 : 0), col + (e.Key == Key.Tab ? backwards ? -1 : 1 : 0)); grid.Focus(); e.Handled = true; await Guard(Commit); }
        };
        address.KeyDown += (_, e) => { if (e.Key != Key.Enter) return; if (SpreadsheetGrid.TryRange(address.Text, out var range)) { grid.Select(range.R1, range.C1); grid.Select(range.R2, range.C2, true); grid.Focus(); } else status.Text = L("Use an address such as B12 or A1:C20.", "B12 または A1:C20 のように入力してください。", "استخدم عنوانًا مثل B12 أو A1:C20."); e.Handled = true; };
        grid.EditRequested += value => { if (formula.IsReadOnly) return; editOriginal = grid.Raw(grid.Address); formula.Focus(); if (value is not null) formula.Text = value; formula.CaretIndex = formula.Text?.Length ?? 0; };
        grid.ShortcutRequested += async e =>
        {
            if (e.Key is Key.C or Key.X or Key.V) { e.Handled = true; await Guard(() => Clipboard(e.Key)); }
            else if (e.Key is Key.Delete or Key.Back && !formula.IsReadOnly) { e.Handled = true; await Guard(() => Run("clear_cells", new() { ["range"] = grid.Selection })); }
            else if (e.Key == Key.A) { var bounds = UsedRange(); grid.Select(1, 1); grid.Select(bounds.R2, bounds.C2, true); e.Handled = true; }
            else if (e.Key == Key.Home) { grid.Select(1, 1, e.KeyModifiers.HasFlag(KeyModifiers.Shift)); e.Handled = true; }
            else if (e.Key == Key.End) { var bounds = UsedRange(); grid.Select(bounds.R2, bounds.C2, e.KeyModifiers.HasFlag(KeyModifiers.Shift)); e.Handled = true; }
            else if (e.Key is Key.B or Key.I && !formula.IsReadOnly) { e.Handled = true; var key = e.Key == Key.B ? "bold" : "italic"; await Guard(() => Format(new() { [key] = !Flag(grid.CellStyle, key) })); }
        };
        grid.ResizeRequested += async (rows, index, value) => await Guard(() => Run(rows ? "set_row_height" : "set_column_width", new() { ["index"] = index, [rows ? "height" : "width"] = value }));
        var layout = new Grid { RowDefinitions = new("Auto,Auto,*,Auto,Auto"), RowSpacing = 6 };
        layout.Children.Add(Toolbar());
        var formulaBar = new Grid { ColumnDefinitions = new("Auto,Auto,*,Auto"), ColumnSpacing = 7 };
        formulaBar.Children.Add(address); var fx = Label("ƒx"); Grid.SetColumn(fx, 1); formulaBar.Children.Add(fx); Grid.SetColumn(formula, 2); formulaBar.Children.Add(formula);
        var apply = Action(L("Apply", "適用", "تطبيق"), Commit); Grid.SetColumn(apply, 3); formulaBar.Children.Add(apply); Grid.SetRow(formulaBar, 1); layout.Children.Add(formulaBar);
        var viewport = new Grid { RowDefinitions = new("*,Auto"), ColumnDefinitions = new("*,Auto"), ClipToBounds = true };
        var vertical = new ScrollBar { Orientation = Orientation.Vertical, Minimum = 1, Maximum = 1048576, SmallChange = 3, LargeChange = 24, Value = state.FirstRow, Width = 14 };
        var horizontal = new ScrollBar { Orientation = Orientation.Horizontal, Minimum = 1, Maximum = 16384, SmallChange = 1, LargeChange = 10, Value = state.FirstColumn, Height = 14 };
        vertical.ValueChanged += (_, _) => { state.FirstRow = (int)vertical.Value; grid.InvalidateVisual(); };
        horizontal.ValueChanged += (_, _) => { state.FirstColumn = (int)horizontal.Value; grid.InvalidateVisual(); };
        grid.Scrolled += () => { vertical.Value = state.FirstRow; horizontal.Value = state.FirstColumn; };
        viewport.Children.Add(grid); Grid.SetColumn(vertical, 1); viewport.Children.Add(vertical); Grid.SetRow(horizontal, 1); viewport.Children.Add(horizontal); Grid.SetRow(viewport, 2); layout.Children.Add(viewport);
        var footer = new Grid { ColumnDefinitions = new("*,Auto"), ColumnSpacing = 8 }; footer.Children.Add(SheetTabs()); Grid.SetColumn(status, 1); footer.Children.Add(status); Grid.SetRow(footer, 3); layout.Children.Add(footer);
        var objects = Objects(); if (objects is not null) { Grid.SetRow(objects, 4); layout.Children.Add(objects); }
        Content = layout; SelectionChanged(); AttachedToVisualTree += async (_, _) => await LoadImageAssets(); DetachedFromVisualTree += (_, _) => grid.ClearImages();
    }
    public void FocusGrid() => grid?.Focus();
    private string L(string english, string japanese, string arabic) => vm.Text.Language switch { "ja" => japanese, "ar" => arabic, _ => english };
    private static string S(JsonObject? value, string key, string fallback = "") => value?[key]?.ToString() ?? fallback;
    private static bool Flag(JsonObject? value, string key) => value?[key]?.ToString().Equals("true", StringComparison.OrdinalIgnoreCase) == true;
    private static TextBlock Label(string text) => new() { Text = text, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
    private static Control Field(string label, Control control) { AutomationProperties.SetName(control, label); var panel = NativeUi.Stack(Label(label), control); panel.Spacing = 4; return panel; }
    private Button Action(string title, Func<Task> action)
    { var button = new Button { Content = title, Command = vm.CreateEditCommand(action), MinHeight = 30, Padding = new(9, 5) }; AutomationProperties.SetName(button, title); return button; }
    private Button Menu(string title, Func<Control> content)
    {
        var button = new Button { Content = title, MinHeight = 30, Padding = new(9, 5) }; button.Classes.Add("quiet"); AutomationProperties.SetName(button, title);
        button.Click += (_, _) => { var panel = new ScrollViewer { Content = content(), MaxHeight = 600, MaxWidth = 560, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled }; button.Flyout = new Flyout { Content = panel, Placement = PlacementMode.Bottom }; button.Flyout.ShowAt(button); }; return button;
    }
    private async Task Guard(Func<Task> action) { try { await action(); } catch (Exception error) { vm.ReportError(error); } }
    private async Task Commit() { if (vm.HasLocalDraft) await vm.ApplyDraftsAsync(); }
    private async Task Run(string operation, JsonObject args) { args["sheetId"] ??= selected.Id; await Commit(); await vm.ExecuteAsync(operation, args); }
    private Task Format(JsonObject format) => Run("format_cells", new() { ["range"] = grid.Selection, ["format"] = format });
    private Control Toolbar()
    {
        var bold = Action("B", () => Format(new() { ["bold"] = !Flag(grid.CellStyle, "bold") })); bold.FontWeight = FontWeight.Bold; ToolTip.SetTip(bold, L("Bold · Ctrl+B", "太字 · Ctrl+B", "عريض · Ctrl+B"));
        var italic = Action("I", () => Format(new() { ["italic"] = !Flag(grid.CellStyle, "italic") })); italic.FontStyle = FontStyle.Italic; ToolTip.SetTip(italic, L("Italic · Ctrl+I", "斜体 · Ctrl+I", "مائل · Ctrl+I"));
        var formats = new ComboBox { ItemsSource = new[] { L("General", "標準", "عام"), L("Number", "数値", "رقم"), L("Currency", "通貨", "عملة"), L("Percentage", "パーセント", "نسبة مئوية"), L("Date", "日付", "تاريخ"), L("Text", "文字列", "نص") }, SelectedIndex = 0, Width = 125, MinHeight = 30 };
        formats.SelectionChanged += async (_, _) => { if (formats.SelectedIndex >= 0) await Guard(() => Format(new() { ["numberFormat"] = new[] { "General", "#,##0.00", "$#,##0.00", "0.00%", "yyyy-mm-dd", "@" }[formats.SelectedIndex] })); };
        return NativeRibbon.Create("NawaSheetsRibbon", L("Collapse / expand ribbon", "リボンを折りたたむ／展開", "طي الشريط أو توسيعه"), RibbonStates.GetOrCreateValue(vm),
            NativeRibbon.Tab(L("Home", "ホーム", "الصفحة الرئيسية"),
                NativeRibbon.Group(L("Clipboard", "クリップボード", "الحافظة"), ViewAction(L("Copy", "コピー", "نسخ"), () => Clipboard(Key.C)), Action(L("Cut", "切り取り", "قص"), () => Clipboard(Key.X)), Action(L("Paste", "貼り付け", "لصق"), () => Clipboard(Key.V))),
                NativeRibbon.Group(L("Font and number", "フォントと表示形式", "الخط والأرقام"), bold, italic, formats, Menu(L("Format cells", "セルの書式設定", "تنسيق الخلايا"), FormatMenu)),
                NativeRibbon.Group(L("Alignment", "配置", "المحاذاة"), Action(L("Left", "左揃え", "يسار"), () => Format(new() { ["horizontalAlignment"] = "left" })), Action(L("Center", "中央揃え", "وسط"), () => Format(new() { ["horizontalAlignment"] = "center" })), Action(L("Right", "右揃え", "يمين"), () => Format(new() { ["horizontalAlignment"] = "right" })), Action(L("Wrap text", "折り返す", "التفاف النص"), () => Format(new() { ["wrapText"] = !Flag(grid.CellStyle, "wrapText") }))),
                NativeRibbon.Group(L("Cells", "セル", "الخلايا"), Menu(L("Insert / delete / resize", "挿入／削除／サイズ", "إدراج وحذف وحجم"), SheetMenu), Action(L("Clear contents", "内容をクリア", "مسح المحتوى"), () => Run("clear_cells", new() { ["range"] = grid.Selection })))),
            NativeRibbon.Tab(L("Insert", "挿入", "إدراج"), NativeRibbon.Group(L("Tables and illustrations", "表と図", "الجداول والرسومات"), Menu(L("Insert", "挿入", "إدراج"), InsertMenu), Menu(L("Chart", "グラフ", "مخطط"), ChartMenu), Menu(L("Pivot table", "ピボットテーブル", "جدول محوري"), PivotMenu))),
            NativeRibbon.Tab(L("Page Layout", "ページレイアウト", "تخطيط الصفحة"), NativeRibbon.Group(L("Page setup", "ページ設定", "إعداد الصفحة"), Menu(L("Paper / margins / print area", "用紙／余白／印刷範囲", "الورق والهوامش ومنطقة الطباعة"), PageLayoutMenu), ViewAction(L("Export PDF", "PDF を出力", "تصدير PDF"), ExportPdf))),
            NativeRibbon.Tab(L("Formulas", "数式", "صيغ"), NativeRibbon.Group(L("Calculation", "計算", "الحساب"), Action(L("Recalculate workbook", "ブックを再計算", "إعادة حساب المصنف"), () => Run("recalculate", new())), Menu(L("Array formulas", "配列数式", "صيغ المصفوفة"), ArrayFormulaMenu)), NativeRibbon.Group(L("Defined names and auditing", "名前と検証", "الأسماء والتدقيق"), Menu(L("Named ranges", "名前付き範囲", "نطاقات مسماة"), NamedRangeMenu), Menu(L("Trace precedents / dependents", "参照元／参照先を追跡", "تتبع السوابق والتوابع"), TraceMenu))),
            NativeRibbon.Tab(L("Data", "データ", "بيانات"), NativeRibbon.Group(L("Sort and filter", "並べ替えとフィルター", "الفرز والتصفية"), Menu(L("Sort / filter", "並べ替え／フィルター", "فرز وتصفية"), DataMenu)), NativeRibbon.Group(L("Data tools", "データツール", "أدوات البيانات"), Menu(L("Clean and transform", "整理と変換", "تنظيف وتحويل"), ExtraDataTools), Menu(L("Validation", "入力規則", "التحقق"), ValidationMenu), Menu(L("Goal Seek", "ゴールシーク", "البحث عن الهدف"), GoalSeekMenu))),
            NativeRibbon.Tab(L("View", "表示", "عرض"), NativeRibbon.Group(L("Window and zoom", "ウィンドウとズーム", "النافذة والتكبير"), Menu(L("Zoom / freeze panes", "ズーム／枠の固定", "تكبير وتثبيت الأجزاء"), ViewMenu)), NativeRibbon.Group(L("Worksheet", "ワークシート", "ورقة العمل"), Menu(L("Manage sheets", "シートを管理", "إدارة الأوراق"), SheetMenu))));
    }
    private Control FormatMenu()
    {
        var font = new TextBox { Text = S(grid.CellStyle, "fontFamily", "Calibri"), Width = 180 };
        var size = new NumericUpDown { Minimum = 1, Maximum = 409, Value = decimal.TryParse(S(grid.CellStyle, "fontSize", "11"), CultureInfo.InvariantCulture, out var n) ? n : 11, Width = 100 };
        var foreground = new TextBox { Text = S(grid.CellStyle, "foreground", "#232425"), Width = 120 }; var background = new TextBox { Text = S(grid.CellStyle, "background", "#FFFFFF"), Width = 120 };
        var number = new TextBox { Text = S(grid.CellStyle, "numberFormat", "General"), Width = 280 };
        var align = new ComboBox { ItemsSource = new[] { L("General", "標準", "عام"), L("Left", "左", "يسار"), L("Center", "中央", "وسط"), L("Right", "右", "يمين") }, SelectedIndex = 0, Width = 130 };
        var wrap = new CheckBox { Content = L("Wrap text", "折り返して表示", "التفاف النص"), IsChecked = Flag(grid.CellStyle, "wrapText") };
        var borders = new ComboBox { ItemsSource = new[] { L("None", "なし", "بلا"), L("Thin", "細線", "رفيع"), L("Medium", "中太線", "متوسط"), L("Thick", "太線", "سميك"), L("Dashed", "破線", "متقطع") }, SelectedIndex = 0, Width = 130 };
        return NativeUi.Stack(Label(grid.Selection), NativeUi.Row(Field(L("Font", "フォント", "الخط"), font), Field(L("Size", "サイズ", "الحجم"), size)),
            NativeUi.Row(Field(L("Text color", "文字色", "لون النص"), foreground), Field(L("Fill color", "塗りつぶし", "لون التعبئة"), background)),
            NativeUi.Row(Field(L("Alignment", "配置", "المحاذاة"), align), Field(L("Borders", "罫線", "الحدود"), borders)), wrap,
            Field(L("Number format", "表示形式", "تنسيق الأرقام"), number),
            Action(L("Apply formatting", "書式を適用", "تطبيق التنسيق"), () => Format(new() { ["fontFamily"] = font.Text, ["fontSize"] = (double)(size.Value ?? 11), ["foreground"] = foreground.Text, ["background"] = background.Text, ["horizontalAlignment"] = new[] { "general", "left", "center", "right" }[Math.Max(0, align.SelectedIndex)], ["border"] = new[] { "none", "thin", "medium", "thick", "dashed" }[Math.Max(0, borders.SelectedIndex)], ["wrapText"] = wrap.IsChecked == true, ["numberFormat"] = number.Text })),
            NativeUi.Row(Action(L("Merge cells", "セルを結合", "دمج الخلايا"), () => Run("merge_cells", new() { ["range"] = grid.Selection })), Action(L("Unmerge", "結合を解除", "إلغاء الدمج"), () => Run("unmerge_cells", new() { ["range"] = grid.Selection }))), Menu(L("Conditional formatting", "条件付き書式", "تنسيق شرطي"), ConditionalMenu));
    }
    private Control DataMenu()
    {
        var range = new TextBox { Text = grid.Selection.Contains(':') ? grid.Selection : UsedRangeText(), Width = 250, FlowDirection = FlowDirection.LeftToRight };
        var column = new NumericUpDown { Minimum = 1, Maximum = 16384, Value = 1, Width = 100 };
        var headers = new CheckBox { Content = L("First row contains headers", "先頭行を見出しにする", "الصف الأول يحتوي على عناوين"), IsChecked = true };
        var condition = new ComboBox { ItemsSource = new[] { L("Equals", "等しい", "يساوي"), L("Does not equal", "等しくない", "لا يساوي"), L("Greater than", "より大きい", "أكبر من"), L("Less than", "より小さい", "أقل من"), L("Contains", "含む", "يحتوي"), L("Blank", "空白", "فارغ"), L("Not blank", "空白以外", "غير فارغ") }, SelectedIndex = 0, Width = 200 };
        var filterValue = new TextBox { Width = 220 };
        JsonObject Sort(bool descending) => new() { ["range"] = range.Text, ["column"] = (int)(column.Value ?? 1), ["headers"] = headers.IsChecked == true, ["descending"] = descending };
        return NativeUi.Stack(Field(L("Data range", "データ範囲", "نطاق البيانات"), range), Field(L("Column within range", "範囲内の列番号", "رقم العمود داخل النطاق"), column), headers,
            NativeUi.Row(Action(L("Sort ascending", "昇順", "ترتيب تصاعدي"), () => Run("sort_range", Sort(false))), Action(L("Sort descending", "降順", "ترتيب تنازلي"), () => Run("sort_range", Sort(true)))),
            Field(L("Filter condition", "フィルター条件", "شرط التصفية"), condition), filterValue,
            NativeUi.Row(Action(L("Apply filter", "フィルターを適用", "تطبيق التصفية"), () => Run("set_filter", new() { ["range"] = range.Text, ["column"] = (int)(column.Value ?? 1), ["operator"] = new[] { "eq", "ne", "gt", "lt", "contains", "blank", "notblank" }[Math.Max(0, condition.SelectedIndex)], ["value"] = SpreadsheetDelimited.Typed(filterValue.Text ?? "") })), Action(L("Clear filters", "フィルターを解除", "مسح عوامل التصفية"), () => Run("clear_filter", new()))),
            Action(L("Recalculate workbook", "ブックを再計算", "إعادة حساب المصنف"), () => Run("recalculate", new())),
            Menu(L("Clean and transform", "データの整理と変換", "تنظيف البيانات وتحويلها"), ExtraDataTools), Menu(L("Named ranges", "名前付き範囲", "نطاقات مسماة"), NamedRangeMenu), Menu(L("Array formulas", "配列数式", "صيغ المصفوفة"), ArrayFormulaMenu), Menu(L("Goal Seek", "ゴールシーク", "البحث عن الهدف"), GoalSeekMenu), Menu(L("Data validation", "データの入力規則", "التحقق من صحة البيانات"), ValidationMenu),
            Menu(L("Import CSV / TSV", "CSV・TSV を取り込む", "استيراد CSV / TSV"), ImportMenu),
            NativeUi.Row(Action(L("Export CSV", "CSV を書き出す", "تصدير CSV"), () => vm.ExportAsync("csv", sheetId: selected.Id)), Action(L("Export TSV", "TSV を書き出す", "تصدير TSV"), () => vm.ExportAsync("tsv", sheetId: selected.Id)), ViewAction(L("Export PDF", "PDF を書き出す", "تصدير PDF"), ExportPdf)));
    }
    private Control ArrayFormulaMenu()
    {
        var range = new TextBox { Text = grid.Selection, Width = 240 };
        var expression = new TextBox { Text = grid.Raw(grid.Address).StartsWith('=') ? grid.Raw(grid.Address)[1..] : "A1:A5*B1:B5", Width = 350 };
        return NativeUi.Stack(Field(L("Array output range", "配列の出力範囲", "نطاق ناتج المصفوفة"), range), Field(L("Formula", "数式", "الصيغة"), expression),
            Label(L("The entire output range is one formula. Replace or clear it as a whole; individual output cells remain protected.", "出力範囲全体で 1 つの数式です。範囲全体を置き換え・消去してください。個々の出力セルは保護されます。", "يمثل نطاق الناتج صيغة واحدة. استبدل النطاق أو امسحه بالكامل؛ تظل خلايا الناتج الفردية محمية.")),
            Action(L("Set array formula", "配列数式を設定", "تعيين صيغة مصفوفة"), () => Run("set_array_formula", new() { ["range"] = range.Text, ["formula"] = expression.Text })),
            Action(L("Clear complete array", "配列全体を消去", "مسح المصفوفة بالكامل"), () => Run("clear_array_formula", new() { ["range"] = range.Text })));
    }
    private Control ImportMenu()
    {
        var content = new TextBox { AcceptsReturn = true, TextWrapping = TextWrapping.NoWrap, Width = 460, Height = 180, PlaceholderText = L("Paste delimited data or choose a file", "区切りデータを貼り付けるか、ファイルを選択", "الصق البيانات المفصولة أو اختر ملفًا") };
        var delimiter = new ComboBox { ItemsSource = new[] { L("Comma", "カンマ", "فاصلة"), L("Tab", "タブ", "علامة تبويب"), L("Semicolon", "セミコロン", "فاصلة منقوطة") }, SelectedIndex = 0, Width = 150 };
        var origin = new TextBox { Text = grid.Address, Width = 120 }; var overwrite = new CheckBox { Content = L("Allow replacing existing cells", "既存セルの上書きを許可", "السماح باستبدال الخلايا الموجودة") };
        return NativeUi.Stack(Action(L("Choose file", "ファイルを選択", "اختيار ملف"), async () =>
        {
            if (TopLevel.GetTopLevel(this)?.StorageProvider is not { } storage) return;
            var files = await storage.OpenFilePickerAsync(new() { Title = L("Import table", "表を取り込む", "استيراد جدول"), AllowMultiple = false, FileTypeFilter = [new("CSV / TSV") { Patterns = ["*.csv", "*.tsv", "*.txt"] }] });
            if (files.Count == 0) return; await using var input = await files[0].OpenReadAsync(); using var memory = new MemoryStream(); var buffer = new byte[65536]; int count;
            while ((count = await input.ReadAsync(buffer)) > 0) { if (memory.Length + count > 16 * 1024 * 1024) throw new InvalidDataException(L("Import supports files up to 16 MB.", "16 MB 以下のファイルを取り込めます。", "يدعم الاستيراد ملفات حتى 16 ميجابايت.")); memory.Write(buffer, 0, count); }
            memory.Position = 0; using var reader = new StreamReader(memory, Encoding.UTF8, true); content.Text = await reader.ReadToEndAsync(); delimiter.SelectedIndex = files[0].Name.EndsWith(".tsv", StringComparison.OrdinalIgnoreCase) ? 1 : 0;
        }), content, NativeUi.Row(Field(L("Delimiter", "区切り文字", "الفاصل"), delimiter), Field(L("Start cell", "開始セル", "خلية البداية"), origin)), overwrite,
            Action(L("Import into sheet", "シートに取り込む", "الاستيراد إلى الورقة"), () => Run("import_delimited", new() { ["content"] = content.Text, ["delimiter"] = new[] { ",", "\t", ";" }[Math.Max(0, delimiter.SelectedIndex)], ["address"] = origin.Text, ["overwrite"] = overwrite.IsChecked == true })));
    }
    private Control InsertMenu() => NativeUi.Stack(Menu(L("Pictures", "画像", "صور"), PicturesMenu), Menu(L("Chart", "グラフ", "مخطط"), ChartMenu), Menu(L("Pivot table", "ピボットテーブル", "جدول محوري"), PivotMenu), Menu(L("Slicer", "スライサー", "مقسم بيانات"), SlicerMenu),
        Action(L("Sum above cell", "上のセルを合計", "جمع الخلايا أعلاه"), () => { if (grid.State.Row <= 1) throw new ArgumentException(L("Select a result cell below the numbers.", "数値の下にある結果セルを選択してください。", "حدد خلية نتيجة أسفل الأرقام.")); return Run("set_cell", new() { ["address"] = grid.Address, ["formula"] = "SUM(" + SpreadsheetGrid.ColumnName(grid.State.Column) + "1:" + SpreadsheetGrid.ColumnName(grid.State.Column) + (grid.State.Row - 1) + ")" }); }));
    private Control ChartMenu()
    {
        var range = new TextBox { Text = grid.Selection.Contains(':') ? grid.Selection : UsedRangeText(), Width = 260 }; var title = new TextBox { Text = L("Chart", "グラフ", "مخطط"), Width = 260 };
        var type = new ComboBox { ItemsSource = ChartEditorData.Labels(vm.Text.Language), SelectedIndex = 0, Width = 180 };
        return NativeUi.Stack(new TextBlock { Text = L("Scatter: X then Y columns. Bubble: X, then Y/size pairs. Stock: labels then Open/High/Low/Close. Combination: columns plus lines.", "散布図は X・Y 列、バブルは X 列と Y・サイズの組、株価は項目と始値・高値・安値・終値です。組み合わせは縦棒と折れ線です。", "المبعثر: X ثم Y. الفقاعي: X ثم أزواج Y والحجم. الأسهم: التسميات ثم الافتتاح/الأعلى/الأدنى/الإغلاق. المركب: أعمدة وخطوط."), TextWrapping = TextWrapping.Wrap, MaxWidth = 340 }, Field(L("Source range · labels in first column", "データ範囲 · 先頭列は項目名", "نطاق المصدر · التسميات في العمود الأول"), range), Field(L("Title", "タイトル", "العنوان"), title), Field(L("Chart type", "グラフの種類", "نوع المخطط"), type), Action(L("Insert chart", "グラフを挿入", "إدراج مخطط"), () => Run("create_chart", new() { ["range"] = range.Text, ["title"] = title.Text, ["type"] = ChartEditorData.Types[Math.Max(0, type.SelectedIndex)], ["headers"] = true })));
    }
    private Control PivotMenu()
    {
        var range = new TextBox { Text = grid.Selection.Contains(':') ? grid.Selection : UsedRangeText(), Width = 260 }; var rowField = new TextBox { Width = 260 }; var columnField = new TextBox { Width = 260 }; var valueField = new TextBox { Width = 260 };
        var destination = new ComboBox { ItemsSource = vm.Worksheets.Select(w => w.Name).ToArray(), SelectedIndex = Array.FindIndex(vm.Worksheets.ToArray(), w => w.Id == selected.Id), Width = 220 };
        var at = new TextBox { Text = SpreadsheetGrid.ColumnName(Math.Min(16380, UsedRange().C2 + 2)) + "1", Width = 100 };
        var aggregation = new ComboBox { ItemsSource = new[] { L("Sum", "合計", "مجموع"), L("Count", "個数", "عدد"), L("Average", "平均", "متوسط"), L("Minimum", "最小", "أدنى"), L("Maximum", "最大", "أعلى") }, SelectedIndex = 0, Width = 150 };
        return NativeUi.Stack(Field(L("Source range including headers", "見出しを含むデータ範囲", "نطاق المصدر بما في ذلك العناوين"), range),
            Field(L("Row fields · comma-separated header names", "行フィールド · 見出し名をカンマ区切り", "حقول الصفوف · أسماء العناوين مفصولة بفواصل"), rowField), Field(L("Column fields · optional", "列フィールド · 任意", "حقول الأعمدة · اختياري"), columnField),
            Field(L("Value field · header name", "値フィールド · 見出し名", "حقل القيمة · اسم العنوان"), valueField), Field(L("Aggregation", "集計方法", "التجميع"), aggregation),
            NativeUi.Row(Field(L("Destination sheet", "出力先シート", "ورقة الوجهة"), destination), Field(L("Start cell", "開始セル", "خلية البداية"), at)),
            Action(L("Create pivot", "ピボットを作成", "إنشاء جدول محوري"), () => Run("create_pivot", new() { ["range"] = range.Text, ["destinationSheetId"] = vm.Worksheets[Math.Max(0, destination.SelectedIndex)].Id, ["address"] = at.Text,
                ["rowFields"] = Strings((rowField.Text ?? "").Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)), ["columnFields"] = Strings((columnField.Text ?? "").Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)), ["values"] = new JsonArray(new JsonObject { ["field"] = valueField.Text, ["aggregate"] = new[] { "sum", "count", "average", "min", "max" }[Math.Max(0, aggregation.SelectedIndex)] }) })));
    }
    private Control SheetMenu()
    {
        var name = new TextBox { Text = selected.Name, Width = 240 }; var count = new NumericUpDown { Minimum = 1, Maximum = 10000, Value = 1, Width = 90 };
        var height = new NumericUpDown { Minimum = 0, Maximum = 409, Value = 18.75m, Width = 100 }; var width = new NumericUpDown { Minimum = 0, Maximum = 255, Value = 15, Width = 100 };
        var index = Array.FindIndex(vm.Worksheets.ToArray(), w => w.Id == selected.Id);
        return NativeUi.Stack(Field(L("Sheet name", "シート名", "اسم الورقة"), name), NativeUi.Row(Action(L("Rename", "名前を変更", "إعادة تسمية"), () => Run("rename_sheet", new() { ["name"] = name.Text })), Action(L("Add sheet", "シートを追加", "إضافة ورقة"), () => Run("add_sheet", new() { ["name"] = name.Text }))),
            NativeUi.Row(Action(L("Move left", "左へ移動", "نقل لليسار"), () => Run("move_sheet", new() { ["index"] = Math.Max(0, index - 1) })), Action(L("Move right", "右へ移動", "نقل لليمين"), () => Run("move_sheet", new() { ["index"] = Math.Min(vm.Worksheets.Count - 1, index + 1) }))),
            Field(L("Rows / columns to insert or delete", "挿入・削除する行または列の数", "عدد الصفوف / الأعمدة للإدراج أو الحذف"), count),
            NativeUi.Row(Action(L("Insert rows", "行を挿入", "إدراج صفوف"), () => Run("insert_rows", new() { ["index"] = grid.SelectedRange.R1, ["count"] = (int)(count.Value ?? 1) })), Action(L("Delete rows", "行を削除", "حذف صفوف"), () => Run("delete_rows", new() { ["index"] = grid.SelectedRange.R1, ["count"] = (int)(count.Value ?? 1) }))),
            NativeUi.Row(Action(L("Insert columns", "列を挿入", "إدراج أعمدة"), () => Run("insert_columns", new() { ["index"] = grid.SelectedRange.C1, ["count"] = (int)(count.Value ?? 1) })), Action(L("Delete columns", "列を削除", "حذف أعمدة"), () => Run("delete_columns", new() { ["index"] = grid.SelectedRange.C1, ["count"] = (int)(count.Value ?? 1) }))),
            NativeUi.Row(Field(L("Row height (pt)", "行の高さ（pt）", "ارتفاع الصف (نقطة)"), height), Action(L("Set row height", "行の高さを設定", "تعيين ارتفاع الصف"), () => Run("set_row_height", new() { ["index"] = grid.SelectedRange.R1, ["count"] = grid.SelectedRange.R2 - grid.SelectedRange.R1 + 1, ["height"] = (double)(height.Value ?? 18.75m) }))),
            NativeUi.Row(Field(L("Column width", "列の幅", "عرض العمود"), width), Action(L("Set column width", "列の幅を設定", "تعيين عرض العمود"), () => Run("set_column_width", new() { ["index"] = grid.SelectedRange.C1, ["count"] = grid.SelectedRange.C2 - grid.SelectedRange.C1 + 1, ["width"] = (double)(width.Value ?? 15) }))),
            Action(L("Delete this worksheet", "このシートを削除", "حذف ورقة العمل هذه"), () => Run("delete_sheet", new())));
    }
    private Control ViewMenu()
    {
        var rows = new NumericUpDown { Minimum = 0, Maximum = 1048575, Value = Math.Max(0, grid.State.Row - 1), Width = 100 }; var columns = new NumericUpDown { Minimum = 0, Maximum = 16383, Value = Math.Max(0, grid.State.Column - 1), Width = 100 };
        var zoom = new Slider { Minimum = 50, Maximum = 200, Value = grid.State.Zoom * 100, TickFrequency = 10, Width = 260 }; zoom.ValueChanged += (_, _) => { grid.State.Zoom = zoom.Value / 100; grid.InvalidateVisual(); };
        return NativeUi.Stack(Field(L("Zoom", "ズーム", "التكبير"), zoom), NativeUi.Row(Field(L("Freeze rows", "固定する行数", "تثبيت الصفوف"), rows), Field(L("Freeze columns", "固定する列数", "تثبيت الأعمدة"), columns)),
            NativeUi.Row(Action(L("Freeze panes", "ウィンドウ枠を固定", "تثبيت الأجزاء"), () => Run("freeze_panes", new() { ["rows"] = (int)(rows.Value ?? 0), ["columns"] = (int)(columns.Value ?? 0) })), Action(L("Unfreeze", "固定を解除", "إلغاء التثبيت"), () => Run("freeze_panes", new() { ["rows"] = 0, ["columns"] = 0 }))),
            Menu(L("Page layout", "ページ設定", "تخطيط الصفحة"), PageLayoutMenu),
            Label(L("Arrow keys move · Shift extends selection · F2 edits · Ctrl+C/V copies and pastes · Ctrl+wheel zooms", "矢印キーで移動 · Shift で範囲選択 · F2 で編集 · Ctrl+C/V でコピーと貼り付け · Ctrl+ホイールでズーム", "الأسهم للتنقل · Shift لتوسيع التحديد · F2 للتحرير · Ctrl+C/V للنسخ واللصق · Ctrl+عجلة الفأرة للتكبير")));
    }
    private Control SheetTabs()
    {
        var panel = NativeUi.Row(); panel.Spacing = 2;
        foreach (var worksheet in vm.Worksheets)
        {
            var descriptor = (vm.Structure["sheets"] as JsonArray)?.OfType<JsonObject>().FirstOrDefault(s => S(s, "id") == worksheet.Id); if (S(descriptor, "state", "visible") != "visible") continue;
            var tab = new Button { Content = worksheet.Name, MinHeight = 30, Padding = new(12, 5) }; tab.Classes.Add(worksheet.Id == selected.Id ? "primary" : "quiet"); tab.Click += (_, _) => vm.SelectedWorksheet = worksheet; panel.Children.Add(tab);
        }
        var add = Menu("+", () => { var name = new TextBox { Text = "Sheet" + (vm.Worksheets.Count + 1), Width = 180 }; return NativeUi.Stack(Field(L("Sheet name", "シート名", "اسم الورقة"), name), Action(L("Add sheet", "シートを追加", "إضافة ورقة"), () => Run("add_sheet", new() { ["name"] = name.Text }))); });
        AutomationProperties.SetName(add, L("Add worksheet", "ワークシートを追加", "إضافة ورقة عمل")); panel.Children.Add(add);
        return new ScrollViewer { Content = panel, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled };
    }
    private Control? Objects()
    {
        var charts = (sheet["charts"] as JsonArray)?.OfType<JsonObject>().ToArray() ?? []; var pivots = (sheet["pivots"] as JsonArray)?.OfType<JsonObject>().ToArray() ?? [];
        var slicers = (sheet["slicers"] as JsonArray)?.OfType<JsonObject>().ToArray() ?? [];
        if (charts.Length + pivots.Length + slicers.Length == 0) return null;
        var stack = NativeUi.Stack();
        foreach (var chart in charts)
        {
            var card = NativeUi.Stack(new SpreadsheetChartPreview(chart, vm.Text.Language) { Height = 240, MinWidth = 400 }, Action(L("Delete chart", "グラフを削除", "حذف المخطط"), () => Run("delete_chart", new() { ["chartId"] = chart["id"]!.DeepClone() }))); stack.Children.Add(card);
        }
        foreach (var pivot in pivots)
        {
            var row = NativeUi.Row(Label(S(pivot, "name") + " · " + S(pivot, "range")), Action(L("Refresh pivot", "ピボットを更新", "تحديث الجدول المحوري"), () => Run("refresh_pivot", new() { ["pivotId"] = pivot["id"]!.DeepClone() })), Action(L("Delete pivot", "ピボットを削除", "حذف الجدول المحوري"), () => Run("delete_pivot", new() { ["pivotId"] = pivot["id"]!.DeepClone() }))); stack.Children.Add(row);
        }
        foreach (var slicer in slicers) stack.Children.Add(SlicerCard(slicer));
        var state = StateFor(vm, selected.Id); var expander = new Expander { Header = L("Charts, pivots and slicers", "グラフ、ピボット、スライサー", "المخططات والجداول المحورية ومقسمات البيانات") + " (" + (charts.Length + pivots.Length + slicers.Length) + ")", Content = new ScrollViewer { Content = stack, MaxHeight = 330 }, HorizontalAlignment = HorizontalAlignment.Stretch, IsExpanded = state.ObjectsExpanded };
        expander.PropertyChanged += (_, e) => { if (e.Property == Expander.IsExpandedProperty) state.ObjectsExpanded = expander.IsExpanded; }; return expander;
    }
    private void SelectionChanged()
    {
        updatingFormula = true; address.Text = grid.Selection; formula.Text = grid.Raw(grid.Address); editOriginal = formula.Text ?? ""; updatingFormula = false;
        var values = grid.CellsInSelection().ToArray();
        var numbers = values.Select(cell => double.TryParse(cell.IsChanged ? cell.Text : cell.Data["value"]?.ToString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var n) ? n : double.NaN).Where(double.IsFinite).ToArray();
        status.Text = grid.CalculationError ?? (L("Count", "個数", "العدد") + ": " + values.Count(v => v.Text.Length > 0) + (numbers.Length > 0 ? "  ·  " + L("Sum", "合計", "المجموع") + ": " + numbers.Sum().ToString("G10", CultureInfo.CurrentCulture) + "  ·  " + L("Average", "平均", "المتوسط") + ": " + numbers.Average().ToString("G10", CultureInfo.CurrentCulture) : ""));
    }
    private (int C2, int R2) UsedRange()
    {
        var row = 1; var column = 1; foreach (var cell in selected.Cells) if (SpreadsheetGrid.TryCell(cell.Id, out var r, out var c) && cell.Text.Length > 0) { row = Math.Max(row, r); column = Math.Max(column, c); } return (column, row);
    }
    private string UsedRangeText() { var range = UsedRange(); return "A1:" + SpreadsheetGrid.ColumnName(range.C2) + range.R2; }
    private async Task Clipboard(Key key)
    {
        if (TopLevel.GetTopLevel(this)?.Clipboard is not { } clipboard) return;
        if (key == Key.V)
        {
            if (formula.IsReadOnly) return; var text = await clipboard.TryGetTextAsync(); if (text is null) return;
            var rows = SpreadsheetDelimited.Parse(text, '\t'); var originRow = grid.State.Row; var originColumn = grid.State.Column;
            var edits = new JsonArray(); for (var r = 0; r < rows.Count; r++) for (var c = 0; c < rows[r].Length; c++)
            {
                var value = rows[r][c]; var cell = new JsonObject { ["address"] = SpreadsheetGrid.ColumnName(originColumn + c) + (originRow + r) };
                // Clipboard text is data. Formula entry is explicit in the formula bar.
                cell["value"] = SpreadsheetDelimited.Typed(value); edits.Add(cell);
            }
            if (edits.Count > 10000) throw new ArgumentException(L("Paste up to 10000 cells at once; use CSV import for larger tables.", "一度に貼り付けられるのは 10000 セルです。大きな表は CSV を取り込んでください。", "الصق حتى 10000 خلية في المرة؛ استخدم استيراد CSV للجداول الأكبر."));
            await Run("set_cells", new() { ["cells"] = edits }); return;
        }
        var range = grid.SelectedRange; if ((long)(range.R2 - range.R1 + 1) * (range.C2 - range.C1 + 1) > 100000) throw new ArgumentException(L("Select at most 100000 cells to copy.", "コピーする範囲は 100000 セル以下にしてください。", "حدد 100000 خلية كحد أقصى للنسخ."));
        static string Escape(string value) => value.IndexOfAny(['\t', '\n', '\r', '"']) < 0 ? value : "\"" + value.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"";
        var lines = new List<string>(); for (var r = range.R1; r <= range.R2; r++) lines.Add(string.Join('\t', Enumerable.Range(range.C1, range.C2 - range.C1 + 1).Select(c => Escape(grid.Display(SpreadsheetGrid.ColumnName(c) + r)))));
        await clipboard.SetTextAsync(string.Join('\n', lines)); if (key == Key.X && !formula.IsReadOnly) await Run("clear_cells", new() { ["range"] = grid.Selection });
    }
    private static JsonArray Strings(IEnumerable<string> values) => new(values.Select(v => (JsonNode?)JsonValue.Create(v)).ToArray());
}
