using System.Globalization;
using System.Text.Json.Nodes;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Nawa.Desktop.Controls;

namespace Nawa.Desktop.Views;

internal sealed partial class SpreadsheetEditorSurface
{
    private readonly Canvas cellOverlay = new() { Name = "NawaSheetEditingOverlay", ClipToBounds = true, FlowDirection = FlowDirection.LeftToRight };
    private readonly TextBox cellEditor = new()
    {
        Name = "NawaSheetCellEditor", IsVisible = false, MinWidth = 1, MinHeight = 1,
        AcceptsReturn = false, TextWrapping = TextWrapping.NoWrap, Padding = new(4, 1),
        BorderThickness = new(2), BorderBrush = Brush.Parse("#217346"),
        HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Center,
        ClearSelectionOnLostFocus = false
    };
    private readonly Button validationButton = new() { Name = "NawaSheetValidationList", Content = "▾", Width = 20, Height = 22, MinHeight = 1, Padding = new(0), IsVisible = false };
    private bool editingCell, inlineCellInput, syncingCellInput;
    private string cellInputAddress = "", cellInputOriginal = "";
    private TextBox? activeCellInput;

    private void InitializeCellEditing(Grid viewport)
    {
        cellOverlay.Children.Add(cellEditor); cellOverlay.Children.Add(validationButton); viewport.Children.Add(cellOverlay);
        AutomationProperties.SetName(cellEditor, L("Edit cell", "セルの編集", "تحرير الخلية"));
        AutomationProperties.SetName(validationButton, L("Choose cell value", "セルの値を選択", "اختيار قيمة الخلية"));
        cellEditor.PropertyChanged += (_, change) =>
        {
            if (change.Property == TextBox.TextProperty && !syncingCellInput && editingCell) UpdateCellInput(cellEditor.Text ?? "", true);
            if (change.Property == TextBox.CanUndoProperty || change.Property == TextBox.CanRedoProperty) RefreshCellHistory();
        };
        formula.PropertyChanged += (_, change) => { if (change.Property == TextBox.CanUndoProperty || change.Property == TextBox.CanRedoProperty) RefreshCellHistory(); };
        cellEditor.AddHandler(KeyDownEvent, CellInputKeyDown, RoutingStrategies.Tunnel);
        cellEditor.GotFocus += (_, _) => ActivateCellInput(cellEditor);
        formula.GotFocus += (_, _) => ActivateCellInput(formula);
        grid.ViewportChanged += ArrangeCellEditor;
        grid.PointerSelectionCompleted += async () => await Guard(PaintSelectionFormat);
        grid.ObjectSelectionChanged += () => { if (grid.SelectedImage is not null) SelectDrawing(null, null); RefreshRibbonContext(); };
        grid.ImageBoundsChanged += async (id, args) => { args["imageId"] = id; await Guard(() => Run("set_image_bounds", args)); };
        grid.DeleteImageRequested += async id => await Guard(() => Run("delete_image", new() { ["imageId"] = id }));
        grid.FillRequested += async (source, target, copy) => await Guard(async () =>
        {
            await Run("autofill_range", new() { ["sourceRange"] = source, ["range"] = target, ["mode"] = copy ? "copy" : "auto" });
        });
        validationButton.Click += (_, _) => ShowValidationList();
        grid.AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key == Key.Down && e.KeyModifiers == KeyModifiers.Alt) { ShowValidationList(); e.Handled = true; }
            else if (e.Key == Key.F && e.KeyModifiers.HasFlag(KeyModifiers.Control)) { ShowFindPanel(); e.Handled = true; }
        }, RoutingStrategies.Tunnel);
        var menu = new ContextMenu(); menu.Opening += (_, _) => menu.ItemsSource = CellContextItems(); grid.ContextMenu = menu;
        grid.SizeChanged += (_, _) => ArrangeCellEditor();
        DetachedFromVisualTree += (_, _) => { EndCellInput(); vm.RefreshNativeHistory(false, false); };
    }

    private void BeginCellSession(bool inline)
    {
        if (formula.IsReadOnly || vm.IsClosing) return;
        if (!editingCell)
        {
            cellInputAddress = grid.Address; cellInputOriginal = grid.Raw(cellInputAddress); editingCell = true;
            syncingCellInput = true;
            try { cellEditor.IsUndoEnabled = false; cellEditor.Text = cellInputOriginal; cellEditor.IsUndoEnabled = true; }
            finally { syncingCellInput = false; }
        }
        inlineCellInput = inline; cellEditor.IsVisible = inline; ActivateCellInput(inline ? cellEditor : formula); ArrangeCellEditor(); RefreshCellHistory();
    }
    private void ActivateCellInput(TextBox target)
    {
        if (editingCell && activeCellInput is not null && activeCellInput != target)
        {
            // A switch between the formula bar and cell keeps the preceding
            // native edit as an undo checkpoint in the newly active TextBox.
            var value = target.Text ?? ""; var start = target.SelectionStart; var end = target.SelectionEnd;
            syncingCellInput = updatingFormula = true;
            try { target.IsUndoEnabled = false; target.Text = cellInputOriginal; target.IsUndoEnabled = true; target.Text = value; target.SelectionStart = Math.Min(start, value.Length); target.SelectionEnd = Math.Min(end, value.Length); }
            finally { syncingCellInput = updatingFormula = false; }
        }
        activeCellInput = target; RefreshCellHistory();
    }
    private void BeginCellEdit(string? initial)
    {
        if (formula.IsReadOnly) return;
        BeginCellSession(true);
        var style = grid.CellStyle;
        cellEditor.FontFamily = FontFamily.Parse(S(style, "fontFamily", "Calibri"));
        cellEditor.FontSize = Math.Clamp(double.TryParse(S(style, "fontSize", "11"), CultureInfo.InvariantCulture, out var size) ? size * 96 / 72 * grid.State.Zoom : 14, 7, 150);
        cellEditor.FontWeight = Flag(style, "bold") ? FontWeight.Bold : FontWeight.Normal;
        cellEditor.FontStyle = Flag(style, "italic") ? FontStyle.Italic : FontStyle.Normal;
        cellEditor.Background = TryBrush(S(style, "background"), "#FFFFFF"); cellEditor.Foreground = TryBrush(S(style, "foreground"), "#222222");
        if (initial is not null) cellEditor.Text = initial;
        cellEditor.Focus(); cellEditor.CaretIndex = cellEditor.Text?.Length ?? 0;
    }
    private static IBrush TryBrush(string color, string fallback) => Color.TryParse(color, out var parsed) ? new SolidColorBrush(parsed) : Brush.Parse(fallback);
    private void UpdateCellInput(string value, bool fromCell)
    {
        if (syncingCellInput || formula.IsReadOnly) return;
        if (!editingCell) BeginCellSession(fromCell);
        activeCellInput = fromCell ? cellEditor : formula;
        vm.SetCellDraft(selected.Id, cellInputAddress, value); grid.RefreshCells();
        syncingCellInput = updatingFormula = true;
        try
        {
            if (fromCell) { formula.IsUndoEnabled = false; formula.Text = value; formula.IsUndoEnabled = true; }
            else { cellEditor.IsUndoEnabled = false; cellEditor.Text = value; cellEditor.IsUndoEnabled = true; }
        }
        finally { syncingCellInput = updatingFormula = false; }
        RefreshCellHistory();
    }
    internal Task<bool> NativeCellHistoryAsync(bool redo)
    {
        if (!editingCell || activeCellInput is null) return Task.FromResult(false);
        if (!(redo ? activeCellInput.CanRedo : activeCellInput.CanUndo) && !vm.HasLocalDraft) { EndCellInput(); return Task.FromResult(false); }
        if (redo) activeCellInput.Redo(); else activeCellInput.Undo();
        RefreshCellHistory(); return Task.FromResult(true);
    }
    private void RefreshCellHistory() => vm.RefreshNativeHistory(editingCell && activeCellInput?.CanUndo == true, editingCell && activeCellInput?.CanRedo == true);
    private void EndCellInput()
    {
        editingCell = inlineCellInput = false; cellEditor.IsVisible = false; activeCellInput = null; vm.RefreshNativeHistory(false, false); RefreshValidationButton();
    }
    private void CancelCellInput()
    {
        if (editingCell)
        {
            vm.SetCellDraft(selected.Id, cellInputAddress, cellInputOriginal);
            syncingCellInput = updatingFormula = true;
            try { formula.Text = cellInputOriginal; cellEditor.Text = cellInputOriginal; }
            finally { syncingCellInput = updatingFormula = false; }
            grid.RefreshCells();
        }
        EndCellInput(); grid.Focus();
    }
    private async void CellInputKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Handled) return;
        if (e.Key == Key.Escape) { CancelCellInput(); e.Handled = true; return; }
        if (e.Key == Key.Enter && e.KeyModifiers.HasFlag(KeyModifiers.Alt) && sender is TextBox box)
        {
            var start = Math.Min(box.SelectionStart, box.SelectionEnd); var end = Math.Max(box.SelectionStart, box.SelectionEnd); var value = box.Text ?? "";
            box.Text = value[..start] + "\n" + value[end..]; box.CaretIndex = start + 1; e.Handled = true; return;
        }
        if (e.Key is not (Key.Enter or Key.Tab)) return;
        e.Handled = true;
        var row = grid.State.Row; var column = grid.State.Column; var backwards = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
        await Guard(async () =>
        {
            await Commit(); if (vm.HasLocalDraft) return;
            if (!e.KeyModifiers.HasFlag(KeyModifiers.Control)) grid.Select(row + (e.Key == Key.Enter ? backwards ? -1 : 1 : 0), column + (e.Key == Key.Tab ? backwards ? -1 : 1 : 0));
            grid.Focus();
        });
    }
    private void ArrangeCellEditor()
    {
        if (editingCell && inlineCellInput && SpreadsheetGrid.TryCell(cellInputAddress, out var row, out var col) && grid.CellBounds(row, col) is { } rect)
        {
            Canvas.SetLeft(cellEditor, rect.X - 1); Canvas.SetTop(cellEditor, rect.Y - 1);
            cellEditor.Width = Math.Max(24, rect.Width + 2); cellEditor.Height = Math.Max(24, rect.Height + 2); cellEditor.IsVisible = true;
        }
        else cellEditor.IsVisible = false;
        RefreshValidationButton();
    }
    private string[] ValidationChoices()
    {
        foreach (var rule in (sheet["dataValidations"] as JsonArray)?.OfType<JsonObject>() ?? [])
        {
            if (S(rule, "type") != "list" || !Flag(rule, "showDropDown")) continue;
            var applies = S(rule, "range").Split(' ', StringSplitOptions.RemoveEmptyEntries).Any(text => SpreadsheetGrid.TryRange(text, out var range) && grid.State.Row >= range.R1 && grid.State.Row <= range.R2 && grid.State.Column >= range.C1 && grid.State.Column <= range.C2);
            if (!applies) continue;
            var source = S(rule, "formula1");
            if (source.Length >= 2 && source.StartsWith('"') && source.EndsWith('"')) return source[1..^1].Split(',');
        }
        return [];
    }
    private void RefreshValidationButton()
    {
        validationButton.IsVisible = false;
        if (grid is null || formula.IsReadOnly || ValidationChoices().Length == 0 || grid.CellBounds(grid.State.Row, grid.State.Column) is not { } bounds) return;
        Canvas.SetLeft(validationButton, Math.Max(bounds.X, bounds.Right - validationButton.Width)); Canvas.SetTop(validationButton, bounds.Y + Math.Max(0, (bounds.Height - validationButton.Height) / 2));
        validationButton.IsVisible = !inlineCellInput;
    }
    private void ShowValidationList()
    {
        var choices = ValidationChoices(); if (choices.Length == 0 || formula.IsReadOnly) return;
        var list = new ListBox { Name = "NawaSheetValidationChoices", ItemsSource = choices, MinWidth = 140, MaxHeight = 260, SelectedItem = grid.Raw(grid.Address) };
        var flyout = new Flyout { Content = list, Placement = PlacementMode.Bottom }; validationButton.Flyout = flyout;
        list.SelectionChanged += async (_, _) =>
        {
            if (list.SelectedItem is not string value) return;
            var target = grid.Address; flyout.Hide(); EndCellInput();
            await Guard(() => Run("set_cell", new() { ["address"] = target, ["value"] = value }));
        };
        flyout.ShowAt(validationButton.IsVisible ? validationButton : grid); list.Focus();
    }
    private Task FillSelection(bool down)
    {
        var range = grid.SelectedRange;
        if (down && range.R1 == range.R2 || !down && range.C1 == range.C2) return Task.CompletedTask;
        var source = down ? (range.C1, range.R1, range.C2, range.R1) : (range.C1, range.R1, range.C1, range.R2);
        return Run("autofill_range", new() { ["sourceRange"] = SpreadsheetGrid.RangeText(source), ["range"] = grid.Selection, ["mode"] = "copy" });
    }
    private MenuItem ContextItem(string title, Func<Task> action, bool mutating = true)
    {
        var item = new MenuItem { Header = title, IsEnabled = !mutating || !formula.IsReadOnly };
        item.Click += async (_, _) => await Guard(action); return item;
    }
    private object[] CellContextItems()
    {
        if (grid.SelectedImage is { } image) return [ContextItem(L("Position and crop…", "位置とトリミング…", "الموضع والاقتصاص…"), () => { new Flyout { Content = PictureOptions(image) }.ShowAt(grid); return Task.CompletedTask; }), ContextItem(L("Delete picture", "画像を削除", "حذف الصورة"), () => Run("delete_image", new() { ["imageId"] = S(image, "id") }))];
        var items = new List<object>
        {
            ContextItem(L("Cut", "切り取り", "قص"), () => Clipboard(Key.X)), ContextItem(L("Copy", "コピー", "نسخ"), () => Clipboard(Key.C), false),
            ContextItem(L("Paste", "貼り付け", "لصق"), () => Clipboard(Key.V)),
            new MenuItem { Header = L("Paste Special", "形式を選択して貼り付け", "لصق خاص"), ItemsSource = new[]
            {
                ContextItem(L("Values", "値", "قيم"), () => PasteClipboardAsync("values")), ContextItem(L("Formulas", "数式", "صيغ"), () => PasteClipboardAsync("formulas")),
                ContextItem(L("Formatting", "書式", "تنسيق"), () => PasteClipboardAsync("formats")), ContextItem(L("Transpose", "行と列を入れ替え", "تبديل الصفوف والأعمدة"), () => PasteClipboardAsync("all", true))
            } }, new Separator(), ContextItem(L("Clear contents", "内容をクリア", "مسح المحتوى"), () => Run("clear_cells", new() { ["range"] = BoundedSelection() }))
        };
        if (grid.State.SelectionKind == SpreadsheetSelectionKind.Rows)
        {
            var range = grid.SelectedRange; var count = range.R2 - range.R1 + 1;
            items.Add(ContextItem(L("Insert rows above", "上に行を挿入", "إدراج صفوف أعلى"), () => Run("insert_rows", new() { ["index"] = range.R1, ["count"] = count })));
            items.Add(ContextItem(L("Delete rows", "行を削除", "حذف الصفوف"), () => Run("delete_rows", new() { ["index"] = range.R1, ["count"] = count })));
            items.Add(ContextItem(L("AutoFit row height", "行の高さを自動調整", "احتواء تلقائي لارتفاع الصف"), () => AutoFit(true, range.R1)));
            items.Add(ContextItem(L("Hide rows", "行を非表示", "إخفاء الصفوف"), () => Run("set_row_height", new() { ["index"] = range.R1, ["count"] = count, ["height"] = 0 })));
            items.Add(ContextItem(L("Unhide selected rows", "選択した行を再表示", "إظهار الصفوف المحددة"), () => Run("set_row_height", new() { ["index"] = range.R1, ["count"] = count, ["height"] = 18.75 })));
        }
        else if (grid.State.SelectionKind == SpreadsheetSelectionKind.Columns)
        {
            var range = grid.SelectedRange; var count = range.C2 - range.C1 + 1;
            items.Add(ContextItem(L("Insert columns left", "左に列を挿入", "إدراج أعمدة يسارًا"), () => Run("insert_columns", new() { ["index"] = range.C1, ["count"] = count })));
            items.Add(ContextItem(L("Delete columns", "列を削除", "حذف الأعمدة"), () => Run("delete_columns", new() { ["index"] = range.C1, ["count"] = count })));
            items.Add(ContextItem(L("AutoFit column width", "列の幅を自動調整", "احتواء تلقائي لعرض العمود"), () => AutoFit(false, range.C1)));
            items.Add(ContextItem(L("Hide columns", "列を非表示", "إخفاء الأعمدة"), () => Run("set_column_width", new() { ["index"] = range.C1, ["count"] = count, ["width"] = 0 })));
            items.Add(ContextItem(L("Unhide selected columns", "選択した列を再表示", "إظهار الأعمدة المحددة"), () => Run("set_column_width", new() { ["index"] = range.C1, ["count"] = count, ["width"] = 15 })));
        }
        items.Add(new Separator()); items.Add(ContextItem(L("Format cells…", "セルの書式設定…", "تنسيق الخلايا…"), () => { new Flyout { Content = FormatMenu() }.ShowAt(grid); return Task.CompletedTask; }));
        items.Add(ContextItem(L("Choose from list", "リストから選択", "اختيار من القائمة"), () => { ShowValidationList(); return Task.CompletedTask; }));
        return items.ToArray();
    }
    private string BoundedSelection()
    {
        var range = grid.SelectedRange; var used = UsedRange();
        if (grid.State.SelectionKind is SpreadsheetSelectionKind.Rows or SpreadsheetSelectionKind.All) range.C2 = used.C2;
        if (grid.State.SelectionKind is SpreadsheetSelectionKind.Columns or SpreadsheetSelectionKind.All) range.R2 = used.R2;
        range.C2 = Math.Max(range.C1, range.C2); range.R2 = Math.Max(range.R1, range.R2);
        return SpreadsheetGrid.RangeText(range);
    }
    private Task AutoFit(bool rows, int index)
    {
        var pixels = rows ? 25d : 24d;
        foreach (var cell in selected.Cells)
        {
            if (!SpreadsheetGrid.TryCell(cell.Id, out var row, out var col) || (rows ? row : col) != index) continue;
            var style = cell.Data["style"] as JsonObject;
            var size = double.TryParse(S(style, "fontSize", "11"), CultureInfo.InvariantCulture, out var value) ? value * 96 / 72 : 14.6667;
            var text = new FormattedText(grid.Display(cell.Id), CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
                new Typeface(S(style, "fontFamily", "Calibri"), Flag(style, "italic") ? FontStyle.Italic : FontStyle.Normal, Flag(style, "bold") ? FontWeight.Bold : FontWeight.Normal), size, Brushes.Black);
            if (rows && Flag(style, "wrapText")) text.MaxTextWidth = Math.Max(12, (grid.CellBounds(row, col)?.Width ?? 110 * grid.State.Zoom) / grid.State.Zoom - 8);
            pixels = Math.Max(pixels, rows ? text.Height + 6 : text.Width + 12);
        }
        return Run(rows ? "set_row_height" : "set_column_width", new() { ["index"] = index, [rows ? "height" : "width"] = rows ? Math.Clamp(pixels * 72 / 96, 1, 409) : Math.Clamp((pixels - 5) / 7, 1, 255) });
    }
    private Control FunctionMenu()
    {
        var list = NativeUi.Stack();
        foreach (var expression in new[] { "SUM(A1:A10)", "AVERAGE(A1:A10)", "COUNT(A1:A10)", "MAX(A1:A10)", "MIN(A1:A10)", "IF(A1>0,\"Yes\",\"No\")", "SUMIF(A1:A10,\">0\",B1:B10)", "IFERROR(A1/B1,0)", "XLOOKUP(A1,B1:B10,C1:C10)", "CONCAT(A1,B1)" })
        {
            var button = ViewAction(expression, () => { BeginCellEdit("=" + expression); cellEditor.SelectAll(); return Task.CompletedTask; });
            button.IsEnabled = !formula.IsReadOnly; list.Children.Add(button);
        }
        return list;
    }
    private void ShowFindPanel()
    {
        var find = new TextBox { Name = "NawaSheetFind", MinWidth = 250, PlaceholderText = L("Find in worksheet", "シート内を検索", "بحث في الورقة") };
        var matchCase = new CheckBox { Content = L("Match case", "大文字と小文字を区別", "مطابقة حالة الأحرف") };
        var message = new TextBlock();
        void FindNext(bool backwards)
        {
            if (string.IsNullOrEmpty(find.Text)) return;
            var matches = selected.Cells.Where(c => c.Text.Contains(find.Text, matchCase.IsChecked == true ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase))
                .Select(c => { SpreadsheetGrid.TryCell(c.Id, out var r, out var col); return (Row: r, Column: col); }).OrderBy(c => c.Row).ThenBy(c => c.Column).ToArray();
            if (matches.Length == 0) { message.Text = L("No matches", "一致なし", "لا توجد نتائج"); return; }
            var active = Array.FindIndex(matches, c => c.Row == grid.State.Row && c.Column == grid.State.Column);
            var next = matches[(active + (backwards ? matches.Length - 1 : 1) + matches.Length) % matches.Length]; grid.Select(next.Row, next.Column);
            message.Text = (Array.IndexOf(matches, next) + 1).ToString(CultureInfo.CurrentCulture) + " / " + matches.Length;
        }
        var flyout = new Flyout { Content = NativeUi.Stack(find, matchCase, NativeUi.Row(ViewAction(L("Previous", "前へ", "السابق"), () => { FindNext(true); return Task.CompletedTask; }), ViewAction(L("Next", "次へ", "التالي"), () => { FindNext(false); return Task.CompletedTask; })), message), Placement = PlacementMode.TopEdgeAlignedRight };
        find.KeyDown += (_, e) => { if (e.Key == Key.Enter) { FindNext(e.KeyModifiers.HasFlag(KeyModifiers.Shift)); e.Handled = true; } };
        flyout.ShowAt(grid); find.Focus();
    }
    public JsonObject? CaptureSelection()
    {
        if (grid is null) return null;
        if (grid.SelectedImage is { } image) return CaptureObjectSelection("image", image);
        if (CurrentFloatingObject() is { } drawing) return CaptureObjectSelection(grid.State.SelectedDrawingKind!, drawing);
        var range = grid.SelectedRange;
        if ((long)(range.C2 - range.C1 + 1) * (range.R2 - range.R1 + 1) > 10000) throw new InvalidOperationException(L("Select a range of up to 10000 cells for selection chat.", "選択範囲のチャットでは 10000 セル以内を選択してください。", "حدد نطاقًا لا يتجاوز 10000 خلية للدردشة حول التحديد."));
        var text = string.Join('\n', grid.CellsInSelection().Select(cell => cell.Id + ": " + cell.Text));
        if (text.Length > 64000) throw new InvalidOperationException(L("This selection exceeds 64000 text characters. Choose a smaller range for selection chat.", "選択範囲の文字数が 64000 を超えています。より小さい範囲を選択してください。", "يتجاوز هذا التحديد 64000 حرف. اختر نطاقًا أصغر للدردشة حول التحديد."));
        return new JsonObject { ["documentId"] = vm.Id, ["kind"] = "sheets", ["revision"] = vm.Revision, ["draftGeneration"] = vm.DraftGeneration,
            ["sheetId"] = selected.Id, ["sheetName"] = selected.Name, ["range"] = grid.Selection, ["activeCell"] = grid.Address, ["text"] = text };
    }
    private JsonObject CaptureObjectSelection(string kind, JsonObject model)
    {
        var layout = new Nawa.Documents.SpreadsheetImageLayout(sheet); var bounds = layout.Bounds(model); var at = layout.CellAt(bounds.X, bounds.Y);
        var anchor = new JsonObject { ["address"] = SpreadsheetGrid.ColumnName(at.Column) + at.Row, ["x"] = bounds.X, ["y"] = bounds.Y, ["width"] = bounds.Width, ["height"] = bounds.Height };
        var text = new System.Text.StringBuilder();
        void Line(string line)
        {
            text.AppendLine(line);
            if (text.Length > 64000) throw new InvalidOperationException(L("This object's selection text exceeds 64000 characters. Use file chat for the complete object.", "このオブジェクトの選択テキストは 64000 文字を超えています。全体についてはファイル チャットを使用してください。", "يتجاوز نص هذا الكائن 64000 حرف. استخدم دردشة الملف للكائن الكامل."));
        }
        Line(kind + ": " + (kind == "chart" ? S(model, "title") : kind == "slicer" ? S(model, "caption") : S(model, "name")));
        Line("Worksheet: " + selected.Name + " · Anchor: " + anchor["address"]);
        Line("Position: " + bounds.X.ToString("0.##", CultureInfo.InvariantCulture) + ", " + bounds.Y.ToString("0.##", CultureInfo.InvariantCulture) + " px · Size: " + bounds.Width.ToString("0.##", CultureInfo.InvariantCulture) + " × " + bounds.Height.ToString("0.##", CultureInfo.InvariantCulture) + " px");
        if (kind == "chart")
        {
            Line("Chart type: " + S(model, "type"));
            foreach (var series in (model["series"] as JsonArray ?? []).OfType<JsonObject>())
            {
                Line("Series: " + S(series, "name")); var values = series["values"] as JsonArray ?? []; var categories = series["categories"] as JsonArray ?? []; var xs = series["xValues"] as JsonArray ?? []; var sizes = series["bubbleSizes"] as JsonArray ?? [];
                for (var i = 0; i < values.Count; i++)
                {
                    if (S(series, "type") is "scatter" or "bubble") Line("X: " + (i < xs.Count ? xs[i]?.ToString() ?? "(blank)" : "(blank)") + " · Y: " + (values[i]?.ToString() ?? "(blank)") + (S(series, "type") == "bubble" ? " · Size: " + (i < sizes.Count ? sizes[i]?.ToString() ?? "(blank)" : "(blank)") : ""));
                    else Line((i < categories.Count ? categories[i]?.ToString() ?? "" : (i + 1).ToString(CultureInfo.InvariantCulture)) + ": " + (values[i]?.ToString() ?? "(blank)"));
                }
            }
        }
        else if (kind == "slicer")
        {
            Line("Field: " + S(model, "field")); Line("Pivot: " + S(model, "pivotId"));
            foreach (var item in (model["items"] as JsonArray ?? []).OfType<JsonObject>()) Line((Flag(item, "selected") ? "Selected: " : "Not selected: ") + S(item, "label"));
        }
        else Line("Description: " + S(model, "altText"));
        return new JsonObject { ["documentId"] = vm.Id, ["kind"] = "sheets", ["scope"] = "object", ["revision"] = vm.Revision, ["draftGeneration"] = vm.DraftGeneration,
            ["sheetId"] = selected.Id, ["sheetName"] = selected.Name, ["objectKind"] = kind, ["objectId"] = S(model, "id"), ["anchor"] = anchor, ["text"] = text.ToString().TrimEnd() };
    }
}
