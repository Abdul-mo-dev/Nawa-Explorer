using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json.Nodes;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Nawa.Desktop.Controls;
using Nawa.Documents;
using Nawa.Presentation.ViewModels;

namespace Nawa.Desktop.Views;

internal sealed partial class SpreadsheetEditorSurface
{
    private static readonly DataFormat<string> SheetClipboardFormat = DataFormat.CreateStringApplicationFormat("org.nawa.spreadsheet.cells.v1");
    private sealed class CutRange { public string Token = ""; public string SheetId = ""; public string Range = ""; public long Revision; }
    private static readonly ConditionalWeakTable<DocumentTabViewModel, CutRange> CutRanges = new();
    private static readonly ConditionalWeakTable<DocumentTabViewModel, JsonObject> FormatPainterRanges = new();

    private async Task ToggleFormatPainter()
    {
        if (FormatPainterRanges.Remove(vm)) { RefreshRibbonSelection(); return; }
        await Commit(); SpreadsheetGrid.TryRange(BoundedSelection(), out var range); FormatPainterRanges.Add(vm, CaptureClipboard(range));
        RefreshRibbonSelection(); status.Text = L("Select the cells to receive this formatting.", "書式を適用するセルを選択してください。", "حدد الخلايا التي تريد تطبيق هذا التنسيق عليها."); grid.Focus();
    }
    private async Task PaintSelectionFormat()
    {
        if (formula.IsReadOnly || !FormatPainterRanges.TryGetValue(vm, out var source)) return;
        FormatPainterRanges.Remove(vm); RefreshRibbonSelection();
        SpreadsheetGrid.TryRange(BoundedSelection(), out var range);
        var rows = source["rows"]!.GetValue<int>(); var columns = source["columns"]!.GetValue<int>();
        if (range.R1 == range.R2 && range.C1 == range.C2) { range.R2 += rows - 1; range.C2 += columns - 1; }
        if ((long)(range.C2 - range.C1 + 1) * (range.R2 - range.R1 + 1) > 10000 || range.C2 > 16384 || range.R2 > 1048576) throw new ArgumentException(L("Paint formatting on up to 10000 cells at once.", "一度に 10000 セルまで書式を適用できます。", "طبّق التنسيق على 10000 خلية كحد أقصى في المرة."));
        var lookup = source["cells"]!.AsArray().OfType<JsonObject>().ToDictionary(c => (c["row"]!.GetValue<int>(), c["column"]!.GetValue<int>())); var edits = new JsonArray();
        for (var row = range.R1; row <= range.R2; row++) for (var column = range.C1; column <= range.C2; column++)
        {
            var format = lookup.GetValueOrDefault(((row - range.R1) % rows, (column - range.C1) % columns))?["format"];
            edits.Add(new JsonObject { ["address"] = SpreadsheetGrid.ColumnName(column) + row, ["format"] = format?.DeepClone() ?? new JsonObject() });
        }
        await Run("paste_cells", new() { ["mode"] = "formats", ["cells"] = edits });
    }

    private async Task CopyOrPasteAsync(Key key)
    {
        if (key == Key.V) { await PasteClipboardAsync("all"); return; }
        if (TopLevel.GetTopLevel(this)?.Clipboard is not { } clipboard) return;
        if (key == Key.X && formula.IsReadOnly) return;
        await Commit();
        SpreadsheetGrid.TryRange(BoundedSelection(), out var range); var payload = CaptureClipboard(range);
        CutRanges.Remove(vm);
        if (key == Key.X)
        {
            var cut = new CutRange { Token = Guid.NewGuid().ToString("N"), SheetId = selected.Id, Range = SpreadsheetGrid.RangeText(range), Revision = vm.Revision };
            CutRanges.Add(vm, cut); payload["cutToken"] = cut.Token;
        }
        var map = ((JsonArray)payload["cells"]!).OfType<JsonObject>().ToDictionary(c => (c["row"]!.GetValue<int>(), c["column"]!.GetValue<int>()));
        static string Quote(string value) => value.IndexOfAny(['\t', '\n', '\r', '"']) < 0 ? value : "\"" + value.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"";
        var text = new StringBuilder();
        for (var row = 0; row <= range.R2 - range.R1; row++)
        {
            if (row > 0) text.AppendLine();
            for (var column = 0; column <= range.C2 - range.C1; column++) { if (column > 0) text.Append('\t'); text.Append(Quote(map.GetValueOrDefault((row, column))?["display"]?.ToString() ?? "")); }
        }
        var item = EditorClipboard.CreateHtmlTextItem(SpreadsheetClipboardCodec.ToHtml(payload), text.ToString()); item.Set(SheetClipboardFormat, payload.ToJsonString());
        var data = new DataTransfer(); data.Add(item); await clipboard.SetDataAsync(data);
        status.Text = key == Key.X ? L("Cut cells — choose a destination and paste.", "切り取りました。貼り付け先を選択してください。", "تم تحديد الخلايا للقص؛ اختر الوجهة والصق.") : L("Copied cells", "セルをコピーしました", "تم نسخ الخلايا");
    }

    private JsonObject CaptureClipboard((int C1, int R1, int C2, int R2) range)
    {
        if ((long)(range.C2 - range.C1 + 1) * (range.R2 - range.R1 + 1) > 10000) throw new ArgumentException(L("Copy up to 10000 cells at once.", "一度に 10000 セルまでコピーできます。", "انسخ حتى 10000 خلية في المرة."));
        var sourceSheet = (vm.Structure["sheets"] as JsonArray)?.OfType<JsonObject>().FirstOrDefault(s => S(s, "id") == selected.Id) ?? sheet;
        var sourceCells = (sourceSheet["cells"] as JsonArray ?? []).OfType<JsonObject>().ToDictionary(c => S(c, "address"), StringComparer.OrdinalIgnoreCase);
        var cells = new JsonArray();
        for (var row = range.R1; row <= range.R2; row++) for (var col = range.C1; col <= range.C2; col++)
        {
            var address = SpreadsheetGrid.ColumnName(col) + row.ToString(CultureInfo.InvariantCulture); var source = sourceCells.GetValueOrDefault(address);
            cells.Add(new JsonObject { ["row"] = row - range.R1, ["column"] = col - range.C1, ["sourceAddress"] = address,
                ["value"] = source?["value"]?.DeepClone(), ["formula"] = source?["formula"]?.DeepClone(), ["display"] = source?["formattedValue"]?.ToString() ?? source?["value"]?.ToString() ?? "",
                ["format"] = source?["style"]?.DeepClone() ?? new JsonObject() });
        }
        var merges = new JsonArray();
        foreach (var merge in sourceSheet["mergedRanges"] as JsonArray ?? [])
        {
            if (!SpreadsheetGrid.TryRange(merge?.ToString(), out var m) || m.C2 < range.C1 || m.C1 > range.C2 || m.R2 < range.R1 || m.R1 > range.R2) continue;
            if (m.C1 < range.C1 || m.C2 > range.C2 || m.R1 < range.R1 || m.R2 > range.R2) throw new ArgumentException(L("Select the entire merged cell before copying.", "結合されたセル全体を選択してコピーしてください。", "حدد الخلية المدمجة كاملة قبل النسخ."));
            merges.Add(new JsonObject { ["row"] = m.R1 - range.R1, ["column"] = m.C1 - range.C1, ["rowSpan"] = m.R2 - m.R1 + 1, ["columnSpan"] = m.C2 - m.C1 + 1 });
        }
        return new JsonObject { ["version"] = 1, ["documentId"] = vm.Id, ["sheetId"] = selected.Id, ["sheetName"] = selected.Name, ["rows"] = range.R2 - range.R1 + 1, ["columns"] = range.C2 - range.C1 + 1, ["cells"] = cells, ["merges"] = merges };
    }

    private async Task PasteClipboardAsync(string mode, bool transpose = false, bool skipBlanks = false)
    {
        if (formula.IsReadOnly) return;
        if (TopLevel.GetTopLevel(this)?.Clipboard is not { } clipboard) return;
        JsonObject? payload = null;
        var native = await clipboard.TryGetValueAsync(SheetClipboardFormat);
        if (!string.IsNullOrEmpty(native))
        {
            if (native.Length > 8_000_000) throw new ArgumentException("Clipboard content exceeds 8 MB.");
            payload = JsonNode.Parse(native) as JsonObject;
            if (payload?["version"]?.GetValue<int>() != 1) throw new ArgumentException("This spreadsheet clipboard version is unsupported.");
        }
        else if (await EditorClipboard.ReadHtmlAsync(clipboard) is { } html) payload = SpreadsheetClipboardCodec.FromHtml(html);
        if (payload is null)
        {
            var text = await clipboard.TryGetTextAsync(); if (string.IsNullOrEmpty(text)) return;
            var rows = SpreadsheetDelimited.Parse(text, '\t'); if (rows.Count == 0) return; var width = rows.Max(r => r.Length); var values = new JsonArray();
            for (var row = 0; row < rows.Count; row++) for (var col = 0; col < width; col++)
            {
                var value = col < rows[row].Length ? rows[row][col] : "";
                // Plain text has no cached result for a formula-looking entry.
                // Values-only paste must retain that text instead of clearing the destination.
                var isFormula = value.StartsWith('=') && mode != "values";
                values.Add(new JsonObject { ["row"] = row, ["column"] = col, ["value"] = isFormula ? null : SpreadsheetDelimited.Typed(value), ["formula"] = isFormula ? value[1..] : null });
            }
            payload = new JsonObject { ["rows"] = rows.Count, ["columns"] = width, ["cells"] = values };
        }
        var height = payload["rows"]?.GetValue<int>() ?? 0; var columns = payload["columns"]?.GetValue<int>() ?? 0;
        if (height < 1 || columns < 1 || (long)height * columns > 10000) throw new ArgumentException(L("Paste up to 10000 cells at once.", "一度に 10000 セルまで貼り付けできます。", "الصق حتى 10000 خلية في المرة."));
        var startRow = grid.SelectedRange.R1; var startColumn = grid.SelectedRange.C1;
        if (startRow + (transpose ? columns : height) - 1 > 1048576 || startColumn + (transpose ? height : columns) - 1 > 16384) throw new ArgumentException("The clipboard extends beyond the worksheet boundary.");
        var origin = SpreadsheetGrid.ColumnName(startColumn) + startRow.ToString(CultureInfo.InvariantCulture);
        if (mode == "all" && !transpose && !skipBlanks && CutRanges.TryGetValue(vm, out var cut) && payload["cutToken"]?.ToString() == cut.Token && payload["documentId"]?.ToString() == vm.Id)
        {
            if (vm.Revision != cut.Revision || vm.HasLocalDraft) throw new InvalidOperationException(L("The workbook changed after Cut. Cut the cells again before moving them.", "切り取り後にブックが変更されました。もう一度切り取ってください。", "تغير المصنف بعد القص. قص الخلايا مجددًا قبل نقلها."));
            await Run("move_range", new() { ["sourceSheetId"] = cut.SheetId, ["sourceRange"] = cut.Range, ["address"] = origin }); CutRanges.Remove(vm); return;
        }
        var edits = new JsonArray();
        foreach (var cell in (payload["cells"] as JsonArray ?? []).OfType<JsonObject>())
        {
            var row = cell["row"]?.GetValue<int>() ?? -1; var col = cell["column"]?.GetValue<int>() ?? -1;
            if (row < 0 || row >= height || col < 0 || col >= columns) throw new ArgumentException("Invalid clipboard cell coordinates.");
            var edit = (JsonObject)cell.DeepClone(); edit["address"] = SpreadsheetGrid.ColumnName(startColumn + (transpose ? row : col)) + (startRow + (transpose ? col : row)).ToString(CultureInfo.InvariantCulture); edits.Add(edit);
        }
        var merged = new JsonArray();
        foreach (var merge in (payload["merges"] as JsonArray ?? []).OfType<JsonObject>())
        {
            var row = merge["row"]!.GetValue<int>(); var col = merge["column"]!.GetValue<int>(); var rowSpan = merge["rowSpan"]!.GetValue<int>(); var colSpan = merge["columnSpan"]!.GetValue<int>();
            merged.Add(SpreadsheetGrid.RangeText((startColumn + (transpose ? row : col), startRow + (transpose ? col : row), startColumn + (transpose ? row + rowSpan : col + colSpan) - 1, startRow + (transpose ? col + colSpan : row + rowSpan) - 1)));
        }
        await Run("paste_cells", new() { ["cells"] = edits, ["mode"] = mode, ["skipBlanks"] = skipBlanks, ["mergedCells"] = merged });
        grid.Select(startRow, startColumn); grid.Select(startRow + (transpose ? columns : height) - 1, startColumn + (transpose ? height : columns) - 1, true);
    }

    private Control PasteSpecialMenu()
    {
        var skip = new CheckBox { Content = L("Skip blank cells", "空白セルを無視する", "تخطي الخلايا الفارغة") };
        return NativeUi.Stack(skip, Action(L("Keep source formatting", "元の書式を保持", "الاحتفاظ بتنسيق المصدر"), () => PasteClipboardAsync("all", skipBlanks: skip.IsChecked == true)),
            Action(L("Values", "値", "القيم"), () => PasteClipboardAsync("values", skipBlanks: skip.IsChecked == true)), Action(L("Formulas", "数式", "الصيغ"), () => PasteClipboardAsync("formulas", skipBlanks: skip.IsChecked == true)),
            Action(L("Formatting", "書式", "التنسيق"), () => PasteClipboardAsync("formats", skipBlanks: skip.IsChecked == true)), Action(L("Transpose", "行列を入れ替える", "تبديل الصفوف والأعمدة"), () => PasteClipboardAsync("all", true, skip.IsChecked == true)));
    }
}
