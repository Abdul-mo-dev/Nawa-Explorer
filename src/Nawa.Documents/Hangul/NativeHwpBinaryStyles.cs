// HWP5 DocInfo structures mapped from Hancom's public format to the shared editable DOCX writer.
using System.Globalization;
using System.Text;
using System.Xml.Linq;
using OpenMcdf;

namespace Nawa.Documents;

public static partial class NativeHwpxImporter
{
    private sealed partial class BinaryHangul
    {
        private XElement ReadBinaryStyles(List<BinaryRecord> source)
        {
            var records = Flat(source).ToArray(); var head = H("head"); var properties = records.FirstOrDefault(r => r.Tag == 16);
            if (properties is not null) { var p = new HwpBytes(properties.Data); p.Require(0, 26); sectionCount = p.U16(0); pageStart = p.U16(2); }
            var mapping = records.FirstOrDefault(r => r.Tag == 17); var counts = mapping is null ? [] : Enumerable.Range(0, mapping.Data.Length / 4).Select(i => new HwpBytes(mapping.Data).I32(i * 4)).ToArray();
            if (counts.Any(count => count < 0 || count > 65535)) throw Limit("The HWP style table has an invalid count.");
            var fonts = records.Where(r => r.Tag == 19).ToArray(); var fontAt = 0; var languages = new[] { "HANGUL", "LATIN", "HANJA", "JAPANESE", "OTHER", "SYMBOL", "USER" };
            for (var lang = 0; lang < languages.Length; lang++)
            {
                var set = H("fontface", At("lang", languages[lang])); var count = counts.Length > lang + 1 ? counts[lang + 1] : lang == 0 ? fonts.Length : 0;
                if (fontAt + count > fonts.Length) throw BinaryBad("The HWP font counts do not match the font records.");
                for (var id = 0; id < count; id++) { Step(); var f = new HwpBytes(fonts[fontAt++].Data) { Position = 1 }; var name = f.SizedText(); set.Add(H("font", At("id", id), At("face", name))); }
                head.Add(set);
            }
            if (fontAt != fonts.Length) Warn("unmapped extra font records", fonts.Length - fontAt);
            var charId = 0; var paraId = 0; var borderId = 1; var binaryId = 1; var numberingId = 1; var bulletId = 1;
            foreach (var record in records)
            {
                Step(); switch (record.Tag)
                {
                    case 18: ReadBinaryData(record, binaryId++); break;
                    case 20: head.Add(ReadBinaryBorder(record, borderId++)); break;
                    case 21: head.Add(ReadBinaryCharacter(record, charId++)); break;
                    case 23: head.Add(ReadBinaryNumbering(record, numberingId++)); break;
                    case 24: head.Add(ReadBinaryBullet(record, bulletId++)); break;
                    case 25: head.Add(ReadBinaryParagraphStyle(record, paraId++)); break;
                    case 26:
                        var style = new HwpBytes(record.Data); _ = style.SizedText(); _ = style.SizedText(); style.Require(style.Position, 10); namedStyles.Add((style.U16(style.Position + 4), style.U16(style.Position + 6))); break;
                    case 22:
                        var tab = new HwpBytes(record.Data); if (tab.Length >= 8 && tab.U32(4) > 0) Warn("custom tab stops use the Word default tab spacing"); break;
                    case 27 or 28 or 32 or 92 or 94 or 96 or 97: Warn("document metadata record " + record.Tag + " is not retained"); break;
                }
            }
            characterCount = charId; paragraphStyleCount = paraId;
            if (charId == 0) head.Add(H("charPr", At("id", 0), At("height", 1000))); if (paraId == 0) head.Add(H("paraPr", At("id", 0)));
            return head;
        }
        private void ReadBinaryData(BinaryRecord record, int id)
        {
            var data = new HwpBytes(record.Data); var flags = data.U16(0); var kind = flags & 15;
            if (kind == 0) { Warn("external binary links are not accessed"); return; }
            if (kind is not (1 or 2)) { Warn("unknown embedded binary type"); return; }
            var storageId = data.U16(2); var ext = ""; if (kind == 1) { data.Position = 4; ext = data.SizedText().ToLowerInvariant(); }
            if (ext.Length > 12 || ext.Any(c => !char.IsAsciiLetterOrDigit(c))) throw BinaryBad("An embedded Hangul binary has an invalid extension.");
            if (!storage.TryGetEntryInfo("BinData", out var info) || info.Type != EntryType.Storage) { Warn("missing embedded binary storage"); return; }
            var folder = storage.OpenStorage("BinData"); var stem = "BIN" + storageId.ToString("X4", CultureInfo.InvariantCulture); var requested = stem + (ext.Length == 0 ? "" : "." + ext);
            var matches = folder.EnumerateEntries().Where(e => e.Type == EntryType.Stream && (e.Name.Equals(requested, StringComparison.OrdinalIgnoreCase) || kind == 2 && e.Name.Equals(stem, StringComparison.OrdinalIgnoreCase))).ToArray();
            if (matches.Length != 1) { Warn("missing or ambiguous embedded binary stream"); return; }
            var deflate = ((flags >> 4) & 3) switch { 0 => compressed, 1 => true, 2 => false, _ => throw BinaryBad("An embedded binary has unknown compression flags.") };
            var bytes = ReadStream(folder, matches[0].Name, deflate); var itemId = "binary" + id; binaryIds[id] = itemId; binaries["BinData/" + itemId + "." + (ext.Length == 0 ? "bin" : ext)] = bytes;
        }
        private XElement ReadBinaryCharacter(BinaryRecord record, int id)
        {
            var b = new HwpBytes(record.Data); b.Require(0, 68); var flags = b.U32(46);
            var node = H("charPr", At("id", id), At("height", Math.Clamp(b.I32(42), 100, 200000)), At("textColor", b.U32(52) == uint.MaxValue ? "#000000" : HwpColor(b.U32(52))), At("shadeColor", b.U32(60) == uint.MaxValue ? "#FFFFFF" : HwpColor(b.U32(60))),
                H("fontRef", At("hangul", b.U16(0)), At("latin", b.U16(2))), H("ratio", At("hangul", Math.Max(1, (int)b.Byte(14)))), H("spacing", At("hangul", unchecked((sbyte)b.Byte(21)))));
            if ((flags & 1) != 0) node.Add(H("italic")); if ((flags & 2) != 0) node.Add(H("bold")); if (((flags >> 2) & 3) != 0) node.Add(H("underline", At("type", "BOTTOM")));
            if (((flags >> 18) & 7) != 0) node.Add(H("strikeout", At("shape", "SOLID"))); if ((flags & (1u << 15)) != 0) node.Add(H("supscript")); if ((flags & (1u << 16)) != 0) node.Add(H("subscript"));
            if ((flags & 0x7f00) != 0) Warn("decorative character outline/shadow/emboss effects are omitted"); return node;
        }
        private XElement ReadBinaryParagraphStyle(BinaryRecord record, int id)
        {
            var b = new HwpBytes(record.Data); b.Require(0, 42); var flags = b.U32(0); var lineKind = b.Length >= 54 ? b.U32(46) & 31 : flags & 3; var line = b.Length >= 54 ? b.I32(50) : b.I32(24); var flags2 = b.Length >= 46 ? b.U32(42) : 0;
            var align = new[] { "JUSTIFY", "LEFT", "RIGHT", "CENTER", "DISTRIBUTE", "DISTRIBUTE_SPACE" }; var heading = (flags >> 23) & 3;
            var node = H("paraPr", At("id", id), H("align", At("horizontal", align[Math.Min((int)((flags >> 2) & 7), 5)])),
                H("margin", H("left", At("value", b.I32(4) / 2d)), H("right", At("value", b.I32(8) / 2d)), H("intent", At("value", b.I32(12) / 2d)), H("prev", At("value", b.I32(16) / 2d)), H("next", At("value", b.I32(20) / 2d))),
                H("lineSpacing", At("type", lineKind switch { 1 => "FIXED", 3 => "AT_LEAST", _ => "PERCENT" }), At("value", lineKind == 2 ? 100 : Math.Max(1, line))),
                H("breakSetting", At("keepWithNext", (flags >> 17) & 1), At("keepLines", (flags >> 18) & 1), At("pageBreakBefore", (flags >> 19) & 1), At("breakNonLatinWord", (flags & 128) == 0 ? "BREAK_WORD" : "KEEP_WORD")),
                H("autoSpacing", At("eAsianEng", (flags2 >> 4) & 1), At("eAsianNum", (flags2 >> 5) & 1)));
            if (lineKind == 2) Warn("space-only line spacing is approximated as single line spacing");
            if (heading != 0) node.Add(H("heading", At("type", heading switch { 1 => "OUTLINE", 2 => "NUMBER", _ => "BULLET" }), At("idRef", b.U16(30)), At("level", (flags >> 25) & 7)));
            if (b.U16(32) != 0) Warn("paragraph border/fill is not retained"); return node;
        }
        private XElement ReadBinaryBorder(BinaryRecord record, int id)
        {
            var b = new HwpBytes(record.Data); b.Require(0, 36); var widths = new[] { .1, .12, .15, .2, .25, .3, .4, .5, .6, .7, 1, 1.5, 2, 3, 4, 5 }; var types = new[] { "NONE", "SOLID", "DASH", "DOT", "DASH_DOT", "DASH_DOT_DOT", "LONG_DASH", "CIRCLE", "DOUBLE_SLIM", "SLIM_THICK", "THICK_SLIM", "SLIM_THICK_SLIM", "WAVE", "DOUBLE_WAVE", "THICK_3D", "THICK_3D_REVERS", "3D", "3D_REVERS" };
            var node = H("borderFill", At("id", id)); var sides = new[] { "leftBorder", "rightBorder", "topBorder", "bottomBorder" };
            for (var i = 0; i < 4; i++) { var color = b.U32(10 + i * 4); node.Add(H(sides[i], At("type", color == uint.MaxValue ? "NONE" : types[Math.Min(b.Byte(2 + i), (byte)17)]), At("width", widths[Math.Min(b.Byte(6 + i), (byte)15)].ToString(CultureInfo.InvariantCulture) + " mm"), At("color", HwpColor(color)))); }
            var fill = b.U32(32); if ((fill & 1) != 0) { b.Require(36, 12); if (b.U32(36) != uint.MaxValue) node.Add(H("fillBrush", H("winBrush", At("faceColor", HwpColor(b.U32(36)))))); if (b.I32(44) != -1) Warn("table-cell hatch pattern is reduced to its background color"); }
            if ((fill & 6) != 0) Warn("table-cell gradient or image fill is omitted"); if ((b.U16(0) & 0x3ffc) != 0) Warn("table-cell diagonal borders are omitted"); return node;
        }
        private XElement ReadBinaryNumbering(BinaryRecord record, int id)
        {
            var b = new HwpBytes(record.Data); var heads = new List<XElement>();
            for (var level = 1; level <= 7; level++)
            {
                b.Require(b.Position, 14); var at = b.Position; var flags = b.U32(at); var offset = b.I16(at + 6); b.Position += 12; var text = b.SizedText();
                heads.Add(H("paraHead", At("level", level), At("numFormat", BinaryNumberFormat((int)((flags >> 5) & 15))), At("autoIndent", (flags >> 3) & 1), At("textOffsetType", (flags & 16) == 0 ? "PERCENT" : "HWPUNIT"), At("textOffset", offset), text));
            }
            var start = b.Remaining >= 2 ? b.Next16() : (ushort)1; for (var i = 0; i < heads.Count; i++) heads[i].Add(At("start", version >= 0x05000205 && b.Remaining >= 4 ? Math.Max(1, b.Next32()) : Math.Max(1, (int)start)));
            if (b.Remaining > 0) Warn("extended numbering levels above seven are not retained"); return H("numbering", At("id", id), heads);
        }
        private XElement ReadBinaryBullet(BinaryRecord record, int id)
        {
            var b = new HwpBytes(record.Data); b.Require(0, 14); var flags = b.U32(0); var glyph = b.U16(12); if (b.Length >= 18 && b.U32(14) != 0) Warn("image bullets are reduced to their character fallback");
            return H("bullet", At("id", id), At("char", Clean(((char)glyph).ToString())), H("paraHead", At("autoIndent", (flags >> 3) & 1), At("textOffsetType", (flags & 16) == 0 ? "PERCENT" : "HWPUNIT"), At("textOffset", b.I16(6))));
        }
        private static string BinaryNumberFormat(int format) => format switch { 1 => "CIRCLED_DIGIT", 2 => "ROMAN_CAPITAL", 3 => "ROMAN_SMALL", 4 => "LATIN_CAPITAL", 5 => "LATIN_SMALL", 6 => "CIRCLED_LATIN_CAPITAL", 7 => "CIRCLED_LATIN_SMALL", 8 => "HANGUL_SYLLABLE", 9 => "CIRCLED_HANGUL_SYLLABLE", 10 => "HANGUL_JAMO", 11 => "CIRCLED_HANGUL_JAMO", 12 => "HANGUL_DIGIT", 13 => "HANJA_DIGIT", 14 => "CIRCLED_HANJA_DIGIT", _ => "DIGIT" };
    }
}
