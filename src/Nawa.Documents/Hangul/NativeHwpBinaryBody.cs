// HWP5 paragraph, run, control, table and image records; editable content is never taken from PrvText.
using System.Globalization;
using System.Text;
using System.Xml.Linq;

namespace Nawa.Documents;

public static partial class NativeHwpxImporter
{
    private sealed partial class BinaryHangul
    {
        private XElement BinaryParagraph(BinaryRecord record, int depth)
        {
            Step(); if (depth > 32) throw Limit("Binary Hangul paragraphs exceed 32 nested containers."); var h = new HwpBytes(record.Data); h.Require(0, 22);
            var paraId = h.U16(8); var named = h.Byte(10); if (paraId >= Math.Max(1, paragraphStyleCount)) throw BinaryBad("A paragraph references a missing paragraph style.");
            var paragraph = H("p", At("paraPrIDRef", paraId), At("pageBreak", (h.Byte(11) & 4) == 0 ? 0 : 1)); if ((h.Byte(11) & 8) != 0) Warn("column breaks require review after conversion");
            var textRecords = record.Children.Where(r => r.Tag == 67).ToArray(); if (textRecords.Length > 1) throw BinaryBad("A paragraph has repeated text records.");
            var text = textRecords.FirstOrDefault()?.Data ?? ReadOnlyMemory<byte>.Empty; if (text.Length % 2 != 0 || text.Length > 32 * 1024 * 1024) throw BinaryBad("A paragraph contains malformed UTF-16 text.");
            var count = (int)(h.U32(0) & 0x7fffffff); if (count > 16 * 1024 * 1024) throw Limit("One Hangul paragraph exceeds the text budget."); if (text.Length != 0 && text.Length / 2 != count) throw BinaryBad("A paragraph text length differs from its declared character count.");
            var charRuns = new List<(int Start, int Style)>(); foreach (var shapes in record.Children.Where(r => r.Tag == 68))
            {
                var b = new HwpBytes(shapes.Data); if (b.Length % 8 != 0) throw BinaryBad("The paragraph character style table is malformed.");
                for (var at = 0; at < b.Length; at += 8) { var start = b.U32(at); var style = b.U32(at + 4); if (start > count || style >= Math.Max(1, characterCount) || charRuns.Count > 0 && start <= charRuns[^1].Start) throw BinaryBad("A paragraph character-style reference is invalid."); charRuns.Add(((int)start, (int)style)); }
            }
            if (charRuns.Count == 0) charRuns.Add((0, named < namedStyles.Count ? namedStyles[named].Character : 0)); if (charRuns[0].Start != 0) throw BinaryBad("Paragraph character styles must begin at position zero.");
            var controls = record.Children.Where(r => r.Tag == 71).ToList(); var controlQueues = controls.GroupBy(c => ControlId(c.Data.Span), StringComparer.Ordinal).ToDictionary(group => group.Key, group => new Queue<BinaryRecord>(group), StringComparer.Ordinal); var used = new HashSet<BinaryRecord>(); var styleIndex = 0; var cursor = 0; XElement? run = null; var buffer = new StringBuilder();
            void Flush() { if (buffer.Length > 0) { run!.Add(H("t", Clean(buffer.ToString()))); buffer.Clear(); } }
            XElement Run() { if (run is null) { run = H("run", At("charPrIDRef", charRuns[styleIndex].Style)); paragraph.Add(run); } return run; }
            void Emit(BinaryRecord control) { Flush(); used.Add(control); foreach (var item in BinaryControl(control, depth + 1)) Run().Add(item); }
            var data = new HwpBytes(text);
            while (cursor < text.Length / 2)
            {
                Step(); while (styleIndex + 1 < charRuns.Count && charRuns[styleIndex + 1].Start <= cursor) { Flush(); styleIndex++; run = null; } _ = Run(); var code = data.U16(cursor * 2);
                if (code >= 32) { buffer.Append((char)code); cursor++; continue; }
                if (code is 0 or 13) { cursor++; continue; } if (code == 10) { buffer.Append('\n'); cursor++; continue; } if (code == 24) { buffer.Append('-'); cursor++; continue; } if (code == 30) { buffer.Append('\u00a0'); cursor++; continue; } if (code == 31) { buffer.Append('\u2005'); cursor++; continue; }
                if (code is >= 1 and <= 23)
                {
                    if (cursor + 8 > text.Length / 2) throw BinaryBad("An extended Hangul control is truncated.");
                    if (code == 9) buffer.Append('\t');
                    else
                    {
                        var id = ControlId(data.Span.Slice(cursor * 2 + 2, 4)); var control = controlQueues.TryGetValue(id, out var queue) && queue.Count > 0 ? queue.Dequeue() : null;
                        if (control is not null) Emit(control); else if (code is not (3 or 4)) Warn("unresolved extended control " + code);
                    }
                    cursor += 8; continue;
                }
                Warn("reserved character control " + code); cursor++;
            }
            Flush(); foreach (var control in controls.Where(c => !used.Contains(c))) Emit(control); if (!paragraph.Elements().Any()) paragraph.Add(H("run", At("charPrIDRef", 0), H("t", "")));
            foreach (var layout in record.Children.Where(r => r.Tag == 69))
            {
                var b = new HwpBytes(layout.Data); if (b.Length % 36 != 0) throw BinaryBad("A paragraph line-layout record is truncated."); var lines = H("linesegarray");
                for (var at = 0; at < b.Length; at += 36) lines.Add(H("lineseg", At("textpos", b.U32(at)), At("vertpos", b.I32(at + 4)), At("vertsize", b.I32(at + 8)), At("textheight", b.I32(at + 12)), At("spacing", b.I32(at + 20)), At("horzpos", b.I32(at + 24)), At("horzsize", b.I32(at + 28)))); paragraph.Add(lines);
            }
            if (record.Children.Any(r => r.Tag == 70)) Warn("range highlights and proofing tags are not retained"); return paragraph;
        }
        private List<XElement> BinaryControl(BinaryRecord control, int depth)
        {
            Step(); if (depth > 32) throw Limit("Binary Hangul controls exceed 32 nested containers."); var b = new HwpBytes(control.Data); b.Require(0, 4); var id = ControlId(b.Span);
            switch (id)
            {
                case "secd":
                    var page = control.Descendants().FirstOrDefault(r => r.Tag == 73); var section = H("secPr"); if (b.Length >= 20) section.Add(At("outlineShapeIDRef", b.U16(18)));
                    if (page is not null)
                    {
                        var p = new HwpBytes(page.Data); p.Require(0, 40); section.Add(H("pagePr", At("width", p.U32(0)), At("height", p.U32(4)), At("landscape", (p.U32(36) & 1) == 0 ? "WIDELY" : "NARROWLY"), H("margin", At("left", p.U32(8)), At("right", p.U32(12)), At("top", p.U32(16)), At("bottom", p.U32(20)), At("header", p.U32(24)), At("footer", p.U32(28)), At("gutter", p.U32(32)))));
                        if (((p.U32(36) >> 1) & 3) != 0) Warn("booklet/mirrored page binding requires layout review");
                    }
                    if (b.Length >= 8 && ((b.U32(4) >> 16) & 7) != 0) Warn("vertical writing is reconstructed in horizontal flow");
                    var result = new List<XElement> { section }; if (pageStart > 1) result.Add(H("ctrl", H("newNum", At("numType", "PAGE"), At("num", pageStart)))); return result;
                case "cold": var cols = b.Length >= 6 ? (b.U16(4) >> 2) & 255 : 1; return [H("ctrl", H("colPr", At("colCount", Math.Max(1, cols))))];
                case "tbl ": return [BinaryTable(control, depth)];
                case "gso ":
                    var pictures = control.Descendants().Where(r => r.Tag == 85).ToArray(); var drawingItems = new List<XElement>();
                    if (pictures.Length > 0) { if (pictures.Length > 1 || control.Descendants().Any(r => r.Tag == 86)) Warn("grouped pictures use the group object bounds"); drawingItems.AddRange(pictures.Select(p => BinaryPicture(control, p)).Where(e => e is not null).Cast<XElement>()); }
                    var text = TopParagraphs(control).ToArray(); if (text.Length > 0) drawingItems.Add(H("rect", CommonObject(control), H("drawText", H("subList", text.Select(p => BinaryParagraph(p, depth + 1))))));
                    if (control.Descendants().Any(r => r.Tag == 84)) drawingItems.Add(H("ole")); if (control.Descendants().Any(r => r.Tag == 95)) Warn("embedded chart data is not reconstructed"); if (control.Descendants().Any(r => r.Tag == 98)) Warn("embedded video behavior is not retained"); if (drawingItems.Count == 0) Warn("decorative vector shape is not reconstructed"); return drawingItems;
                case "head" or "foot":
                    var apply = b.Length >= 8 ? (b.U32(4) & 3) switch { 1 => "EVEN", 2 => "ODD", _ => "BOTH" } : "BOTH";
                    return [H("ctrl", H(id == "head" ? "header" : "footer", At("applyPageType", apply), H("subList", TopParagraphs(control).Select(p => BinaryParagraph(p, depth + 1)))))];
                case "fn  ": return [H("ctrl", H("footNote"))]; case "en  ": return [H("ctrl", H("endNote"))]; case "eqed": return [H("equation")];
                case "pgnp":
                    b.Require(4, 12); var flags = b.U32(4); var pos = (flags >> 8) & 15; var positions = new[] { "NONE", "TOP_LEFT", "TOP_CENTER", "TOP_RIGHT", "BOTTOM_LEFT", "BOTTOM_CENTER", "BOTTOM_RIGHT", "TOP_RIGHT", "BOTTOM_RIGHT", "TOP_LEFT", "BOTTOM_LEFT" };
                    if (pos > 6) Warn("inside/outside page-number position uses the first-page side"); return [H("ctrl", H("pageNum", At("pos", positions[Math.Min((int)pos, 10)]), At("formatType", BinaryNumberFormat((int)(flags & 255))), At("sideChar", Clean(((char)b.U16(14)).ToString()))))];
                case "pghd": b.Require(4, 2); return [H("ctrl", H("pageHiding", At("hidePageNum", (b.U16(4) & 32) != 0 ? 1 : 0)))];
                case "nwno": b.Require(4, 6); return (b.U32(4) & 15) == 0 ? [H("ctrl", H("newNum", At("numType", "PAGE"), At("num", b.U16(8))))] : [];
                case "atno":
                    b.Require(4, 12); Warn("automatic caption numbers retained as static editable text"); return [H("t", Clean(((char)b.U16(12)).ToString()) + FormatNumber(b.U16(8), BinaryNumberFormat((int)((b.U32(4) >> 4) & 255))) + Clean(((char)b.U16(14)).ToString()))];
                default: Warn("control " + Clean(id).Trim() + " is not retained; any stored display text remains editable"); return [];
            }
        }
        private static List<XElement> CommonObject(BinaryRecord control)
        {
            var b = new HwpBytes(control.Data); b.Require(0, 36); var flags = b.U32(4); var hRel = (flags >> 8) & 3; var vRel = (flags >> 3) & 3; var hAlign = (flags >> 10) & 7; var vAlign = (flags >> 5) & 7;
            return [H("sz", At("width", b.U32(16)), At("height", b.U32(20))), H("pos", At("treatAsChar", flags & 1), At("horzRelTo", hRel switch { 0 => "PAPER", 1 => "PAGE", 2 => "COLUMN", _ => "PARA" }), At("vertRelTo", vRel switch { 0 => "PAPER", 1 => "PAGE", _ => "PARA" }), At("horzAlign", hAlign switch { 1 => "CENTER", 2 => "RIGHT", 3 => "INSIDE", 4 => "OUTSIDE", _ => "LEFT" }), At("vertAlign", vAlign switch { 1 => "CENTER", 2 => "BOTTOM", 3 => "INSIDE", 4 => "OUTSIDE", _ => "TOP" }), At("horzOffset", b.I32(12)), At("vertOffset", b.I32(8)), At("allowOverlap", (flags >> 14) & 1)), H("outMargin", At("left", b.U16(28)), At("right", b.U16(30)), At("top", b.U16(32)), At("bottom", b.U16(34)))];
        }
        private XElement? BinaryPicture(BinaryRecord control, BinaryRecord picture)
        {
            var b = new HwpBytes(picture.Data); b.Require(0, 73); var id = b.U16(71); if (!binaryIds.TryGetValue(id, out var binary)) { Warn("picture refers to missing embedded data"); return null; }
            var objectBytes = new HwpBytes(control.Data); var wrap = (objectBytes.U32(4) >> 21) & 7; var node = H("pic", At("zOrder", Math.Max(0, objectBytes.I32(24))), At("textWrap", wrap switch { 0 => "SQUARE", 1 => "TIGHT", 2 => "THROUGH", 3 => "TOP_AND_BOTTOM", 4 => "BEHIND_TEXT", 5 => "IN_FRONT_OF_TEXT", _ => "SQUARE" }), CommonObject(control), H("img", At("binaryItemIDRef", binary)));
            var left = b.I32(44); var top = b.I32(48); var right = b.I32(52); var bottom = b.I32(56); var originalWidth = new[] { b.I32(12), b.I32(20), b.I32(28), b.I32(36) }.Max(); var originalHeight = new[] { b.I32(16), b.I32(24), b.I32(32), b.I32(40) }.Max();
            if (left != 0 || top != 0 || originalWidth > 0 && right != originalWidth || originalHeight > 0 && bottom != originalHeight) Warn("picture crop bounds need review");
            if (b.Length is > 78 and < 82) throw BinaryBad("An optional picture-effect header is truncated."); if (b.Length >= 82 && b.U32(78) != 0) Warn("picture shadow/glow/reflection effects are not retained"); return node;
        }
    }
}
