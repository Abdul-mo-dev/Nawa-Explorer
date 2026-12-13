using System.Globalization;
using System.Text.Json.Nodes;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Nawa.Presentation.ViewModels;
using Nawa.Documents;

namespace Nawa.Desktop.Controls;

internal sealed class SpreadsheetViewState
{
    public int Row = 1, Column = 1, AnchorRow = 1, AnchorColumn = 1, FirstRow = 1, FirstColumn = 1;
    public double Zoom = 1;
    public SpreadsheetPrintOptions PrintOptions = new();
    public bool PrintAllSheets, ObjectsExpanded;
    public SpreadsheetSelectionKind SelectionKind;
    public string? SelectedImageId, SelectedDrawingId, SelectedDrawingKind;
}

internal enum SpreadsheetSelectionKind { Cells, Rows, Columns, All }

/// <summary>A virtual native worksheet canvas. Only visible cells are measured and painted.</summary>
internal sealed partial class SpreadsheetGrid : Control
{
    private readonly WorksheetViewModel model;
    private readonly JsonObject sheet;
    private readonly Dictionary<string, DocumentElementViewModel> cells;
    private readonly Dictionary<int, double> rowHeights = [], columnWidths = [];
    private readonly HashSet<int> hiddenRows = [], hiddenColumns = [];
    private readonly List<(int C1, int R1, int C2, int R2)> merges = [];
    private readonly List<(int Index, double Start, double Size)> visibleRows = [], visibleColumns = [];
    private bool dragging;
    private SpreadsheetSelectionKind dragKind;
    private (int C1, int R1, int C2, int R2)? fillSource, fillPreview;
    private (bool Rows, int Index, double Position, double Original)? resize;
    private readonly int frozenRows, frozenColumns;
    public SpreadsheetViewState State { get; }
    public bool CanEdit { get; set; } = true;
    public event Action? SelectionChanged;
    public event Action? PointerSelectionCompleted;
    public event Action? Scrolled;
    public event Action<string?>? EditRequested;
    public event Action<KeyEventArgs>? ShortcutRequested;
    public event Action<bool, int, double>? ResizeRequested;
    public event Action<bool, int>? AutoFitRequested;
    public event Action<string, string, bool>? FillRequested;
    public event Action? ViewportChanged;
    public SpreadsheetGrid(WorksheetViewModel model, JsonObject sheet, SpreadsheetViewState state)
    {
        this.model = model; this.sheet = sheet; State = state;
        cells = model.Cells.ToDictionary(c => c.Id, StringComparer.OrdinalIgnoreCase);
        Name = "NawaSpreadsheetGrid"; Focusable = true; ClipToBounds = true; FlowDirection = FlowDirection.LeftToRight;
        frozenRows = Number(sheet, "frozenRows"); frozenColumns = Number(sheet, "frozenColumns");
        foreach (var row in (sheet["rows"] as JsonArray)?.OfType<JsonObject>() ?? []) { var index = Number(row, "index"); if (Flag(row, "hidden")) hiddenRows.Add(index); if (row["height"] is not null) rowHeights[index] = Math.Max(4, Numeric(row, "height") * 96 / 72); }
        foreach (var column in (sheet["columns"] as JsonArray)?.OfType<JsonObject>() ?? []) for (var c = Number(column, "first"); c <= Math.Min(16384, Number(column, "last")); c++) { if (Flag(column, "hidden")) hiddenColumns.Add(c); if (column["width"] is not null) columnWidths[c] = Math.Max(12, Numeric(column, "width") * 7 + 5); }
        foreach (var range in (sheet["mergedRanges"] as JsonArray)?.Select(x => x?.ToString()) ?? []) if (TryRange(range, out var r)) merges.Add(r);
        PropertyChanged += (_, args) => { if (args.Property == BoundsProperty) { RebuildAxes(); ViewportChanged?.Invoke(); InvalidateVisual(); } };
    }
    public string Address => ColumnName(State.Column) + State.Row;
    public string Selection => RangeText(SelectedRange);
    public (int C1, int R1, int C2, int R2) SelectedRange
    {
        get
        {
            (int C1, int R1, int C2, int R2) range = State.SelectionKind switch
            {
                SpreadsheetSelectionKind.Rows => (1, Math.Min(State.Row, State.AnchorRow), 16384, Math.Max(State.Row, State.AnchorRow)),
                SpreadsheetSelectionKind.Columns => (Math.Min(State.Column, State.AnchorColumn), 1, Math.Max(State.Column, State.AnchorColumn), 1048576),
                SpreadsheetSelectionKind.All => (1, 1, 16384, 1048576),
                _ => (Math.Min(State.Column, State.AnchorColumn), Math.Min(State.Row, State.AnchorRow), Math.Max(State.Column, State.AnchorColumn), Math.Max(State.Row, State.AnchorRow))
            };
            if (State.SelectionKind != SpreadsheetSelectionKind.Cells) return range;
            for (var pass = 0; pass < merges.Count; pass++)
            {
                var prior = range;
                foreach (var merge in merges) if (merge.C1 <= range.C2 && merge.C2 >= range.C1 && merge.R1 <= range.R2 && merge.R2 >= range.R1)
                    range = (Math.Min(range.C1, merge.C1), Math.Min(range.R1, merge.R1), Math.Max(range.C2, merge.C2), Math.Max(range.R2, merge.R2));
                if (range == prior) break;
            }
            return range;
        }
    }
    public static string RangeText((int C1, int R1, int C2, int R2) range) => ColumnName(range.C1) + range.R1 + (range.C1 == range.C2 && range.R1 == range.R2 ? "" : ":" + ColumnName(range.C2) + range.R2);
    public JsonObject? CellData(string address) => cells.GetValueOrDefault(address)?.Data;
    public string Raw(string address) => cells.GetValueOrDefault(address)?.Text ?? "";
    public string Display(string address)
    {
        var cell = cells.GetValueOrDefault(address); if (cell is null) return "";
        return cell.IsChanged ? cell.Text : cell.Data["calculationError"] is not null ? "⚠ " + (cell.Data["value"]?.ToString() ?? "") : cell.Data["formattedValue"]?.ToString() ?? cell.Data["value"]?.ToString() ?? cell.Text;
    }
    public JsonObject? CellStyle => cells.GetValueOrDefault(Address)?.Data["style"] as JsonObject;
    public string? CalculationError => cells.GetValueOrDefault(Address)?.Data["calculationError"]?.ToString();
    public void RefreshCells() { foreach (var cell in model.Cells) cells[cell.Id] = cell; AutomationProperties.SetName(this, model.Name + " " + Address + ": " + Display(Address)); InvalidateVisual(); }
    public IEnumerable<DocumentElementViewModel> CellsInSelection()
    {
        var range = SelectedRange;
        if ((long)(range.C2 - range.C1 + 1) * (range.R2 - range.R1 + 1) <= 10000)
        { for (var r = range.R1; r <= range.R2; r++) for (var c = range.C1; c <= range.C2; c++) if (cells.TryGetValue(ColumnName(c) + r, out var cell)) yield return cell; }
        else foreach (var cell in model.Cells) if (TryCell(cell.Id, out var r, out var c) && r >= range.R1 && r <= range.R2 && c >= range.C1 && c <= range.C2) yield return cell;
    }
    public void Select(int row, int column, bool extend = false, bool scroll = true)
    {
        SelectImage(null); State.SelectionKind = SpreadsheetSelectionKind.Cells;
        State.Row = Math.Clamp(row, 1, 1048576); State.Column = Math.Clamp(column, 1, 16384);
        var merge = merges.FirstOrDefault(m => State.Row >= m.R1 && State.Row <= m.R2 && State.Column >= m.C1 && State.Column <= m.C2);
        if (merge != default && !extend) { State.Row = merge.R1; State.Column = merge.C1; }
        if (!extend) { State.AnchorRow = State.Row; State.AnchorColumn = State.Column; }
        if (scroll)
        {
            if (State.Row > frozenRows && !visibleRows.Any(r => r.Index == State.Row)) State.FirstRow = State.Row;
            if (State.Column > frozenColumns && !visibleColumns.Any(c => c.Index == State.Column)) State.FirstColumn = State.Column;
            Scrolled?.Invoke();
        }
        AutomationProperties.SetName(this, model.Name + " " + Address + ": " + Display(Address));
        SelectionChanged?.Invoke(); InvalidateVisual();
    }
    public void SelectRows(int row, bool extend = false)
    {
        SelectImage(null); State.SelectionKind = SpreadsheetSelectionKind.Rows; State.Row = Math.Clamp(row, 1, 1048576); State.Column = State.AnchorColumn = 1;
        if (!extend) State.AnchorRow = State.Row;
        SelectionChanged?.Invoke(); InvalidateVisual();
    }
    public void SelectColumns(int column, bool extend = false)
    {
        SelectImage(null); State.SelectionKind = SpreadsheetSelectionKind.Columns; State.Column = Math.Clamp(column, 1, 16384); State.Row = State.AnchorRow = 1;
        if (!extend) State.AnchorColumn = State.Column;
        SelectionChanged?.Invoke(); InvalidateVisual();
    }
    public void SelectAllCells()
    {
        SelectImage(null); State.SelectionKind = SpreadsheetSelectionKind.All; State.Row = State.Column = State.AnchorRow = State.AnchorColumn = 1;
        SelectionChanged?.Invoke(); InvalidateVisual();
    }
    public Rect? CellBounds(int row, int column, bool merged = true)
    {
        RebuildAxes();
        var r = visibleRows.FirstOrDefault(v => v.Index == row); var c = visibleColumns.FirstOrDefault(v => v.Index == column);
        if (r.Size <= 0 || c.Size <= 0) return null;
        var merge = merged ? merges.FirstOrDefault(m => row >= m.R1 && row <= m.R2 && column >= m.C1 && column <= m.C2) : default;
        return merge == default ? new Rect(c.Start, r.Start, c.Size, r.Size) : RangeBounds(merge);
    }
    public Rect? RangeBounds((int C1, int R1, int C2, int R2) range)
    {
        var rows = visibleRows.Where(r => r.Index >= range.R1 && r.Index <= range.R2).ToArray(); var columns = visibleColumns.Where(c => c.Index >= range.C1 && c.Index <= range.C2).ToArray();
        return rows.Length == 0 || columns.Length == 0 ? null : new Rect(columns[0].Start, rows[0].Start, columns.Sum(c => c.Size), rows.Sum(r => r.Size));
    }
    public void NotifyViewportChanged() { RebuildAxes(); ViewportChanged?.Invoke(); InvalidateVisual(); }
    private void RebuildAxes()
    {
        BuildAxis(visibleRows, State.FirstRow, frozenRows, 1048576, 28 * State.Zoom, Bounds.Height, r => rowHeights.GetValueOrDefault(r, 25), hiddenRows);
        BuildAxis(visibleColumns, State.FirstColumn, frozenColumns, 16384, 52 * State.Zoom, Bounds.Width, c => columnWidths.GetValueOrDefault(c, 110), hiddenColumns);
    }
    public override void Render(DrawingContext context)
    {
        base.Render(context);
        var background = Brushes.White; var header = Avalonia.Media.Brush.Parse("#F3F3F3"); var foreground = Avalonia.Media.Brush.Parse("#232425"); var muted = Avalonia.Media.Brush.Parse("#606366"); var border = new Pen(Avalonia.Media.Brush.Parse("#E1E4E8"), 1); var accent = Avalonia.Media.Brush.Parse("#217346");
        context.FillRectangle(background, Bounds.WithX(0).WithY(0));
        var rowHeader = 52 * State.Zoom; var columnHeader = 28 * State.Zoom;
        BuildAxis(visibleRows, State.FirstRow, frozenRows, 1048576, columnHeader, Bounds.Height, r => rowHeights.GetValueOrDefault(r, 25), hiddenRows);
        BuildAxis(visibleColumns, State.FirstColumn, frozenColumns, 16384, rowHeader, Bounds.Width, c => columnWidths.GetValueOrDefault(c, 110), hiddenColumns);
        var selected = SelectedRange;
        foreach (var row in visibleRows) foreach (var col in visibleColumns)
        {
            var rect = new Rect(col.Start, row.Start, col.Size, row.Size); var address = ColumnName(col.Index) + row.Index;
            var merge = merges.FirstOrDefault(m => row.Index >= m.R1 && row.Index <= m.R2 && col.Index >= m.C1 && col.Index <= m.C2);
            if (merge != default)
            {
                var firstVisibleRow = visibleRows.First(r => r.Index >= merge.R1 && r.Index <= merge.R2); var firstVisibleColumn = visibleColumns.First(c => c.Index >= merge.C1 && c.Index <= merge.C2);
                if (row.Index != firstVisibleRow.Index || col.Index != firstVisibleColumn.Index) continue;
                rect = new Rect(col.Start, row.Start, visibleColumns.Where(c => c.Index >= merge.C1 && c.Index <= merge.C2).Sum(c => c.Size), visibleRows.Where(r => r.Index >= merge.R1 && r.Index <= merge.R2).Sum(r => r.Size));
                address = ColumnName(merge.C1) + merge.R1;
            }
            var cell = cells.GetValueOrDefault(address); var style = cell?.Data["style"] as JsonObject;
            if (TryColor(style?["background"]?.ToString(), out var fill)) context.FillRectangle(fill, rect);
            if (row.Index >= selected.R1 && row.Index <= selected.R2 && col.Index >= selected.C1 && col.Index <= selected.C2) context.FillRectangle(new SolidColorBrush(Color.Parse("#18217346")), rect);
            context.DrawRectangle(null, border, rect);
            if (style?["borders"] is JsonObject edges) foreach (var (edge, description) in edges)
            {
                var kind = description?["style"]?.ToString() ?? "thin"; var width = kind switch { "medium" => 2, "thick" => 3, "double" => 2, _ => 1 };
                var edgeBrush = TryColor(description?["color"]?.ToString(), out var edgeColor) ? edgeColor : foreground; var pen = new Pen(edgeBrush, width, kind is "dashed" or "dotted" ? new DashStyle(kind == "dotted" ? [1, 2] : [3, 2], 0) : null);
                if (edge == "left") context.DrawLine(pen, rect.TopLeft, rect.BottomLeft); else if (edge == "right") context.DrawLine(pen, rect.TopRight, rect.BottomRight); else if (edge == "top") context.DrawLine(pen, rect.TopLeft, rect.TopRight); else if (edge == "bottom") context.DrawLine(pen, rect.BottomLeft, rect.BottomRight);
            }
            if (DrawCellImage(context, address, rect)) continue;
            var text = Display(address); if (text.Length == 0) continue;
            var color = TryColor(style?["foreground"]?.ToString(), out var ink) ? ink : foreground;
            if (cell?.Data["calculationError"] is not null) color = Brushes.OrangeRed;
            var family = style?["fontFamily"]?.ToString() ?? "Inter"; var size = Math.Clamp(Numeric(style, "fontSize", 11) * 96 / 72 * State.Zoom, 7, 150);
            var font = new Typeface(new FontFamily(family), Flag(style, "italic") ? FontStyle.Italic : FontStyle.Normal, Flag(style, "bold") ? FontWeight.Bold : FontWeight.Normal);
            // The text formatter drops a line entirely when its height limit is
            // shorter than the font. Render at least one line and let the cell
            // clip it, as a worksheet with a manually short row must do.
            var format = new FormattedText(text, CultureInfo.CurrentCulture, IsArabic(text) ? FlowDirection.RightToLeft : FlowDirection.LeftToRight, font, size, color) { MaxTextWidth = Math.Max(1, rect.Width - 10), MaxTextHeight = Math.Max(size * 2, rect.Height - 4), MaxLineCount = Flag(style, "wrapText") ? int.MaxValue : 1, Trimming = TextTrimming.CharacterEllipsis };
            var alignment = style?["horizontalAlignment"]?.ToString(); var numeric = cell?.Data["value"] is JsonValue v && !v.TryGetValue<string>(out _) && !v.TryGetValue<bool>(out _);
            format.TextAlignment = alignment switch { "center" => TextAlignment.Center, "right" => TextAlignment.Right, "left" => TextAlignment.Left, _ => numeric || IsArabic(text) ? TextAlignment.Right : TextAlignment.Left };
            var y = style?["verticalAlignment"]?.ToString() switch { "top" => rect.Y + 2, "center" => rect.Y + Math.Max(2, (rect.Height - format.Height) / 2), _ => rect.Bottom - Math.Min(rect.Height - 2, format.Height + 2) };
            using (context.PushClip(rect.Deflate(1))) { context.DrawText(format, new Point(rect.X + 5, y)); if (Flag(style, "underline")) context.DrawLine(new Pen(color, 1), new(rect.X + 5, y + format.Height), new(rect.X + Math.Min(rect.Width - 5, format.Width + 5), y + format.Height)); if (Flag(style, "strike")) context.DrawLine(new Pen(color, 1), new(rect.X + 5, y + format.Height / 2), new(rect.X + Math.Min(rect.Width - 5, format.Width + 5), y + format.Height / 2)); }
            if (cell?.IsChanged == true) context.FillRectangle(accent, new Rect(rect.Right - 4, rect.Y + 1, 3, 3));
        }
        DrawImages(context, rowHeader, columnHeader);
        context.FillRectangle(header, new Rect(0, 0, Bounds.Width, columnHeader)); context.FillRectangle(header, new Rect(0, 0, rowHeader, Bounds.Height));
        foreach (var col in visibleColumns) { var rect = new Rect(col.Start, 0, col.Size, columnHeader); if (col.Index >= selected.C1 && col.Index <= selected.C2) context.FillRectangle(Avalonia.Media.Brush.Parse("#E9F3ED"), rect); context.DrawRectangle(null, border, rect); DrawLabel(context, ColumnName(col.Index), rect, muted); }
        foreach (var row in visibleRows) { var rect = new Rect(0, row.Start, rowHeader, row.Size); if (row.Index >= selected.R1 && row.Index <= selected.R2) context.FillRectangle(Avalonia.Media.Brush.Parse("#E9F3ED"), rect); context.DrawRectangle(null, border, rect); DrawLabel(context, row.Index.ToString(CultureInfo.InvariantCulture), rect, muted); }
        var activeRow = visibleRows.FirstOrDefault(r => r.Index == State.Row); var activeColumn = visibleColumns.FirstOrDefault(c => c.Index == State.Column);
        if (activeRow.Size > 0 && activeColumn.Size > 0) context.DrawRectangle(null, new Pen(accent, 2), new Rect(activeColumn.Start, activeRow.Start, activeColumn.Size, activeRow.Size).Deflate(1));
        if (State.SelectionKind == SpreadsheetSelectionKind.Cells && RangeBounds(selected) is { } selectedBounds)
        {
            context.DrawRectangle(null, new Pen(accent, 2), selectedBounds.Deflate(1));
            if (CanEdit && visibleRows.Any(r => r.Index == selected.R2) && visibleColumns.Any(c => c.Index == selected.C2)) context.FillRectangle(accent, new Rect(selectedBounds.Right - 4, selectedBounds.Bottom - 4, 7, 7));
        }
        if (fillPreview is { } preview && RangeBounds(preview) is { } previewBounds) context.DrawRectangle(null, new Pen(accent, 2, new DashStyle([4, 3], 0)), previewBounds.Deflate(1));
        var lastFrozenRow = visibleRows.LastOrDefault(r => r.Index <= frozenRows); if (lastFrozenRow.Size > 0) context.DrawLine(new Pen(accent, 2), new(rowHeader, lastFrozenRow.Start + lastFrozenRow.Size), new(Bounds.Width, lastFrozenRow.Start + lastFrozenRow.Size));
        var lastFrozenColumn = visibleColumns.LastOrDefault(c => c.Index <= frozenColumns); if (lastFrozenColumn.Size > 0) context.DrawLine(new Pen(accent, 2), new(lastFrozenColumn.Start + lastFrozenColumn.Size, columnHeader), new(lastFrozenColumn.Start + lastFrozenColumn.Size, Bounds.Height));
    }
    private void BuildAxis(List<(int Index, double Start, double Size)> list, int first, int frozen, int limit, double start, double end, Func<int, double> size, HashSet<int> hidden)
    {
        list.Clear(); var position = start;
        for (var i = 1; i <= frozen && i <= limit && position < end; i++) if (!hidden.Contains(i)) { var span = size(i) * State.Zoom; list.Add((i, position, span)); position += span; }
        for (var i = Math.Max(frozen + 1, first); i <= limit && position < end; i++) if (!hidden.Contains(i)) { var span = size(i) * State.Zoom; list.Add((i, position, span)); position += span; }
    }
    private void DrawLabel(DrawingContext context, string text, Rect rect, IBrush brush)
    { var formatted = new FormattedText(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, new Typeface("Inter"), 11 * State.Zoom, brush); context.DrawText(formatted, new(rect.X + Math.Max(2, (rect.Width - formatted.Width) / 2), rect.Y + Math.Max(1, (rect.Height - formatted.Height) / 2))); }
    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e); Focus(); var point = e.GetPosition(this); var properties = e.GetCurrentPoint(this).Properties;
        if (StartImageInteraction(e)) return;
        var c = visibleColumns.FirstOrDefault(c => point.X >= c.Start && point.X < c.Start + c.Size); var r = visibleRows.FirstOrDefault(r => point.Y >= r.Start && point.Y < r.Start + r.Size);
        if (properties.IsRightButtonPressed)
        {
            var selection = SelectedRange;
            if (point.X < 52 * State.Zoom && r.Size > 0) { if (State.SelectionKind != SpreadsheetSelectionKind.Rows || r.Index < selection.R1 || r.Index > selection.R2) SelectRows(r.Index); }
            else if (point.Y < 28 * State.Zoom && c.Size > 0) { if (State.SelectionKind != SpreadsheetSelectionKind.Columns || c.Index < selection.C1 || c.Index > selection.C2) SelectColumns(c.Index); }
            else if (c.Size > 0 && r.Size > 0 && (r.Index < selection.R1 || r.Index > selection.R2 || c.Index < selection.C1 || c.Index > selection.C2)) Select(r.Index, c.Index, false, false);
            return;
        }
        if (!properties.IsLeftButtonPressed) return;
        if (CanEdit && State.SelectionKind == SpreadsheetSelectionKind.Cells && RangeBounds(SelectedRange) is { } selectedBounds && new Rect(selectedBounds.Right - 6, selectedBounds.Bottom - 6, 12, 12).Contains(point))
        { fillSource = SelectedRange; fillPreview = fillSource; e.Pointer.Capture(this); e.Handled = true; return; }
        var column = visibleColumns.FirstOrDefault(c => Math.Abs(point.X - c.Start - c.Size) < 4); var row = visibleRows.FirstOrDefault(r => Math.Abs(point.Y - r.Start - r.Size) < 4);
        if (point.Y < 28 * State.Zoom && column.Size > 0) resize = (false, column.Index, point.X, column.Size);
        else if (point.X < 52 * State.Zoom && row.Size > 0) resize = (true, row.Index, point.Y, row.Size);
        if (resize is not null)
        {
            if (!CanEdit) { resize = null; return; }
            if (e.ClickCount == 2 && resize is { } automatic) { resize = null; AutoFitRequested?.Invoke(automatic.Rows, automatic.Index); e.Handled = true; return; }
            e.Pointer.Capture(this); e.Handled = true; return;
        }
        if (point.X < 52 * State.Zoom && point.Y < 28 * State.Zoom) { SelectAllCells(); e.Handled = true; return; }
        if (point.Y < 28 * State.Zoom && c.Size > 0) { SelectColumns(c.Index, e.KeyModifiers.HasFlag(KeyModifiers.Shift)); dragKind = SpreadsheetSelectionKind.Columns; dragging = true; e.Pointer.Capture(this); e.Handled = true; return; }
        if (point.X < 52 * State.Zoom && r.Size > 0) { SelectRows(r.Index, e.KeyModifiers.HasFlag(KeyModifiers.Shift)); dragKind = SpreadsheetSelectionKind.Rows; dragging = true; e.Pointer.Capture(this); e.Handled = true; return; }
        if (c.Size == 0 || r.Size == 0) return;
        Select(r.Index, c.Index, e.KeyModifiers.HasFlag(KeyModifiers.Shift), false); dragKind = SpreadsheetSelectionKind.Cells; dragging = true; e.Pointer.Capture(this);
        if (e.ClickCount == 2) EditRequested?.Invoke(null); e.Handled = true;
    }
    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e); if (MoveImageInteraction(e)) return; var point = e.GetPosition(this);
        if (resize is { } size) { var value = Math.Max(8, size.Original + (size.Rows ? point.Y : point.X) - size.Position) / State.Zoom; if (size.Rows) rowHeights[size.Index] = value; else columnWidths[size.Index] = value; InvalidateVisual(); return; }
        var c = visibleColumns.FirstOrDefault(c => point.X >= c.Start && point.X < c.Start + c.Size); var r = visibleRows.FirstOrDefault(r => point.Y >= r.Start && point.Y < r.Start + r.Size);
        if (fillSource is { } source)
        {
            if (c.Size > 0 && r.Size > 0)
            {
                var vertical = r.Index < source.R1 || r.Index > source.R2;
                var horizontal = c.Index < source.C1 || c.Index > source.C2;
                if (vertical && (!horizontal || Math.Abs(r.Index - source.R2) >= Math.Abs(c.Index - source.C2))) fillPreview = (source.C1, Math.Min(source.R1, r.Index), source.C2, Math.Max(source.R2, r.Index));
                else if (horizontal) fillPreview = (Math.Min(source.C1, c.Index), source.R1, Math.Max(source.C2, c.Index), source.R2);
                else fillPreview = source;
                InvalidateVisual();
            }
            return;
        }
        if (!dragging) return;
        if (dragKind == SpreadsheetSelectionKind.Rows && r.Size > 0) { SelectRows(r.Index, true); return; }
        if (dragKind == SpreadsheetSelectionKind.Columns && c.Size > 0) { SelectColumns(c.Index, true); return; }
        if (c.Size > 0 && r.Size > 0) Select(r.Index, c.Index, true, false);
    }
    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e); if (EndImageInteraction(e)) return; var selectedByPointer = dragging; dragging = false;
        if (fillSource is { } source && fillPreview is { } preview)
        {
            fillSource = fillPreview = null; InvalidateVisual();
            if (source != preview) FillRequested?.Invoke(RangeText(source), RangeText(preview), e.KeyModifiers.HasFlag(KeyModifiers.Control));
        }
        if (resize is { } value) { resize = null; ResizeRequested?.Invoke(value.Rows, value.Index, value.Rows ? rowHeights[value.Index] * 72 / 96 : Math.Max(0, (columnWidths[value.Index] - 5) / 7)); }
        e.Pointer.Capture(null);
        if (selectedByPointer) PointerSelectionCompleted?.Invoke();
    }
    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        if (e.KeyModifiers.HasFlag(KeyModifiers.Control)) State.Zoom = Math.Clamp(State.Zoom + e.Delta.Y * .1, .5, 2);
        else if (e.KeyModifiers.HasFlag(KeyModifiers.Shift) || Math.Abs(e.Delta.X) > Math.Abs(e.Delta.Y)) State.FirstColumn = Math.Clamp(State.FirstColumn - (int)Math.Round((e.Delta.X != 0 ? e.Delta.X : e.Delta.Y) * 3), 1, 16384);
        else State.FirstRow = Math.Clamp(State.FirstRow - (int)Math.Round(e.Delta.Y * 3), 1, 1048576);
        Scrolled?.Invoke(); NotifyViewportChanged(); e.Handled = true;
    }
    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        base.OnPointerCaptureLost(e); dragging = false; fillSource = fillPreview = null; imageDragStart = null; imageDragPreview = null;
        if (resize is { } interrupted) { if (interrupted.Rows) rowHeights[interrupted.Index] = interrupted.Original / State.Zoom; else columnWidths[interrupted.Index] = interrupted.Original / State.Zoom; resize = null; }
        NotifyViewportChanged();
    }
    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e); if (ImageKey(e)) return; var extend = e.KeyModifiers.HasFlag(KeyModifiers.Shift); var shortcut = e.KeyModifiers.HasFlag(KeyModifiers.Control) || e.KeyModifiers.HasFlag(KeyModifiers.Meta);
        if (e.Key == Key.Space && shortcut) { SelectColumns(State.Column, extend); e.Handled = true; return; }
        if (e.Key == Key.Space && extend) { SelectRows(State.Row); e.Handled = true; return; }
        if (shortcut) { ShortcutRequested?.Invoke(e); return; }
        var row = State.Row; var col = State.Column;
        switch (e.Key)
        {
            case Key.Left: do { col--; } while (hiddenColumns.Contains(col) && col > 1); break;
            case Key.Right: do { col++; } while (hiddenColumns.Contains(col) && col < 16384); break;
            case Key.Up: do { row--; } while (hiddenRows.Contains(row) && row > 1); break;
            case Key.Down: do { row++; } while (hiddenRows.Contains(row) && row < 1048576); break;
            case Key.Tab: col += extend ? -1 : 1; extend = false; break;
            case Key.Enter: row += extend ? -1 : 1; extend = false; break;
            case Key.PageDown: row += Math.Max(1, visibleRows.Count - frozenRows - 1); break;
            case Key.PageUp: row -= Math.Max(1, visibleRows.Count - frozenRows - 1); break;
            case Key.Home: col = 1; break;
            case Key.F2: EditRequested?.Invoke(null); e.Handled = true; return;
            case Key.Delete: case Key.Back: case Key.Escape: ShortcutRequested?.Invoke(e); return;
            default: return;
        }
        Select(row, col, extend); e.Handled = true;
    }
    protected override void OnTextInput(TextInputEventArgs e) { base.OnTextInput(e); if (!string.IsNullOrEmpty(e.Text)) { EditRequested?.Invoke(e.Text); e.Handled = true; } }
    private IBrush Brush(string key, string fallback) => this.TryFindResource(key, out var value) && value is IBrush brush ? brush : new SolidColorBrush(Color.Parse(fallback));
    private static bool TryColor(string? text, out IBrush brush) { if (Color.TryParse(text, out var color)) { brush = new SolidColorBrush(color); return true; } brush = Brushes.Transparent; return false; }
    private static bool IsArabic(string text) => text.Any(c => c is >= '\u0600' and <= '\u08ff');
    private static int Number(JsonObject? value, string key) => int.TryParse(value?[key]?.ToString(), out var n) ? n : 0;
    private static double Numeric(JsonObject? value, string key, double fallback = 0) => double.TryParse(value?[key]?.ToString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var n) ? n : fallback;
    private static bool Flag(JsonObject? value, string key) => value?[key]?.ToString().Equals("true", StringComparison.OrdinalIgnoreCase) == true;
    public static string ColumnName(int number) { var text = ""; while (number > 0) { number--; text = (char)('A' + number % 26) + text; number /= 26; } return text; }
    public static bool TryCell(string? text, out int row, out int column)
    {
        row = column = 0; text = (text ?? "").Trim().Replace("$", "", StringComparison.Ordinal).ToUpperInvariant(); var index = 0;
        while (index < text.Length && text[index] is >= 'A' and <= 'Z') { column = column * 26 + text[index++] - 'A' + 1; if (column > 16384) return false; }
        return index > 0 && int.TryParse(text[index..], NumberStyles.None, CultureInfo.InvariantCulture, out row) && row is >= 1 and <= 1048576;
    }
    public static bool TryRange(string? text, out (int C1, int R1, int C2, int R2) range)
    {
        range = default; var parts = (text ?? "").Split(':'); if (parts.Length is < 1 or > 2 || !TryCell(parts[0], out var r1, out var c1) || !TryCell(parts[^1], out var r2, out var c2) || r1 > r2 || c1 > c2) return false;
        range = (c1, r1, c2, r2); return true;
    }
}
