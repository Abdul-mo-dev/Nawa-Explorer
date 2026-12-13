using System.Globalization;
using System.Text.Json.Nodes;
using System.Xml.Linq;

namespace Nawa.Documents;

internal sealed partial class PresentationDocumentFormat
{
    private sealed record TableMerge(int Row, int Column, int Rows, int Columns);
    private static bool ApplyTableOperation(ArchivePackage package, string main, XDocument presentation, string operation, JsonObject args)
    {
        if (operation != "edit_table") return false;
        var slide = Slides(presentation).FirstOrDefault(s => s.Attribute("id")?.Value == args.Required("slideId", 32)) ?? throw new ArgumentException("Choose a slide.");
        var part = package.RelatedPart(main, slide.Attribute(R + "id")!.Value); var xml = package.Xml(part);
        var frame = xml.Descendants(Pn + "graphicFrame").FirstOrDefault(s => ShapeId(s) == args.Required("shapeId", 32)) ?? throw new ArgumentException("Choose an editable table.");
        var table = frame.Descendants(A + "tbl").FirstOrDefault() ?? throw new ArgumentException("Choose a table.");
        var grid = table.Element(A + "tblGrid") ?? throw new InvalidDataException("The table column grid is missing.");
        var rows = table.Elements(A + "tr").Select(r => new XElement(r)).ToList(); var widths = grid.Elements(A + "gridCol").Select(c => Math.Max(1, (long)Attribute(c, "w", 914400))).ToList();
        if (rows.Count is < 1 or > 200 || widths.Count is < 1 or > 100 || rows.Count * widths.Count > 10000) throw new DocumentOperationException("TABLE_EDIT_LIMIT", "Table editing supports up to 200 rows, 100 columns and 10,000 cells.");
        var cells = new List<List<XElement>>(); var merges = new List<TableMerge>();
        for (var r = 0; r < rows.Count; r++)
        {
            var source = rows[r].Elements(A + "tc").ToArray(); var line = new List<XElement>();
            for (var c = 0; c < source.Length; c++)
            {
                var cell = new XElement(source[c]); var at = line.Count; line.Add(cell);
                var span = Math.Clamp((int)Attribute(cell, "gridSpan", 1), 1, widths.Count - Math.Min(at, widths.Count - 1));
                var height = Math.Clamp((int)Attribute(cell, "rowSpan", 1), 1, rows.Count - r);
                var follower = cell.Attribute("hMerge")?.Value is "1" or "true" || cell.Attribute("vMerge")?.Value is "1" or "true";
                if (!follower && (span > 1 || height > 1)) merges.Add(new(r, at, height, span));
                if (source.Length < widths.Count && span > 1 && (c + 1 >= source.Length || source[c + 1].Attribute("hMerge")?.Value is not ("1" or "true")))
                    for (var i = 1; i < span; i++) line.Add(EmptyTableCell(cell));
            }
            while (line.Count < widths.Count) line.Add(EmptyTableCell(line.LastOrDefault()));
            if (line.Count != widths.Count) throw new DocumentOperationException("TABLE_GRID", "This table contains inconsistent grid cells. Its original XML is preserved.");
            cells.Add(line);
        }
        var row = args.Int("row"); var column = args.Int("column");
        if (row < 0 || row >= rows.Count || column < 0 || column >= widths.Count) throw new ArgumentException("Choose an existing table cell.");
        var action = args.Required("action", 64); var oldWidth = widths.Sum(); var oldHeight = rows.Sum(r => Math.Max(1, Attribute(r, "h", 457200)));
        if (action is "insert_row_before" or "insert_row_after")
        {
            if (rows.Count >= 200 || (rows.Count + 1) * widths.Count > 10000) throw new ArgumentException("The table has reached the editing row limit.");
            var at = row + (action.EndsWith("after", StringComparison.Ordinal) ? 1 : 0); var newRow = new XElement(rows[row]); newRow.Elements(A + "tc").Remove(); rows.Insert(at, newRow); cells.Insert(at, cells[row].Select(EmptyTableCell).ToList());
            merges = merges.Select(m => at <= m.Row ? m with { Row = m.Row + 1 } : at < m.Row + m.Rows ? m with { Rows = m.Rows + 1 } : m).ToList();
        }
        else if (action == "delete_row")
        {
            if (rows.Count == 1) throw new ArgumentException("Keep at least one table row.");
            foreach (var m in merges.Where(m => m.Row == row && m.Rows > 1)) cells[row + 1][m.Column] = new XElement(cells[row][m.Column]);
            rows.RemoveAt(row); cells.RemoveAt(row);
            merges = merges.Where(m => m.Row != row || m.Rows > 1).Select(m => row < m.Row ? m with { Row = m.Row - 1 } : row < m.Row + m.Rows ? m with { Rows = m.Rows - 1 } : m).ToList();
        }
        else if (action is "insert_column_before" or "insert_column_after")
        {
            if (widths.Count >= 100 || (widths.Count + 1) * rows.Count > 10000) throw new ArgumentException("The table has reached the editing column limit.");
            var at = column + (action.EndsWith("after", StringComparison.Ordinal) ? 1 : 0); widths.Insert(at, widths[column]); foreach (var line in cells) line.Insert(at, EmptyTableCell(line[column]));
            merges = merges.Select(m => at <= m.Column ? m with { Column = m.Column + 1 } : at < m.Column + m.Columns ? m with { Columns = m.Columns + 1 } : m).ToList();
        }
        else if (action == "delete_column")
        {
            if (widths.Count == 1) throw new ArgumentException("Keep at least one table column.");
            foreach (var m in merges.Where(m => m.Column == column && m.Columns > 1)) cells[m.Row][column + 1] = new XElement(cells[m.Row][column]);
            widths.RemoveAt(column); foreach (var line in cells) line.RemoveAt(column);
            merges = merges.Where(m => m.Column != column || m.Columns > 1).Select(m => column < m.Column ? m with { Column = m.Column - 1 } : column < m.Column + m.Columns ? m with { Columns = m.Columns - 1 } : m).ToList();
        }
        else if (action == "distribute_rows")
        { var height = (long)Math.Max(rows.Count, oldHeight); for (var r = 0; r < rows.Count; r++) rows[r].SetAttributeValue("h", height / rows.Count + (r < height % rows.Count ? 1 : 0)); }
        else if (action == "distribute_columns")
        { for (var c = 0; c < widths.Count; c++) widths[c] = oldWidth / widths.Count + (c < oldWidth % widths.Count ? 1 : 0); }
        else if (action == "merge")
        {
            var endRow = args.Int("rowEnd", row); var endColumn = args.Int("columnEnd", column);
            if (endRow < row || endRow >= rows.Count || endColumn < column || endColumn >= widths.Count || endRow == row && endColumn == column) throw new ArgumentException("Choose a rectangular range of at least two cells.");
            foreach (var m in merges)
                if (m.Row <= endRow && m.Row + m.Rows > row && m.Column <= endColumn && m.Column + m.Columns > column && (m.Row < row || m.Row + m.Rows - 1 > endRow || m.Column < column || m.Column + m.Columns - 1 > endColumn)) throw new ArgumentException("Include each existing merged cell completely.");
            var anchor = cells[row][column].Element(A + "txBody")!;
            for (var r = row; r <= endRow; r++) for (var c = column; c <= endColumn; c++)
            {
                if (r == row && c == column || merges.Any(m => m.Row <= r && m.Row + m.Rows > r && m.Column <= c && m.Column + m.Columns > c && (m.Row != r || m.Column != c))) continue;
                var body = cells[r][c].Element(A + "txBody"); if (body?.Descendants(A + "t").Any(t => t.Value.Length > 0) == true) anchor.Add(body.Elements(A + "p").Select(p => new XElement(p)));
                cells[r][c] = EmptyTableCell(cells[r][c]);
            }
            merges.RemoveAll(m => m.Row >= row && m.Row <= endRow && m.Column >= column && m.Column <= endColumn); merges.Add(new(row, column, endRow - row + 1, endColumn - column + 1));
        }
        else if (action == "split") merges.RemoveAll(m => m.Row <= row && m.Row + m.Rows > row && m.Column <= column && m.Column + m.Columns > column);
        else if (action == "format_cell")
        {
            if (cells[row][column].Element(A + "txBody") is { } body) PresentationRichText.Format(body, args);
            var properties = cells[row][column].Element(A + "tcPr"); if (properties is null) cells[row][column].Add(properties = new XElement(A + "tcPr"));
            if (args.ContainsKey("fill")) { properties.Elements().Where(e => e.Name.LocalName is "noFill" or "solidFill" or "gradFill" or "blipFill" or "pattFill" or "grpFill").Remove(); var fill = Fill(args.Text("fill")); if (properties.Element(A + "extLst") is { } extension) extension.AddBeforeSelf(fill); else properties.Add(fill); }
            if (args.ContainsKey("anchor")) { var anchor = args.Text("anchor"); if (anchor is not ("t" or "ctr" or "b")) throw new ArgumentException("Choose top, center or bottom alignment."); properties.SetAttributeValue("anchor", anchor); }
        }
        else if (action == "style")
        {
            var properties = table.Element(A + "tblPr"); if (properties is null) table.AddFirst(properties = new XElement(A + "tblPr"));
            foreach (var flag in new[] { "firstRow", "lastRow", "firstCol", "lastCol", "bandRow", "bandCol" }) if (args.ContainsKey(flag)) properties.SetAttributeValue(flag, args.Flag(flag) ? "1" : "0");
        }
        else throw new ArgumentException("Choose an available table edit action.");
        foreach (var cell in cells.SelectMany(line => line)) foreach (var key in new[] { "rowSpan", "gridSpan", "hMerge", "vMerge" }) cell.SetAttributeValue(key, null);
        foreach (var m in merges)
        {
            for (var r = m.Row; r < m.Row + m.Rows; r++) for (var c = m.Column; c < m.Column + m.Columns; c++)
            {
                var cell = cells[r][c];
                if (r == m.Row && c == m.Column) { if (m.Rows > 1) cell.SetAttributeValue("rowSpan", m.Rows); if (m.Columns > 1) cell.SetAttributeValue("gridSpan", m.Columns); }
                else { if (r != m.Row) cell.SetAttributeValue("vMerge", "1"); if (c != m.Column) cell.SetAttributeValue("hMerge", "1"); if (c == m.Column && m.Columns > 1) cell.SetAttributeValue("gridSpan", m.Columns); if (r == m.Row && m.Rows > 1) cell.SetAttributeValue("rowSpan", m.Rows); }
            }
        }
        grid.ReplaceNodes(widths.Select(width => new XElement(A + "gridCol", new XAttribute("w", width))));
        for (var r = 0; r < rows.Count; r++) { rows[r].Elements(A + "tc").Remove(); if (rows[r].Element(A + "extLst") is { } extension) extension.AddBeforeSelf(cells[r]); else rows[r].Add(cells[r]); }
        table.Elements(A + "tr").Remove(); if (table.Element(A + "extLst") is { } tableExtension) tableExtension.AddBeforeSelf(rows); else table.Add(rows);
        if (ShapeTransform(frame)?.Element(A + "ext") is { } extent)
        {
            extent.SetAttributeValue("cx", Math.Round(Attribute(extent, "cx", oldWidth) * widths.Sum() / Math.Max(1, oldWidth)).ToString(CultureInfo.InvariantCulture));
            extent.SetAttributeValue("cy", Math.Round(Attribute(extent, "cy", oldHeight) * rows.Sum(r => Math.Max(1, Attribute(r, "h", 457200))) / Math.Max(1, oldHeight)).ToString(CultureInfo.InvariantCulture));
        }
        package.SetXml(part, xml); return true;
    }
    private static XElement EmptyTableCell(XElement? template)
    {
        var cell = template is null ? new XElement(A + "tc", new XElement(A + "txBody", new XElement(A + "bodyPr"), new XElement(A + "lstStyle")), new XElement(A + "tcPr")) : new XElement(template);
        foreach (var key in new[] { "rowSpan", "gridSpan", "hMerge", "vMerge" }) cell.SetAttributeValue(key, null);
        var body = cell.Element(A + "txBody"); if (body is null) cell.AddFirst(body = new XElement(A + "txBody", new XElement(A + "bodyPr"), new XElement(A + "lstStyle")));
        var source = body.Element(A + "p"); var properties = source?.Element(A + "pPr"); var runProperties = source?.Element(A + "r")?.Element(A + "rPr");
        body.Elements(A + "p").Remove(); body.Add(new XElement(A + "p", properties is null ? null : new XElement(properties), new XElement(A + "r", runProperties is null ? null : new XElement(runProperties), new XElement(A + "t", "")))); return cell;
    }
}
