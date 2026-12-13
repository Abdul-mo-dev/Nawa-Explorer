// HWPX table geometry adaptation from GenOffice hwp2docx (Apache-2.0).
using System.Xml.Linq;

namespace Nawa.Documents;

public static partial class NativeHwpxImporter
{
    private sealed record Cell(int Row, int Column, int Rows, int Columns, double Width, double Height, Borders? Border, Margins? Margin, string Align, double Over, List<XElement> Content);
    private sealed record TableHost(string Align, double Start, double End, double? Room, double Top, double Bottom);
    private static XElement Table(XElement source, XElement paragraph, XElement paragraphProperties, Context context, bool lastInCell, int depth)
    {
        context.Step(); if (++context.TableDepth > 8) throw Limit("Hangul tables exceed eight nested levels.");
        try
        {
            var declaredRows = CheckedCount(source, "rowCnt", 4096); var declaredColumns = CheckedCount(source, "colCnt", 63); var cells = new List<Cell>(); var rowIndex = 0;
            var tableMarginNode = Child(source, "inMargin"); var tableMargins = ReadMargins(tableMarginNode); var savedMargin = context.TableMargins;
            try
            {
                foreach (var row in Children(source, "tr"))
                {
                    var columnIndex = 0;
                    foreach (var node in Children(row, "tc"))
                    {
                        context.Step(); if (cells.Count >= 100000) throw Limit("A Hangul table exceeds 100,000 cells."); context.TableMargins = tableMargins;
                        var address = Child(node, "cellAddr"); var span = Child(node, "cellSpan"); var size = Child(node, "cellSz"); var r = (int)Number(address, "rowAddr", rowIndex); var c = (int)Number(address, "colAddr", columnIndex); var rs = CheckedCount(span, "rowSpan", 4096); var cs = CheckedCount(span, "colSpan", 63);
                        if (r < 0 || c < 0 || r + rs > 4096 || c + cs > 63) throw Limit("A Hangul cell address or span exceeds the table boundary limit."); columnIndex = c + cs;
                        var list = Child(node, "subList"); var align = Attr(list, "vertAlign") switch { "CENTER" => "center", "BOTTOM" => "bottom", _ => "top" };
                        var marginNode = Attr(node, "hasMargin") == "1" ? Child(node, "cellMargin") : null; var ownMargin = marginNode is null ? null : ReadMargins(marginNode); var effective = ownMargin ?? tableMargins;
                        var previous = context.Cell; var cellContext = new CellContext(Number(size, "height") - effective.Top - effective.Bottom, Number(size, "width") - effective.Left - effective.Right, effective.Top + effective.Bottom, align); context.Cell = cellContext;
                        var content = new List<XElement>();
                        try { var paragraphs = Children(list, "p").ToArray(); for (var i = 0; i < paragraphs.Length; i++) content.AddRange(Paragraph(paragraphs[i], context, i == paragraphs.Length - 1, depth + 1)); }
                        finally { context.Cell = previous; context.TableMargins = tableMargins; }
                        SettleGaps(content, true); if (content.Count == 0 || content[^1].Name != W + "p") content.Add(GapParagraph(20));
                        cells.Add(new(r, c, rs, cs, Number(size, "width"), Number(size, "height"), context.Borders.GetValueOrDefault(Attr(node, "borderFillIDRef")), ownMargin, align, cellContext.Over, content));
                    }
                    rowIndex++;
                }
            }
            finally { context.TableMargins = savedMargin; }
            var rows = Math.Max(declaredRows, cells.Count == 0 ? 1 : cells.Max(c => c.Row + c.Rows)); var columns = Math.Max(declaredColumns, cells.Count == 0 ? 1 : cells.Max(c => c.Column + c.Columns));
            var widths = ColumnWidths(cells, columns, Number(Child(source, "sz"), "width"), context).Select(width => Math.Max(1, Twips(width))).ToArray(); var totalWidth = widths.Sum();
            var grid = new Cell?[rows, columns]; foreach (var cell in cells) for (var r = cell.Row; r < cell.Row + cell.Rows; r++) for (var c = cell.Column; c < cell.Column + cell.Columns; c++) { if (grid[r, c] is not null) throw Bad("Overlapping Hangul table cells cannot be represented reliably."); grid[r, c] = cell; }
            var host = ReadTableHost(source, paragraph, paragraphProperties, lastInCell); var firstInset = Twips(grid[0, 0]?.Margin?.Left ?? (tableMarginNode is null ? 540 : tableMargins.Left));
            var properties = new XElement(W + "tblPr", new XElement(W + "tblW", new XAttribute(W + "w", totalWidth), new XAttribute(W + "type", "dxa")));
            properties.Add(TablePlacement(source, host, totalWidth, firstInset), new XElement(W + "tblLayout", new XAttribute(W + "type", "fixed")));
            if (tableMarginNode is not null) properties.Add(MarginsXml("tblCellMar", tableMargins)); properties.Add(new XElement(W + "tblLook", new XAttribute(W + "val", "0000")));
            var table = new XElement(W + "tbl", properties, new XElement(W + "tblGrid", widths.Select(width => new XElement(W + "gridCol", new XAttribute(W + "w", width)))));
            var bodyHeight = BodyHeight(context); var whole = context.TableDepth == 1 && Attr(Child(source, "pos"), "treatAsChar") == "1" && Twips(Number(Child(source, "sz"), "height")) <= bodyHeight;
            for (var r = 0; r < rows; r++)
            {
                context.Step(); var rowCells = cells.Where(cell => cell.Row == r).ToArray(); var heights = rowCells.Where(cell => cell.Rows == 1 && cell.Height > 0).Select(cell => cell.Height).ToArray(); var height = heights.Length == 0 ? 0 : heights.Min(); height = Math.Max(height, rowCells.Where(cell => cell.Rows == 1).Select(cell => cell.Over).DefaultIfEmpty().Max());
                var relevant = rowCells.Length > 0 ? rowCells : cells.Where(cell => cell.Row <= r && r < cell.Row + cell.Rows).ToArray();
                var top = relevant.Select(cell => Twips(cell.Margin?.Top ?? tableMargins.Top)).DefaultIfEmpty().Max(); var bottom = relevant.Select(cell => Twips(cell.Margin?.Bottom ?? tableMargins.Bottom)).DefaultIfEmpty().Max();
                double BorderSize(Border? border) => border is null ? 0 : border.Width * 2.5 * (Compound(border.Kind) ? 3 : 1);
                var border = relevant.Select(cell => Math.Max(BorderSize(cell.Border?.Top), BorderSize(cell.Border?.Bottom))).DefaultIfEmpty().Max(); var contentHeight = height > 0 ? Math.Max(1, Round(Twips(height) - top - bottom - border)) : 0; if (contentHeight > bodyHeight) contentHeight = 0;
                var trPr = new XElement(W + "trPr"); if (whole) trPr.Add(new XElement(W + "cantSplit")); if (contentHeight > 0) trPr.Add(new XElement(W + "trHeight", new XAttribute(W + "val", contentHeight), new XAttribute(W + "hRule", "atLeast"))); var row = new XElement(W + "tr"); if (trPr.HasElements) row.Add(trPr);
                for (var c = 0; c < columns; c++)
                {
                    var cell = grid[r, c]; if (cell is not null && c != cell.Column) continue;
                    var count = cell?.Columns ?? 1; var cellPr = new XElement(W + "tcPr", new XElement(W + "tcW", new XAttribute(W + "w", widths.Skip(c).Take(count).Sum()), new XAttribute(W + "type", "dxa")));
                    if (count > 1) cellPr.Add(Value("gridSpan", count)); if (cell is { Rows: > 1 }) cellPr.Add(r == cell.Row ? Value("vMerge", "restart") : new XElement(W + "vMerge"));
                    if (cell?.Border is { } borders) { cellPr.Add(BordersXml(borders)); if (borders.Fill is { } fill) cellPr.Add(new XElement(W + "shd", new XAttribute(W + "val", "clear"), new XAttribute(W + "color", "auto"), new XAttribute(W + "fill", fill))); }
                    if (cell?.Margin is { } margin) cellPr.Add(MarginsXml("tcMar", margin)); cellPr.Add(Value("vAlign", cell?.Align ?? "top"));
                    var content = cell is not null && r == cell.Row ? cell.Content.Select(x => new XElement(x)).ToList() : [new XElement(W + "p")];
                    if (whole && r < rows - 1 && c == 0) { var first = content.FirstOrDefault(x => x.Name == W + "p") ?? content.FirstOrDefault()?.Descendants(W + "p").FirstOrDefault(); if (first is not null) Property(Property(first, "pPr"), "keepNext").SetAttributeValue(W + "val", 1); }
                    row.Add(new XElement(W + "tc", cellPr, content));
                }
                table.Add(row);
            }
            if (Attr(Child(source, "pos"), "treatAsChar") == "1") table.AddAnnotation(new TableGaps(host.Top, host.Bottom)); else if (Number(Child(source, "pos"), "vertOffset") != 0) context.Drop("floating table vertical position reconstructed in text flow"); return table;
        }
        finally { context.TableDepth--; }
    }
    private static int CheckedCount(XElement? node, string name, int maximum) { var value = Number(node, name, 1); if (value < 0 || value > maximum || value != Math.Truncate(value)) throw Limit("Invalid or excessive Hangul table dimension."); return Math.Max(1, (int)value); }
    private static Margins ReadMargins(XElement? node) => new(Math.Max(0, Number(node, "top")), Math.Max(0, Number(node, "left")), Math.Max(0, Number(node, "bottom")), Math.Max(0, Number(node, "right")));
    private static XElement MarginsXml(string name, Margins margins) => new(W + name, new[] { ("top", margins.Top), ("left", margins.Left), ("bottom", margins.Bottom), ("right", margins.Right) }.Select(side => new XElement(W + side.Item1, new XAttribute(W + "w", Twips(side.Item2)), new XAttribute(W + "type", "dxa"))));
    private static XElement BordersXml(Borders borders)
    {
        var result = new XElement(W + "tcBorders"); foreach (var (name, side) in new[] { ("top", borders.Top), ("left", borders.Left), ("bottom", borders.Bottom), ("right", borders.Right) }) result.Add(side is null ? Value(name, "nil") : new XElement(W + name, new XAttribute(W + "val", side.Kind), new XAttribute(W + "sz", side.Width), new XAttribute(W + "space", 0), new XAttribute(W + "color", side.Color))); return result;
    }
    private static double[] ColumnWidths(List<Cell> cells, int columns, double tableWidth, Context context)
    {
        var edges = new double?[columns + 1]; edges[0] = 0; if (tableWidth > 0) edges[columns] = tableWidth;
        var constraints = cells.Where(cell => cell.Width > 0).Select(cell => (A: cell.Column, B: cell.Column + cell.Columns, Width: cell.Width)).ToArray();
        for (var span = 1; span <= columns; span++) for (var pass = 0; pass <= columns; pass++)
        {
            context.Token.ThrowIfCancellationRequested(); var votes = new Dictionary<int, Dictionary<double, int>>();
            void Vote(int edge, double value) { if (!votes.TryGetValue(edge, out var tally)) votes[edge] = tally = []; tally[value] = tally.GetValueOrDefault(value) + 1; }
            foreach (var item in constraints) { if (item.B - item.A > span) continue; if (edges[item.A] is { } a && edges[item.B] is null) Vote(item.B, a + item.Width); else if (edges[item.B] is { } b && edges[item.A] is null) Vote(item.A, b - item.Width); }
            if (votes.Count == 0) break; foreach (var (edge, tally) in votes) edges[edge] = tally.OrderByDescending(pair => pair.Value).First().Key;
        }
        edges[columns] ??= 48000;
        for (var c = 1; c < columns; c++) if (edges[c] is null) { var next = c + 1; while (edges[next] is null) next++; edges[c] = edges[c - 1]!.Value + (edges[next]!.Value - edges[c - 1]!.Value) / (next - c + 1); }
        return Enumerable.Range(0, columns).Select(c => Math.Max(1, Round(edges[c + 1]!.Value - edges[c]!.Value))).Select(value => (double)value).ToArray();
    }
    private static TableHost ReadTableHost(XElement table, XElement paragraph, XElement properties, bool lastInCell)
    {
        var content = Children(paragraph, "run").SelectMany(run => run.Elements()).ToArray(); var alone = content.Count(x => x.Name.LocalName == "tbl") == 1 && content.All(x => x.Name.LocalName is "tbl" or "secPr" or "ctrl" || x.Name.LocalName == "t" && string.IsNullOrWhiteSpace(x.Value));
        var indent = properties.Element(W + "ind"); var first = ReadAttribute(indent, "firstLine") - ReadAttribute(indent, "hanging"); var start = ReadAttribute(indent, "left") + (alone ? first : 0); var end = ReadAttribute(indent, "right");
        var lines = Children(Child(paragraph, "linesegarray"), "lineseg").ToArray(); var saved = lines.Length > 0 ? Twips(Number(lines[0], "horzsize")) : 0; var margin = Child(table, "outMargin"); var top = Number(margin, "top"); var bottom = Number(margin, "bottom"); var height = Number(Child(table, "sz"), "height");
        var ownLine = alone && lines.Length == 1 && Math.Abs(Number(lines[0], "vertsize") - height - top - bottom) <= 2; var gap = ownLine && !lastInCell ? Number(lines[0], "spacing") : 0;
        var before = alone && properties.Element(W + "pageBreakBefore") is null ? ReadAttribute(properties.Element(W + "spacing"), "before") : 0; var after = alone && !lastInCell ? ReadAttribute(properties.Element(W + "spacing"), "after") : 0;
        return new((string?)properties.Element(W + "jc")?.Attribute(W + "val") ?? "left", start, end, saved > 0 ? saved - start - end : null, Twips(top) + before, Twips(bottom + gap) + after);
    }
    private static XElement? TablePlacement(XElement table, TableHost host, long width, long inset)
    {
        var position = Child(table, "pos");
        if (Attr(position, "treatAsChar") == "1")
        {
            var margin = Child(table, "outMargin"); var left = Twips(Number(margin, "left")); var right = Twips(Number(margin, "right")); var objectWidth = width + left + right;
            if (host.Align == "center" && host.Start == 0 && host.End == 0 && left == right && (host.Room is null || objectWidth <= host.Room)) return Value("jc", "center");
            var aligned = host.Align is "center" or "right"; if (aligned && host.Room is null) return Value("jc", host.Align); var offset = host.Start + left;
            if (aligned && host.Room is { } room && objectWidth <= room) offset += host.Align == "center" ? (room - objectWidth) / 2 : room - objectWidth;
            return new XElement(W + "tblInd", new XAttribute(W + "w", Math.Clamp(Round(offset + inset), -31680, 31680)), new XAttribute(W + "type", "dxa"));
        }
        if (Attr(position, "horzRelTo") == "PAGE") return null; var alignment = Attr(position, "horzAlign"); if (alignment is "CENTER" or "RIGHT") return Value("jc", alignment.ToLowerInvariant());
        var value = Twips(Number(position, "horzOffset")); return value is > 0 and < 20000 ? new XElement(W + "tblInd", new XAttribute(W + "w", value), new XAttribute(W + "type", "dxa")) : null;
    }
    private static long BodyHeight(Context context)
    { var section = context.CurrentSection ?? DefaultSection(); var page = section.Element(W + "pgSz"); var margin = section.Element(W + "pgMar"); return Math.Max(1440, ReadAttribute(page, "h", 16838) - ReadAttribute(margin, "top") - ReadAttribute(margin, "bottom")); }
}
