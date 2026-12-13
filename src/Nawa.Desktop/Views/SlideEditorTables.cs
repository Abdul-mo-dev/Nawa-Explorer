using System.Globalization;
using System.Text.Json.Nodes;
using Avalonia;
using Avalonia.Controls;
using Nawa.Presentation.Infrastructure;

namespace Nawa.Desktop.Views;

public sealed partial class SlideEditorView
{
    private int selectedTableRow, selectedTableColumn;
    private static double[] TableCoordinates(JsonArray? values, int count, double total)
    {
        var measures = Enumerable.Range(0, count).Select(i => values is not null && i < values.Count && double.TryParse(values[i]?.ToString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var n) && n > 0 ? n : 1).ToArray();
        var result = new double[count + 1]; var sum = Math.Max(1, measures.Sum());
        for (var i = 0; i < count; i++) result[i + 1] = result[i] + total * measures[i] / sum; return result;
    }
    private static Rect TableCellBounds(JsonObject shape, int row, int column)
    {
        var box = ObjectBounds(shape); var rows = shape["tableCells"] as JsonArray ?? [];
        var cell = rows.ElementAtOrDefault(row)?[column]?.AsObject() ?? throw new ArgumentException("Choose an existing table cell.");
        var columns = (shape["columnWidths"] as JsonArray)?.Count ?? rows.OfType<JsonArray>().Select(r => r.Count).DefaultIfEmpty(1).Max();
        var xs = TableCoordinates(shape["columnWidths"] as JsonArray, columns, box.Width); var ys = TableCoordinates(shape["rowHeights"] as JsonArray, rows.Count, box.Height);
        var at = Math.Clamp((int)cell.Number("gridColumn", column), 0, columns - 1); var end = Math.Min(columns, at + (int)cell.Number("columnSpan", 1)); var bottom = Math.Min(rows.Count, row + (int)cell.Number("rowSpan", 1));
        var left = shape.Bool("tableRtl") ? box.Width - xs[end] : xs[at]; var right = shape.Bool("tableRtl") ? box.Width - xs[at] : xs[end];
        return new Rect(box.X + left, box.Y + ys[row], Math.Max(1, right - left), Math.Max(1, ys[bottom] - ys[row]));
    }
    private static (int Row, int Column)[] EditableTableCells(JsonObject shape)
    {
        var result = new List<(int Row, int Column)>(); var rows = shape["tableCells"] as JsonArray ?? [];
        for (var row = 0; row < rows.Count; row++)
            for (var column = 0; column < (rows[row] as JsonArray)?.Count; column++)
                if (rows[row]?[column] is JsonObject cell && !cell.Bool("horizontalMerge") && !cell.Bool("verticalMerge")) result.Add((row, column));
        return result.ToArray();
    }
    private void SelectTableCell(JsonObject shape, Point point)
    {
        if (shape.Text("kind") != "table") return;
        var center = ObjectBounds(shape).Center; var radians = -shape.Number("rotation") * Math.PI / 180; var dx = point.X - center.X; var dy = point.Y - center.Y;
        var local = new Point(center.X + dx * Math.Cos(radians) - dy * Math.Sin(radians), center.Y + dx * Math.Sin(radians) + dy * Math.Cos(radians));
        foreach (var cell in EditableTableCells(shape)) if (TableCellBounds(shape, cell.Row, cell.Column).Contains(local))
        {
            var changed = selectedTableRow != cell.Row || selectedTableColumn != cell.Column;
            selectedTableRow = cell.Row; selectedTableColumn = cell.Column;
            if (changed) { UpdateInspector(); RefreshRibbonSelection(); }
            return;
        }
    }
    private async Task MoveTableCaret(int direction)
    {
        if (Shape is not { } shape || shape.Text("kind") != "table") return;
        var cells = EditableTableCells(shape); var current = Array.IndexOf(cells, (editingRow, editingColumn)); var next = current + direction;
        if (next < 0 || next >= cells.Length) { EndShapeText(); surface.Focus(); return; }
        selectedTableRow = cells[next].Row; selectedTableColumn = cells[next].Column;
        await BeginTextAtAsync(selectedTableRow, selectedTableColumn);
    }
    private Task TableCommand(string action, JsonObject? values = null)
    {
        if (Shape?.Text("kind") != "table") return Task.CompletedTask;
        values ??= new(); values["shapeId"] = selectedShape; values["action"] = action; values["row"] = selectedTableRow; values["column"] = (int)(Shape?["tableCells"]?[selectedTableRow]?[selectedTableColumn]?.AsObject().Number("gridColumn", selectedTableColumn) ?? selectedTableColumn);
        return Run("edit_table", values);
    }
    private Control TableLayoutMenu() => NativeRibbon.Column(
        NativeRibbon.Small(SelectionAction(L("Edit cell on slide", "スライド上でセルを編集", "تحرير الخلية على الشريحة"), BeginShapeTextAsync), "text-box"),
        NativeRibbon.Small(SelectionAction(L("Insert row above", "上に行を挿入", "إدراج صف أعلى"), () => TableCommand("insert_row_before")), "insert-row"),
        NativeRibbon.Small(SelectionAction(L("Insert row below", "下に行を挿入", "إدراج صف أسفل"), () => TableCommand("insert_row_after")), "insert-row"),
        NativeRibbon.Small(SelectionAction(L("Insert column left", "左に列を挿入", "إدراج عمود إلى اليسار"), () => TableCommand("insert_column_before")), "insert-column"),
        NativeRibbon.Small(SelectionAction(L("Insert column right", "右に列を挿入", "إدراج عمود إلى اليمين"), () => TableCommand("insert_column_after")), "insert-column"),
        NativeRibbon.Small(SelectionAction(L("Delete row", "行を削除", "حذف الصف"), () => TableCommand("delete_row")), "delete-row"),
        NativeRibbon.Small(SelectionAction(L("Delete column", "列を削除", "حذف العمود"), () => TableCommand("delete_column")), "delete-column"),
        NativeRibbon.Small(SelectionAction(L("Distribute rows", "行の高さを揃える", "توزيع الصفوف"), () => TableCommand("distribute_rows")), "distribute-vertical"),
        NativeRibbon.Small(SelectionAction(L("Distribute columns", "列の幅を揃える", "توزيع الأعمدة"), () => TableCommand("distribute_columns")), "distribute-horizontal"));
    private Control TableMergeMenu()
    {
        var rows = (Shape?["tableCells"] as JsonArray)?.Count ?? 1; var columns = (Shape?["columnWidths"] as JsonArray)?.Count ?? 1;
        var rowEnd = new NumericUpDown { Minimum = selectedTableRow + 1, Maximum = rows, Value = selectedTableRow + 1, Width = 90 };
        var columnEnd = new NumericUpDown { Minimum = selectedTableColumn + 1, Maximum = columns, Value = Math.Min(columns, selectedTableColumn + 2), Width = 90 };
        return NativeUi.Stack(Field(L("Through row", "終了行", "حتى الصف"), rowEnd), Field(L("Through column", "終了列", "حتى العمود"), columnEnd),
            Action(L("Merge cells", "セルを結合", "دمج الخلايا"), () => TableCommand("merge", new() { ["rowEnd"] = (int)(rowEnd.Value ?? 1) - 1, ["columnEnd"] = (int)(columnEnd.Value ?? 1) - 1 })));
    }
    private Control TableStyleMenu() => NativeRibbon.Column(
        NativeRibbon.Small(SelectionMenu(L("Cell shading", "セルの塗りつぶし", "تظليل الخلية"), () => ShapeColorMenu("fill")), "fill-color"),
        NativeRibbon.Small(SelectionAction(L("Top alignment", "上寄せ", "محاذاة أعلى"), () => TableCommand("format_cell", new() { ["anchor"] = "t" })), "align-top"),
        NativeRibbon.Small(SelectionAction(L("Middle alignment", "中央寄せ", "محاذاة وسط"), () => TableCommand("format_cell", new() { ["anchor"] = "ctr" })), "align-middle"),
        NativeRibbon.Small(SelectionAction(L("Bottom alignment", "下寄せ", "محاذاة أسفل"), () => TableCommand("format_cell", new() { ["anchor"] = "b" })), "align-bottom"),
        NativeRibbon.Small(SelectionAction(L("Header row", "見出し行", "صف الرأس"), () => TableCommand("style", new() { ["firstRow"] = !Shape.Bool("firstRow") })), "header"),
        NativeRibbon.Small(SelectionAction(L("Banded rows", "縞模様の行", "صفوف متناوبة"), () => TableCommand("style", new() { ["bandRow"] = !Shape.Bool("bandRow") })), "table"));
}
