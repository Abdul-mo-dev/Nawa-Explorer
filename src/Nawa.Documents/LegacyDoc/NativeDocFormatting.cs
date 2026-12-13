// GenOffice doc2docx formatting/styles/fonts port; provenance is in source-provenance.json.
using System.Globalization;
using System.Text;
using System.Xml.Linq;

namespace Nawa.Documents;

public static partial class NativeDocImporter
{
    private static readonly string[] Colors = ["auto", "000000", "0000FF", "00FFFF", "00FF00", "FF00FF", "FF0000", "FFFF00", "FFFFFF", "000080", "008080", "008000", "800080", "800000", "808000", "808080", "C0C0C0"];
    private static readonly string[] HighlightColors = ["none", "black", "blue", "cyan", "green", "magenta", "red", "yellow", "white", "darkBlue", "darkCyan", "darkGreen", "darkMagenta", "darkRed", "darkYellow", "darkGray", "lightGray"];
    private static readonly string[] ParagraphOrder = ["pStyle", "keepNext", "keepLines", "pageBreakBefore", "framePr", "widowControl", "numPr", "suppressLineNumbers", "pBdr", "shd", "tabs", "suppressAutoHyphens", "kinsoku", "wordWrap", "overflowPunct", "topLinePunct", "autoSpaceDE", "autoSpaceDN", "bidi", "adjustRightInd", "snapToGrid", "spacing", "ind", "contextualSpacing", "mirrorIndents", "suppressOverlap", "jc", "textDirection", "textAlignment", "textboxTightWrap", "outlineLvl", "divId", "cnfStyle", "rPr", "sectPr"];
    private static readonly string[] RunOrder = ["rStyle", "rFonts", "b", "bCs", "i", "iCs", "caps", "smallCaps", "strike", "dstrike", "outline", "shadow", "emboss", "imprint", "noProof", "snapToGrid", "vanish", "webHidden", "color", "spacing", "w", "kern", "position", "sz", "szCs", "highlight", "u", "effect", "bdr", "shd", "fitText", "vertAlign", "rtl", "cs", "em", "lang", "eastAsianLayout", "specVanish", "oMath"];
    private sealed class Props
    {
        public Dictionary<string, XElement> Items { get; } = new(StringComparer.Ordinal);
        public Props Copy() { var p = new Props(); p.Merge(this); return p; }
        public void Set(string name, object value) => Items[name] = V(name, value);
        public bool On(string name) => Items.TryGetValue(name, out var value) && (string?)value.Attribute(W + "val") is not "0" and not "false";
        public void Attr(string name, string attribute, object? value)
        { if (!Items.TryGetValue(name, out var node)) Items[name] = node = E(name); node.SetAttributeValue(W + attribute, value); }
        public void Merge(Props other)
        {
            foreach (var (name, value) in other.Items)
            {
                if (name is "rFonts" or "ind" or "spacing" or "lang" or "framePr" && Items.TryGetValue(name, out var existing))
                { foreach (var a in value.Attributes()) existing.SetAttributeValue(a.Name, a.Value); }
                else Items[name] = new XElement(value);
            }
        }
        public XElement Xml(string name)
        { var order = name == "rPr" ? RunOrder : ParagraphOrder; return E(name, Items.OrderBy(x => { var i = Array.IndexOf(order, x.Key); return i < 0 ? int.MaxValue : i; }).Select(x => new XElement(x.Value))); }
    }
    private sealed record Style(int Id, string Name, string Kind, int Base, int Next, byte[] P, byte[] C);
    private sealed record ResolvedStyle(Props P, Props C);
    private sealed partial class Reader
    {
        private readonly List<string> fonts = []; private readonly Dictionary<int, Style> styles = []; private readonly Dictionary<int, ResolvedStyle> resolvedStyles = [];
        private readonly Props defaultRuns = new(); private readonly Dictionary<(int, FormatRun?), Props> characterCache = [];
        private void ReadFonts()
        {
            var bytes = Bytes(15); if (bytes.Length == 0) return; Require(bytes, 0, 4, "font table"); var count = U16(bytes, 0); var extra = U16(bytes, 2); var at = 4;
            if (count > 4096) throw Limit("The Word document has too many font records.");
            for (var i = 0; i < count; i++)
            {
                Step(); Require(bytes, at, 1, "font record"); var length = bytes[at] + 1; Require(bytes, at, length, "font record");
                if (length < 42) throw Corrupt("A Word font record has no name."); var value = Encoding.Unicode.GetString(bytes, at + 40, (length - 40) & ~1).Split('\0')[0];
                fonts.Add(XmlSafe(value.Length > 255 ? value[..255] : value)); at += length + extra;
            }
            if (fonts.Count == 0) return; var xml = E("fonts", fonts.Distinct(StringComparer.Ordinal).Select(font => E("font", new XAttribute(W + "name", font))));
            package.SetXml("word/fontTable.xml", new XDocument(xml)); EnsureRelation("fontTable", "fontTable.xml"); package.AddContentType("word/fontTable.xml", "application/vnd.openxmlformats-officedocument.wordprocessingml.fontTable+xml");
        }
        private void ReadStyles()
        {
            defaultRuns.Set("sz", 22); defaultRuns.Set("szCs", 22);
            var bytes = Bytes(1); if (bytes.Length == 0) return; Require(bytes, 0, 20, "style table header"); var header = U16(bytes, 0); Require(bytes, 2, header, "style table header");
            var count = U16(bytes, 2); var baseSize = U16(bytes, 4); if (header < 18 || count > 4096 || baseSize is not 10 and not 18) throw Corrupt("The Word style table header is invalid.");
            foreach (var (slot, field) in new[] { (12, "ascii"), (14, "eastAsia"), (16, "hAnsi"), (18, "cs") }) if (header >= slot + 2) Font(defaultRuns, field, U16(bytes, 2 + slot));
            var at = 2 + header;
            for (var id = 0; id < count; id++)
            {
                Step(); Require(bytes, at, 2, "style length"); var length = U16(bytes, at); at += 2; if (length == 0) continue;
                Require(bytes, at, length, "style definition"); var start = at; var end = start + length; if (length < baseSize + 4) throw Corrupt("A Word style definition is truncated.");
                var info = U16(bytes, at + 2); var next = U16(bytes, at + 4); var cch = U16(bytes, at + baseSize); if (cch > 255 || baseSize + 4 + cch * 2 > length) throw Corrupt("A Word style name is invalid.");
                var name = XmlSafe(Encoding.Unicode.GetString(bytes, at + baseSize + 2, cch * 2)); var offset = at + baseSize + 4 + cch * 2; var upx = new List<byte[]>();
                for (var i = 0; i < (next & 15); i++)
                { if (((offset - start) & 1) != 0) offset++; if (offset + 2 > end) throw Corrupt("A style property length is missing."); var n = U16(bytes, offset); offset += 2; if (n > end - offset) throw Corrupt("A style property record is truncated."); upx.Add(bytes.AsSpan(offset, n).ToArray()); offset += n; }
                var kind = (info & 15) switch { 1 => "paragraph", 2 => "character", 3 => "table", 4 => "numbering", _ => "paragraph" };
                byte[] pp = [], cp = [];
                if (kind == "paragraph") { if (upx.Count > 0 && upx[0].Length >= 2) pp = upx[0][2..]; if (upx.Count > 1) cp = upx[1]; }
                else if (kind == "character" && upx.Count > 0) cp = upx[0];
                else if (upx.Count > 0) Warn("Legacy table/numbering style metadata is flattened into the imported table and list properties.");
                styles[id] = new(id, name.Length == 0 ? "Legacy style " + id : name, kind, info >> 4, next >> 4, pp, cp);
                at = end; if ((at & 1) != 0) at++;
            }
        }
        private ResolvedStyle Resolve(int id, HashSet<int>? visiting = null)
        {
            if (resolvedStyles.TryGetValue(id, out var value)) return value; var p = new Props(); var c = defaultRuns.Copy();
            if (!styles.TryGetValue(id, out var style)) return new(p, c);
            visiting ??= []; if (!visiting.Add(id) || visiting.Count > 64) throw Corrupt("The Word style hierarchy is cyclic or exceeds 64 levels.");
            if (style.Base != 0xfff && style.Base != id && styles.ContainsKey(style.Base)) { var inherited = Resolve(style.Base, visiting); p.Merge(inherited.P); c.Merge(inherited.C); }
            ApplyParagraph(p, style.P); AddNumbering(p, style.P); ApplyCharacter(c, style.C); visiting.Remove(id); return resolvedStyles[id] = new(p, c);
        }
        private void WriteStyles()
        {
            var all = E("styles", E("docDefaults", E("rPrDefault", defaultRuns.Xml("rPr")), E("pPrDefault", E("pPr"))));
            foreach (var style in styles.Values.Where(x => x.Kind is "paragraph" or "character"))
            {
                var resolved = Resolve(style.Id); var el = E("style", new XAttribute(W + "type", style.Kind), new XAttribute(W + "styleId", StyleId(style.Id)), E("name", new XAttribute(W + "val", style.Name)));
                if (style.Id == 0) el.SetAttributeValue(W + "default", "1");
                if (style.Kind == "paragraph" && styles.TryGetValue(style.Next, out var next) && next.Kind == "paragraph") el.Add(V("next", StyleId(style.Next)));
                if (style.Kind == "paragraph") el.Add(resolved.P.Xml("pPr")); el.Add(resolved.C.Xml("rPr")); all.Add(el);
            }
            package.SetXml("word/styles.xml", new XDocument(all)); EnsureRelation("styles", "styles.xml"); package.AddContentType("word/styles.xml", "application/vnd.openxmlformats-officedocument.wordprocessingml.styles+xml");
        }
        private static string StyleId(int id) => "w97-" + id.ToString(CultureInfo.InvariantCulture);
        private void Font(Props p, string attribute, int index) { if (index < fonts.Count) p.Attr("rFonts", attribute, fonts[index]); }
        private Props CharacterProps(int style, FormatRun? run)
        {
            if (characterCache.TryGetValue((style, run), out var cached)) return cached;
            var props = Resolve(style).C.Copy(); var sprms = run?.Sprms ?? [];
            foreach (var s in Sprms(sprms)) if (s.Code == 0x4a30 && s.Data.Length >= 2 && styles.TryGetValue(U16(s.Data, 0), out var found) && found.Kind == "character") props.Merge(Resolve(found.Id).C);
            ApplyCharacter(props, sprms); if (characterCache.Count > 100_000) throw Limit("The legacy Word formatting matrix exceeds its limit."); characterCache[(style, run)] = props; return props;
        }
        private void ApplyCharacter(Props p, byte[] input)
        {
            foreach (var s in Sprms(input))
            {
                if (s.Data.Length == 0) continue; var b = s.Data[0]; var u = s.Data.Length >= 2 ? U16(s.Data, 0) : b; var signed = s.Data.Length >= 2 ? I16(s.Data, 0) : b;
                var toggle = s.Code switch { 0x0835 => "b", 0x0836 => "i", 0x0837 => "strike", 0x0838 => "outline", 0x0839 => "shadow", 0x083a => "smallCaps", 0x083b => "caps", 0x083c => "vanish", 0x085a => "rtl", 0x085c => "bCs", 0x085d => "iCs", _ => null };
                if (toggle is not null) { if (b != 0x80) p.Set(toggle, b == 0x81 ? p.On(toggle) ? "0" : "1" : b == 0 ? "0" : "1"); continue; }
                switch (s.Code)
                {
                    case 0x2a3e: if (b < 0x80) p.Set("u", b switch { 0 => "none", 2 => "words", 3 => "double", 4 => "dotted", 6 => "thick", 7 => "dash", 9 => "dotDash", 10 => "dotDotDash", 11 => "wave", 20 => "dottedHeavy", 23 => "dashedHeavy", 25 => "dashDotHeavy", 26 => "dashDotDotHeavy", 27 => "wavyHeavy", 39 => "dashLong", 43 => "wavyDouble", 55 => "dashLongHeavy", _ => "single" }); break;
                    case 0x2a42: if (b < Colors.Length) p.Set("color", Colors[b]); break;
                    case 0x4a43: if (u > 0) p.Set("sz", u); break;
                    case 0x4a61: if (u > 0) p.Set("szCs", u); break;
                    case 0x2a48: p.Set("vertAlign", b switch { 1 => "superscript", 2 => "subscript", _ => "baseline" }); break;
                    case 0x2a0c: if (b < HighlightColors.Length) p.Set("highlight", HighlightColors[b]); break;
                    case 0x4a4f: Font(p, "ascii", u); break; case 0x4a50: Font(p, "eastAsia", u); break; case 0x4a51: Font(p, "hAnsi", u); break; case 0x4a5e: Font(p, "cs", u); break;
                    case 0x4845: p.Set("position", signed); break; case 0x484b: p.Set("kern", u); break; case 0x8840: p.Set("spacing", signed); break;
                    case 0x4852: if (u is > 0 and <= 600) p.Set("w", u); break;
                    case 0x6870: if (s.Data.Length >= 4) p.Set("color", Rgb(s.Data, 0)); break;
                    case 0x486d: case 0x4873: Language(p, "val", u); break; case 0x486e: case 0x4874: Language(p, "eastAsia", u); break; case 0x485f: Language(p, "bidi", u); break;
                    case 0x2a32: p.Items.Clear(); p.Merge(defaultRuns); break;
                }
            }
        }
        private static void Language(Props p, string attribute, int language)
        { try { var name = CultureInfo.GetCultureInfo(language).Name; if (name.Length > 0) p.Attr("lang", attribute, name); } catch (CultureNotFoundException) { } }
        private static string Rgb(byte[] bytes, int at) => bytes[at + 3] == 0xff ? "auto" : $"{bytes[at]:X2}{bytes[at + 1]:X2}{bytes[at + 2]:X2}";
        private void ApplyParagraph(Props p, byte[] input)
        {
            foreach (var s in Sprms(input))
            {
                if (s.Data.Length == 0) continue; var b = s.Data[0]; var u = s.Data.Length >= 2 ? U16(s.Data, 0) : b; var signed = s.Data.Length >= 2 ? I16(s.Data, 0) : b;
                switch (s.Code)
                {
                    case 0x2403: case 0x2461: p.Set("jc", b switch { 1 => "center", 2 => "right", 3 => "both", 4 => "distribute", _ => "left" }); break;
                    case 0x2441: p.Set("bidi", b == 0 ? "0" : "1"); break; case 0x2405: p.Set("keepLines", b == 0 ? "0" : "1"); break; case 0x2406: p.Set("keepNext", b == 0 ? "0" : "1"); break; case 0x2407: p.Set("pageBreakBefore", b == 0 ? "0" : "1"); break;
                    case 0x2431: p.Set("widowControl", b == 0 ? "0" : "1"); break;
                    case 0x845d: case 0x840e: p.Attr("ind", "right", signed); break; case 0x845e: case 0x840f: p.Attr("ind", "left", signed); break;
                    case 0x8460: case 0x8411: p.Attr("ind", signed < 0 ? "hanging" : "firstLine", Math.Abs((int)signed)); p.Attr("ind", signed < 0 ? "firstLine" : "hanging", null); break;
                    case 0x4455: p.Attr("ind", "rightChars", signed); break; case 0x4456: p.Attr("ind", "leftChars", signed); break; case 0x4457: p.Attr("ind", signed < 0 ? "hangingChars" : "firstLineChars", Math.Abs((int)signed)); break;
                    case 0x6412: if (s.Data.Length >= 4) { var line = I16(s.Data, 0); var multiple = U16(s.Data, 2) != 0; p.Attr("spacing", "line", Math.Abs((int)line)); p.Attr("spacing", "lineRule", multiple ? "auto" : line < 0 ? "exact" : "atLeast"); } break;
                    case 0xa413: p.Attr("spacing", "before", u); break; case 0xa414: p.Attr("spacing", "after", u); break; case 0x2640: if (b <= 9) p.Set("outlineLvl", b); break;
                    case 0xc60d: case 0xc615: ChangeTabs(p, s.Data, s.Code == 0xc615); break;
                    case 0x442d: case 0xc64d: var shade = Shading(s.Data, 0, s.Code == 0xc64d); if (shade is not null) p.Items["shd"] = shade; break;
                    case >= 0x6424 and <= 0x6427: AddBorder(p, "pBdr", new[] { "top", "left", "bottom", "right" }[s.Code - 0x6424], s.Data, 0, false); break;
                    case >= 0xc64e and <= 0xc651: AddBorder(p, "pBdr", new[] { "top", "left", "bottom", "right" }[s.Code - 0xc64e], s.Data, 0, true); break;
                    case 0x8418: p.Attr("framePr", "x", signed); break; case 0x8419: p.Attr("framePr", "y", signed); break; case 0x841a: p.Attr("framePr", "w", u); break;
                    case 0x842e: p.Attr("framePr", "vSpace", u); break; case 0x842f: p.Attr("framePr", "hSpace", u); break;
                    case 0x261b: p.Attr("framePr", "hAnchor", new[] { "text", "margin", "page", "text" }[(b >> 6) & 3]); p.Attr("framePr", "vAnchor", new[] { "margin", "page", "text", "text" }[(b >> 4) & 3]); break;
                    case 0x2423: p.Attr("framePr", "wrap", b switch { 0 => "around", 1 => "notBeside", 2 => "none", _ => "around" }); break;
                    case 0x442b: p.Attr("framePr", "h", u & 0x7fff); p.Attr("framePr", "hRule", (u & 0x8000) != 0 ? "exact" : "atLeast"); break;
                }
            }
        }
        private void ChangeTabs(Props p, byte[] bytes, bool close)
        {
            if (bytes.Length == 0) return; var removed = bytes[0]; var at = 1; if (at + removed * (close ? 4 : 2) >= bytes.Length) { Warn("A truncated paragraph tab record was omitted."); return; }
            var tabs = p.Items.TryGetValue("tabs", out var prior) ? new XElement(prior) : E("tabs");
            for (var i = 0; i < removed; i++) { var position = I16(bytes, at + i * 2); tabs.Elements().Where(x => (int?)x.Attribute(W + "pos") == position).Remove(); tabs.Add(E("tab", new XAttribute(W + "val", "clear"), new XAttribute(W + "pos", position))); }
            at += removed * (close ? 4 : 2); var added = bytes[at++]; if (at + added * 3 > bytes.Length) { Warn("A truncated paragraph tab record was omitted."); return; }
            for (var i = 0; i < added; i++)
            {
                var pos = I16(bytes, at + i * 2); var flags = bytes[at + added * 2 + i]; tabs.Elements().Where(x => (int?)x.Attribute(W + "pos") == pos).Remove();
                tabs.Add(E("tab", new XAttribute(W + "pos", pos), new XAttribute(W + "val", (flags & 7) switch { 1 => "center", 2 => "right", 3 => "decimal", 4 => "bar", _ => "left" }), new XAttribute(W + "leader", ((flags >> 3) & 7) switch { 1 => "dot", 2 => "hyphen", 3 => "underscore", 4 => "heavy", 5 => "middleDot", _ => "none" })));
            }
            p.Items["tabs"] = tabs;
        }
        private static XElement? Shading(byte[] bytes, int at, bool wide)
        {
            if (at + (wide ? 10 : 2) > bytes.Length) return null; var raw = U16(bytes, at); if (!wide && raw == 0xffff) return null;
            var pattern = wide ? U16(bytes, at + 8) : raw >> 10; var fore = wide ? Rgb(bytes, at) : (raw & 31) < Colors.Length ? Colors[raw & 31] : "auto"; var back = wide ? Rgb(bytes, at + 4) : ((raw >> 5) & 31) < Colors.Length ? Colors[(raw >> 5) & 31] : "auto";
            var patterns = new[] { "clear", "solid", "pct5", "pct10", "pct20", "pct25", "pct30", "pct40", "pct50", "pct60", "pct70", "pct75", "pct80", "pct90", "horzStripe", "vertStripe", "reverseDiagStripe", "diagStripe", "horzCross", "diagCross", "thinHorzStripe", "thinVertStripe", "thinReverseDiagStripe", "thinDiagStripe", "thinHorzCross", "thinDiagCross" };
            return E("shd", new XAttribute(W + "val", pattern < patterns.Length ? patterns[pattern] : "clear"), new XAttribute(W + "color", fore), new XAttribute(W + "fill", back));
        }
        private static XElement? Border(string side, byte[] bytes, int at, bool wide)
        {
            if (at + (wide ? 8 : 4) > bytes.Length) return null; var offset = wide ? at + 4 : at; var size = bytes[offset]; var style = bytes[offset + 1];
            var name = style switch { 0 or 255 => "nil", 1 => "single", 2 => "thick", 3 => "double", 5 => "hairline", 6 => "dotted", 7 => "dashed", 8 => "dotDash", 9 => "dotDotDash", 10 => "triple", 11 => "thinThickSmallGap", 12 => "thickThinSmallGap", 13 => "thinThickThinSmallGap", 14 => "thinThickMediumGap", 15 => "thickThinMediumGap", 16 => "thinThickThinMediumGap", 17 => "thinThickLargeGap", 18 => "thickThinLargeGap", 19 => "thinThickThinLargeGap", 20 => "wave", 21 => "doubleWave", 22 => "dashSmallGap", 23 => "dashDotStroked", 24 => "threeDEmboss", 25 => "threeDEngrave", 26 => "outset", 27 => "inset", _ => "single" };
            return E(side, new XAttribute(W + "val", name), new XAttribute(W + "sz", Math.Clamp((int)size, 2, 96)), new XAttribute(W + "color", wide ? Rgb(bytes, at) : bytes[at + 2] < Colors.Length ? Colors[bytes[at + 2]] : "auto"), new XAttribute(W + "space", bytes[offset + (wide ? 2 : 3)] & 31));
        }
        private static void AddBorder(Props props, string group, string side, byte[] bytes, int at, bool wide)
        { var border = Border(side, bytes, at, wide); if (border is null) return; if (!props.Items.TryGetValue(group, out var node)) props.Items[group] = node = E(group); node.Element(W + side)?.Remove(); node.Add(border); }
        private void EnsureRelation(string type, string target)
        {
            var relationships = package.Xml("word/_rels/document.xml.rels"); if (relationships.Root!.Elements().Any(x => (string?)x.Attribute("Type") == R.NamespaceName + "/" + type)) return;
            package.AddRelationship("word/document.xml", "legacyPart" + (++relationshipSequence), R.NamespaceName + "/" + type, target);
        }
        private void WriteSettings()
        {
            var xml = E("settings"); var dop = Bytes(31);
            if (dop.Length >= 12) xml.Add(V("defaultTabStop", U16(dop, 10)));
            if (dop.Length > 0 && (dop[0] & 1) != 0) xml.Add(E("evenAndOddHeaders"));
            xml.Add(E("updateFields", new XAttribute(W + "val", "false")));
            package.SetXml("word/settings.xml", new XDocument(xml)); EnsureRelation("settings", "settings.xml"); package.AddContentType("word/settings.xml", "application/vnd.openxmlformats-officedocument.wordprocessingml.settings+xml");
        }
    }
}
