// HWP5 table/list-header records retain real cell grids, merge spans and nested editable blocks.
using System.Xml.Linq;

namespace Nawa.Documents;

public static partial class NativeHwpxImporter
{
    private sealed partial class BinaryHangul
    {
        private XElement BinaryTable(BinaryRecord control, int depth)
        {
            Step(); if (depth > 24) throw Limit("Binary Hangul tables exceed the nested-container budget."); var tableRecord = control.Children.FirstOrDefault(r => r.Tag == 77) ?? throw BinaryBad("A Hangul table has no table-definition record."); var t = new HwpBytes(tableRecord.Data); t.Require(0, 18);
            var rows = t.U16(4); var columns = t.U16(6); if (rows is < 1 or > 4096 || columns is < 1 or > 63) throw Limit("A Hangul table exceeds 4,096 rows or 63 Word columns.");
            t.Require(18, rows * 2 + 2); var border = t.U16(18 + rows * 2); var table = H("tbl", At("rowCnt", rows), At("colCnt", columns), At("borderFillIDRef", border), CommonObject(control),
                H("inMargin", At("left", t.U16(10)), At("right", t.U16(12)), At("top", t.U16(14)), At("bottom", t.U16(16))));
            var flags = t.U32(0); table.Add(At("pageBreak", (flags & 3) == 0 ? "NONE" : "CELL")); if ((flags & 4) != 0) Warn("automatic repeating table header requires review"); if (t.U16(8) != 0) Warn("table-cell spacing uses Word grid spacing");
            if (t.Length >= 22 + rows * 2 && t.U16(20 + rows * 2) != 0) Warn("table zone-specific border overrides are not retained");
            var xmlRows = Enumerable.Range(0, rows).Select(_ => H("tr")).ToArray(); var count = 0; var listHeaders = Lists(control);
            foreach (var (header, paragraphs) in listHeaders)
            {
                Step(); var c = new HwpBytes(header.Data);
                if (c.Length < 34)
                {
                    if (c.Length >= 20 && paragraphs.Count > 0) { var captionFlags = c.U32(8); var side = (captionFlags & 3) switch { 2 => "TOP", 3 => "BOTTOM", 0 => "LEFT", _ => "RIGHT" }; table.Add(H("caption", At("side", side), H("subList", paragraphs.Select(p => BinaryParagraph(p, depth + 1))))); if (side is "LEFT" or "RIGHT") Warn("side table captions are placed below their table"); } else Warn("unrecognized short table list header"); continue;
                }
                var at = 8; bool Valid(int position) => c.Length >= position + 26 && c.U16(position) < columns && c.U16(position + 2) < rows && c.U16(position + 4) >= 1 && c.U16(position + 6) >= 1 && (long)c.U16(position) + c.U16(position + 4) <= columns && (long)c.U16(position + 2) + c.U16(position + 6) <= rows && c.U32(position + 8) > 0;
                if (!Valid(at)) { if (Valid(6)) at = 6; else throw BinaryBad("A Hangul table cell has invalid addresses or merge spans."); }
                if (++count > 100000) throw Limit("A Hangul table exceeds 100,000 cells."); var col = c.U16(at); var row = c.U16(at + 2); var columnSpan = c.U16(at + 4); var rowSpan = c.U16(at + 6); var listFlags = c.U32(at == 8 ? 4 : 2); var paragraphCount = c.U16(0);
                if (paragraphCount != paragraphs.Count) throw BinaryBad("A Hangul table cell's paragraph count does not match its record list.");
                var subList = H("subList", At("vertAlign", ((listFlags >> 5) & 3) switch { 1 => "CENTER", 2 => "BOTTOM", _ => "TOP" }), paragraphs.Select(p => BinaryParagraph(p, depth + 1)));
                if (!subList.Elements().Any()) subList.Add(H("p", H("run", At("charPrIDRef", 0), H("t", ""))));
                if ((listFlags & 7) != 0) Warn("vertical table-cell text is reconstructed horizontally");
                var cell = H("tc", At("borderFillIDRef", c.U16(at + 24)), At("hasMargin", (listFlags >> 16) & 1), H("cellAddr", At("colAddr", col), At("rowAddr", row)), H("cellSpan", At("colSpan", columnSpan), At("rowSpan", rowSpan)), H("cellSz", At("width", c.U32(at + 8)), At("height", c.U32(at + 12))), H("cellMargin", At("left", c.U16(at + 16)), At("right", c.U16(at + 18)), At("top", c.U16(at + 20)), At("bottom", c.U16(at + 22))), subList); xmlRows[row].Add(cell);
            }
            if (count == 0) throw BinaryBad("The Hangul table has no readable cells."); table.Add(xmlRows); return table;
        }
        private static List<(BinaryRecord Header, List<BinaryRecord> Paragraphs)> Lists(BinaryRecord control)
        {
            var lists = new List<(BinaryRecord Header, List<BinaryRecord> Paragraphs)>();
            foreach (var item in control.Children)
            {
                if (item.Tag == 72) lists.Add((item, TopParagraphs(item).ToList())); else if (item.Tag == 66 && lists.Count > 0) lists[^1].Paragraphs.Add(item);
            }
            return lists;
        }
    }
}
