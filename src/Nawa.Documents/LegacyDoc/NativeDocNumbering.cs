// Native GenOffice doc2docx PlfLst/PlfLfo numbering port. Apache-2.0.
using System.Text;
using System.Xml.Linq;

namespace Nawa.Documents;

public static partial class NativeDocImporter
{
    private sealed partial class Reader
    {
        private readonly Dictionary<int, int> listIds = [];
        private readonly Dictionary<(int Id, int Level), Props> listParagraphProperties = [];
        private void ReadNumbering()
        {
            var pair = TablePair(73); var overrides = TablePair(74); if (pair.Length == 0 || overrides.Length == 0) return;
            Require(table, pair.Offset, 2, "list count"); var count = U16(table, pair.Offset); if (count > 4096) throw Limit("The Word file has too many list definitions.");
            var at = pair.Offset + 2 + count * 28; Require(table, pair.Offset + 2, count * 28, "list headers"); var all = E("numbering"); var abstracts = new Dictionary<uint, int>(); var baseLevels = new Dictionary<int, List<XElement>>();
            for (var i = 0; i < count; i++)
            {
                var head = pair.Offset + 2 + i * 28; var id = U32(table, head); var simple = (table[head + 26] & 1) != 0; var abstractId = i + 1; abstracts[id] = abstractId;
                var xml = E("abstractNum", new XAttribute(W + "abstractNumId", abstractId), V("multiLevelType", simple ? "singleLevel" : "multilevel"));
                for (var level = 0; level < (simple ? 1 : 9); level++) xml.Add(ReadLevel(ref at, level)); baseLevels[abstractId] = xml.Elements(W + "lvl").Select(x => new XElement(x)).ToList(); all.Add(xml);
            }
            Require(table, overrides.Offset, 4, "list overrides"); var n = Int(U32(table, overrides.Offset), "list override count"); if (n > 4096) throw Limit("The Word file has too many list overrides.");
            if (4L + n * 16 > overrides.Length) throw Corrupt("The list override directory is truncated."); at = overrides.Offset + 4 + n * 16;
            for (var i = 0; i < n; i++)
            {
                var head = overrides.Offset + 4 + i * 16; var list = U32(table, head); var levels = table[head + 12]; var xml = E("num", new XAttribute(W + "numId", 100 + i + 1));
                if (abstracts.TryGetValue(list, out var abstractId)) { xml.Add(V("abstractNumId", abstractId)); listIds[i + 1] = 100 + i + 1; }
                else Warn("A list override refers to a missing list definition; its paragraph text is retained without numbering.");
                var levelsForParagraph = baseLevels.GetValueOrDefault(abstractId)?.Select(x => new XElement(x)).ToList() ?? [];
                Require(table, at, 4, "list override CP"); at += 4;
                for (var j = 0; j < levels; j++)
                {
                    Require(table, at, 8, "list level override"); var start = U32(table, at); var flags = table[at + 4]; at += 8; var level = flags & 15;
                    if (level > 8) throw Corrupt("A list override has an invalid level."); var item = E("lvlOverride", new XAttribute(W + "ilvl", level));
                    if ((flags & 16) != 0) item.Add(V("startOverride", start));
                    if ((flags & 32) != 0) { var replacement = ReadLevel(ref at, level); item.Add(replacement); levelsForParagraph.RemoveAll(x => (int?)x.Attribute(W + "ilvl") == level); levelsForParagraph.Add(new XElement(replacement)); } xml.Add(item);
                }
                if (listIds.ContainsKey(i + 1))
                {
                    all.Add(xml);
                    foreach (var item in levelsForParagraph)
                    {
                        var props = new Props(); foreach (var property in item.Element(W + "pPr")?.Elements() ?? []) props.Items[property.Name.LocalName] = new XElement(property);
                        listParagraphProperties[(100 + i + 1, (int?)item.Attribute(W + "ilvl") ?? 0)] = props;
                    }
                }
            }
            package.SetXml("word/numbering.xml", new XDocument(all)); EnsureRelation("numbering", "numbering.xml"); package.AddContentType("word/numbering.xml", "application/vnd.openxmlformats-officedocument.wordprocessingml.numbering+xml");
        }
        private XElement ReadLevel(ref int at, int level)
        {
            Step(); Require(table, at, 28, "list level"); var start = U32(table, at); var format = table[at + 4]; var flags = table[at + 5]; var follow = table[at + 15];
            var cLength = table[at + 24]; var pLength = table[at + 25]; at += 28; Require(table, at, pLength + cLength + 2, "list formatting");
            var pBytes = table.AsSpan(at, pLength).ToArray(); at += pLength; var cBytes = table.AsSpan(at, cLength).ToArray(); at += cLength;
            var count = U16(table, at); at += 2; if (count > 256) throw Limit("A legacy list label exceeds 256 characters."); Require(table, at, count * 2, "list label");
            var label = new StringBuilder(); for (var i = 0; i < count; i++) { var value = U16(table, at + i * 2); if (value <= 8) label.Append('%').Append(value + 1); else label.Append((char)value); } at += count * 2;
            if (format == 23)
            {
                var first = label.Length == 0 ? '•' : label[0]; var glyph = first switch { '\uf0b7' => '•', '\uf0a7' => '▪', '\uf0d8' => '➢', '\uf0fc' => '✓', '\uf0e0' => '→', '\uf0a8' => '◆', '\uf06e' => '■', '\uf06c' => '●', '\uf0b8' => '○', _ => first };
                label.Clear().Append(glyph < 32 ? '•' : glyph);
            }
            var numberFormat = NumberFormat(format); var p = new Props(); var c = defaultRuns.Copy(); ApplyParagraph(p, pBytes); ApplyCharacter(c, cBytes);
            if (format == 23 && label.Length == 1 && label[0] < 0xe000) c.Items.Remove("rFonts");
            return E("lvl", new XAttribute(W + "ilvl", level), V("start", start == 0 ? 1 : start), V("numFmt", numberFormat), (flags & 8) != 0 ? V("lvlRestart", 0) : null,
                (flags & 4) != 0 ? E("isLgl") : null, V("suff", follow switch { 1 => "space", 2 => "nothing", _ => "tab" }), V("lvlText", XmlSafe(label.ToString())),
                V("lvlJc", (flags & 3) switch { 1 => "center", 2 => "right", _ => "left" }), p.Xml("pPr"), c.Xml("rPr"));
        }
        private static string NumberFormat(int code)
        {
            string[] names = ["decimal", "upperRoman", "lowerRoman", "upperLetter", "lowerLetter", "ordinal", "cardinalText", "ordinalText", "hex", "chicago", "ideographDigital", "japaneseCounting", "aiueo", "iroha", "decimalFullWidth", "decimalHalfWidth", "japaneseLegal", "japaneseDigitalTenThousand", "decimalEnclosedCircle", "decimalFullWidth2", "aiueoFullWidth", "irohaFullWidth", "decimalZero", "bullet", "ganada", "chosung", "decimalEnclosedFullstop", "decimalEnclosedParen", "decimalEnclosedCircleChinese", "ideographEnclosedCircle", "ideographTraditional", "ideographZodiac", "ideographZodiacTraditional", "taiwaneseCounting", "ideographLegalTraditional", "taiwaneseCountingThousand", "taiwaneseDigital", "chineseCounting", "chineseLegalSimplified", "chineseCountingThousand", "decimal", "koreanDigital", "koreanCounting", "koreanLegal", "koreanDigital2", "hebrew1", "arabicAlpha", "hebrew2", "arabicAbjad", "hindiVowels", "hindiConsonants", "hindiNumbers", "hindiCounting", "thaiLetters", "thaiNumbers", "thaiCounting", "vietnameseCounting", "numberInDash", "russianLower", "russianUpper"];
            return code == 255 ? "none" : code < names.Length ? names[code] : "decimal";
        }
        private void AddNumbering(Props p, byte[] input)
        {
            int? list = null, level = null; foreach (var s in Sprms(input)) { if (s.Code == 0x460b && s.Data.Length >= 2) list = I16(s.Data, 0); if (s.Code == 0x260a && s.Data.Length > 0) level = s.Data[0]; }
            if (list == 0) { p.Items.Remove("numPr"); return; }
            var old = p.Items.GetValueOrDefault("numPr"); var id = list is not null ? listIds.GetValueOrDefault(Math.Abs(list.Value)) : (int?)old?.Element(W + "numId")?.Attribute(W + "val") ?? 0;
            if (id > 0)
            {
                var chosenLevel = Math.Clamp(level ?? (int?)old?.Element(W + "ilvl")?.Attribute(W + "val") ?? 0, 0, 8);
                p.Items["numPr"] = E("numPr", V("ilvl", chosenLevel), V("numId", id));
                if (listParagraphProperties.TryGetValue((id, chosenLevel), out var inherited)) foreach (var key in new[] { "ind", "tabs" }) if (inherited.Items.TryGetValue(key, out var node)) p.Items[key] = new XElement(node);
            }
        }
    }
}
