// HWPX style and numbering adaptation from GenOffice hwp2docx (Apache-2.0).
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace Nawa.Documents;

public static partial class NativeHwpxImporter
{
    private static void ReadHeader(Context context, XDocument header)
    {
        var fonts = new Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal);
        foreach (var face in Descendants(header.Root, "fontface")) { var set = new Dictionary<string, string>(StringComparer.Ordinal); foreach (var font in Children(face, "font")) set[Attr(font, "id")] = Clean(Attr(font, "face"))[..Math.Min(255, Clean(Attr(font, "face")).Length)]; fonts[Attr(face, "lang")] = set; }
        string? Font(string lang, string id) => fonts.TryGetValue(lang, out var set) ? set.GetValueOrDefault(id) : null;
        foreach (var node in Descendants(header.Root, "charPr"))
        {
            context.Step(); var size = (int)Math.Clamp(Round(Number(node, "height", 1000) / 50), 2, 4000); var r = new XElement(W + "rPr");
            var references = Child(node, "fontRef"); var hangul = Font("HANGUL", Attr(references, "hangul")); var latin = Font("LATIN", Attr(references, "latin"));
            if (hangul is not null || latin is not null) { var asian = hangul ?? latin!; var ascii = latin ?? hangul!; r.Add(new XElement(W + "rFonts", new XAttribute(W + "ascii", ascii), new XAttribute(W + "hAnsi", ascii), new XAttribute(W + "eastAsia", asian))); context.Fonts.Add(asian); context.Fonts.Add(ascii); }
            if (Child(node, "bold") is not null) { r.Add(Value("b", 1)); r.Add(Value("bCs", 1)); } if (Child(node, "italic") is not null) { r.Add(Value("i", 1)); r.Add(Value("iCs", 1)); }
            if (Attr(Child(node, "underline"), "type", "NONE") != "NONE") r.Add(Value("u", "single"));
            if (Attr(Child(node, "strikeout"), "shape", "NONE") is not ("NONE" or "3D")) r.Add(Value("strike", 1));
            if (Color(Attr(node, "textColor")) is { } color) r.Add(Value("color", color));
            if (Color(Attr(node, "shadeColor")) is { } fill && fill != "FFFFFF") r.Add(new XElement(W + "shd", new XAttribute(W + "val", "clear"), new XAttribute(W + "color", "auto"), new XAttribute(W + "fill", fill)));
            r.Add(Value("sz", size), Value("szCs", size)); if (Child(node, "supscript") is not null) r.Add(Value("vertAlign", "superscript")); else if (Child(node, "subscript") is not null) r.Add(Value("vertAlign", "subscript"));
            var scale = Math.Clamp(Number(Child(node, "ratio"), "hangul", 100), 1, 600); if (scale != 100) r.Add(Value("w", Round(scale)));
            context.Characters[Attr(node, "id")] = new(r, size, hangul, latin, scale, Math.Clamp(Number(Child(node, "spacing"), "hangul"), -100, 1000));
        }
        foreach (var node in Descendants(header.Root, "paraPr"))
        {
            context.Step(); var items = Unwrap(node).ToArray(); XElement? Find(string name) => items.FirstOrDefault(item => item.Name.LocalName == name); var properties = new XElement(W + "pPr");
            var align = Attr(Find("align"), "horizontal") switch { "CENTER" => "center", "RIGHT" => "right", "JUSTIFY" => "both", "DISTRIBUTE" or "DISTRIBUTE_SPACE" => "distribute", _ => "left" };
            properties.Add(Value("jc", align)); var margin = Find("margin"); long Measure(string name) { var child = Child(margin, name); return Attr(child, "unit", "HWPUNIT") == "HWPUNIT" ? Twips(Number(child, "value")) : 0; }
            var left = Measure("left"); var first = Measure("intent"); var right = Measure("right"); if (first < 0) left -= first;
            if (left != 0 || first != 0 || right != 0) { var ind = new XElement(W + "ind", new XAttribute(W + "left", left), new XAttribute(W + "right", right)); if (first != 0) ind.Add(new XAttribute(W + (first > 0 ? "firstLine" : "hanging"), Math.Abs(first))); properties.Add(ind); }
            var spacing = new XElement(W + "spacing", new XAttribute(W + "before", Math.Max(0, Measure("prev"))), new XAttribute(W + "after", Math.Max(0, Measure("next")))); properties.Add(spacing);
            var line = Find("lineSpacing"); var lineKind = Attr(line, "type", "PERCENT"); var amount = Math.Clamp(Number(line, "value", 160), 1, 1000000);
            if (lineKind is "FIXED" or "AT_LEAST") { spacing.Add(new XAttribute(W + "line", Math.Max(1, Twips(amount))), new XAttribute(W + "lineRule", lineKind == "FIXED" ? "exact" : "atLeast")); }
            var breaks = Find("breakSetting"); foreach (var (source, target) in new[] { ("pageBreakBefore", "pageBreakBefore"), ("keepWithNext", "keepNext"), ("keepLines", "keepLines") }) if (Attr(breaks, source) == "1") properties.Add(Value(target, 1));
            var auto = Find("autoSpacing"); if (Attr(auto, "eAsianEng") != "1") properties.Add(Value("autoSpaceDE", 0)); if (Attr(auto, "eAsianNum") != "1") properties.Add(Value("autoSpaceDN", 0)); if (Attr(breaks, "breakNonLatinWord") != "BREAK_WORD") properties.Add(Value("wordWrap", 0));
            var heading = Find("heading"); var kind = Attr(heading, "type") switch { "OUTLINE" => "outline", "NUMBER" => "number", "BULLET" => "bullet", _ => null };
            context.Paragraphs[Attr(node, "id")] = new(properties, line is not null && lineKind == "PERCENT" ? Math.Min(1000, amount) : 0, kind, Attr(heading, "idRef"), (int)Math.Clamp(Number(heading, "level"), 0, 9));
        }
        foreach (var node in Descendants(header.Root, "borderFill"))
        {
            context.Step(); context.Borders[Attr(node, "id")] = new(ReadBorder(Child(node, "leftBorder")), ReadBorder(Child(node, "rightBorder")), ReadBorder(Child(node, "topBorder")), ReadBorder(Child(node, "bottomBorder")), Color(Attr(Descendants(node, "winBrush").FirstOrDefault(), "faceColor")));
        }
        foreach (var node in Descendants(header.Root, "bullet")) { var h = ReadHead(Child(node, "paraHead")); context.Bullets[Attr(node, "id")] = h with { Text = Clean(Attr(node, "char")) }; }
        foreach (var node in Descendants(header.Root, "numbering")) { var levels = new Dictionary<int, Heading>(); foreach (var h in Children(node, "paraHead")) levels[(int)Math.Clamp(Number(h, "level", 1), 1, 10)] = ReadHead(h); context.Numberings[Attr(node, "id")] = levels; }
    }
    private static IEnumerable<XElement> Unwrap(XElement node)
    {
        foreach (var child in node.Elements())
        {
            if (child.Name.LocalName != "switch") yield return child;
            else { var chosen = Children(child, "case").FirstOrDefault(branch => Attr(branch, "required-namespace").EndsWith("HwpUnitChar", StringComparison.Ordinal)) ?? Child(child, "default") ?? Child(child, "case"); if (chosen is not null) foreach (var inner in Unwrap(chosen)) yield return inner; }
        }
    }
    private static Heading ReadHead(XElement? node) => new(Clean(string.Concat(node?.Nodes().OfType<XText>().Select(t => t.Value) ?? [])), (long)Math.Clamp(Number(node, "start", 1), 1, 1000000000), Attr(node, "numFormat", "DIGIT"), Attr(node, "autoIndent") == "1", Attr(node, "textOffsetType", "PERCENT") == "PERCENT", Number(node, "textOffset", 50));
    private static Heading? NextHead(Context context, ParagraphStyle shape)
    {
        if (shape.Kind is null) return null; var id = shape.Kind == "outline" ? context.OutlineId : shape.HeadingId ?? "";
        if (shape.Kind == "bullet") return context.Bullets.GetValueOrDefault(id);
        var level = shape.Level + 1; if (!context.Numberings.TryGetValue(id, out var levels) || !levels.TryGetValue(level, out var head)) return null;
        if (!context.Counts.TryGetValue(id, out var counts)) context.Counts[id] = counts = new long[11];
        for (var i = 1; i < level; i++) if (counts[i] == 0) counts[i] = (levels.GetValueOrDefault(i)?.Start ?? 1) - 1;
        counts[level] = counts[level] == 0 ? head.Start : counts[level] + 1; Array.Clear(counts, level + 1, counts.Length - level - 1);
        var text = Regex.Replace(head.Text, @"\^(\d*)", match => { if (!int.TryParse(match.Groups[1].Value, out var i)) return ""; if (i is < 1 or > 10) return ""; return FormatNumber(Math.Max(1, counts[i]), levels.GetValueOrDefault(i)?.Format ?? "DIGIT"); }); return head with { Text = text };
    }
    private static string FormatNumber(long value, string format)
    {
        var n = Math.Max(1, value); string Cycle(string characters) => characters[(int)((n - 1) % characters.Length)].ToString();
        return format switch
        {
            "CIRCLED_DIGIT" when n <= 20 => char.ConvertFromUtf32((int)(0x2460 + n - 1)), "ROMAN_CAPITAL" => Roman(n), "ROMAN_SMALL" => Roman(n).ToLowerInvariant(),
            "LATIN_CAPITAL" => Cycle("ABCDEFGHIJKLMNOPQRSTUVWXYZ"), "LATIN_SMALL" => Cycle("abcdefghijklmnopqrstuvwxyz"), "CIRCLED_LATIN_SMALL" when n <= 26 => char.ConvertFromUtf32((int)(0x24d0 + n - 1)),
            "HANGUL_SYLLABLE" => Cycle("가나다라마바사아자차카타파하"), "HANGUL_JAMO" => Cycle("ㄱㄴㄷㄹㅁㅂㅅㅇㅈㅊㅋㅌㅍㅎ"), "CIRCLED_HANGUL_SYLLABLE" => Cycle("㉮㉯㉰㉱㉲㉳㉴㉵㉶㉷㉸㉹㉺㉻"), "CIRCLED_HANGUL_JAMO" => Cycle("㉠㉡㉢㉣㉤㉥㉦㉧㉨㉩㉪㉫㉬㉭"), "HANJA_DIGIT" when n <= 10 => Cycle("一二三四五六七八九十"), _ => n.ToString(CultureInfo.InvariantCulture)
        };
    }
    private static string Roman(long n)
    {
        if (n > 3999) return n.ToString(CultureInfo.InvariantCulture); var output = new StringBuilder();
        foreach (var (value, glyph) in new[] { (1000, "M"), (900, "CM"), (500, "D"), (400, "CD"), (100, "C"), (90, "XC"), (50, "L"), (40, "XL"), (10, "X"), (9, "IX"), (5, "V"), (4, "IV"), (1, "I") }) while (n >= value) { output.Append(glyph); n -= value; } return output.ToString();
    }
    private static Border? ReadBorder(XElement? node)
    {
        var type = Attr(node, "type", "NONE"); if (type == "NONE") return null;
        var kind = type switch { "DASH" or "LONG_DASH" => "dashed", "DOT" or "CIRCLE" => "dotted", "DASH_DOT" => "dotDash", "DASH_DOT_DOT" => "dotDotDash", "DOUBLE_SLIM" => "double", "SLIM_THICK" => "thinThickSmallGap", "THICK_SLIM" => "thickThinSmallGap", "SLIM_THICK_SLIM" => "thinThickThinSmallGap", "WAVE" => "wave", "DOUBLE_WAVE" => "doubleWave", "THICK_3D" or "3D" => "threeDEmboss", "THICK_3D_REVERS" or "3D_REVERS" => "threeDEngrave", _ => "single" };
        var mm = double.TryParse(Regex.Match(Attr(node, "width", "0.1"), @"[\d.]+").Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var width) ? width : .1;
        var eighths = (int)Math.Clamp(Round(mm * 72 / 25.4 * 8), 2, 96); if (Compound(kind)) eighths = Math.Max(2, (int)Round(eighths / 3d)); return new(kind, eighths, Color(Attr(node, "color")) ?? "000000");
    }
    private static bool Compound(string kind) => kind is "double" or "thinThickSmallGap" or "thickThinSmallGap" or "thinThickThinSmallGap";
    private static string? Color(string value) { value = value.TrimStart('#'); return Regex.IsMatch(value, @"\A[0-9a-fA-F]{6}([0-9a-fA-F]{2})?\z") ? value[^6..].ToUpperInvariant() : null; }
    private static void AddFontsAndSettings(Context context, XElement document)
    {
        var fonts = new XElement(W + "fonts", new XAttribute(XNamespace.Xmlns + "w", W));
        foreach (var name in context.Fonts.Order(StringComparer.Ordinal))
        {
            var compact = Regex.Replace(name.Normalize(NormalizationForm.FormC), @"\s+", ""); var mono = Regex.IsMatch(compact, "^(돋움|굴림|바탕|궁서|새굴림)체$|^(dotum|gulim|batang|gungsuh)che$|코딩|coding|mono|consolas|courier", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
            var sans = Regex.IsMatch(compact, "고딕|돋움|굴림|헤드|그래픽|맑은|나눔스퀘어|프리텐다드|pretendard|gothic|dotum|gulim|malgun|sans|arial|calibri|tahoma|verdana|helvetica|segoe", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
            var korean = Regex.IsMatch(name, "[가-힣ㄱ-ㆎ]|batang|malgun|gulim|dotum|gungsuh", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
            fonts.Add(new XElement(W + "font", new XAttribute(W + "name", name), Value("panose1", mono ? "020B0609000101010101" : sans ? "020B0600000101010101" : "02030600000101010101"), Value("charset", korean ? "81" : "00"), Value("family", mono ? "modern" : sans ? "swiss" : "roman"), Value("pitch", mono ? "fixed" : "variable")));
        }
        context.Output.SetXml("word/fontTable.xml", new XDocument(fonts)); context.Output.AddRelationship("word/document.xml", "rIdHwpFonts", Rel + "fontTable", "fontTable.xml"); context.Output.AddContentType("word/fontTable.xml", WordMime + "fontTable+xml");
        var settings = new XElement(W + "settings", new XAttribute(XNamespace.Xmlns + "w", W), new XElement(W + "compat", new XElement(W + "balanceSingleByteDoubleByteWidth"), new XElement(W + "useFELayout")));
        context.Output.SetXml("word/settings.xml", new XDocument(settings)); context.Output.AddRelationship("word/document.xml", "rIdHwpSettings", Rel + "settings", "settings.xml"); context.Output.AddContentType("word/settings.xml", WordMime + "settings+xml");
        var styles = new XElement(W + "styles", new XAttribute(XNamespace.Xmlns + "w", W), new XElement(W + "docDefaults", new XElement(W + "rPrDefault", new XElement(W + "rPr", Value("sz", 20), Value("szCs", 20), new XElement(W + "lang", new XAttribute(W + "val", "ko-KR"), new XAttribute(W + "eastAsia", "ko-KR"))))));
        context.Output.SetXml("word/styles.xml", new XDocument(styles)); context.Output.AddRelationship("word/document.xml", "rIdHwpStyles", Rel + "styles", "styles.xml"); context.Output.AddContentType("word/styles.xml", WordMime + "styles+xml");
    }
    private static void OrderProperties(XElement root)
    {
        var orders = new Dictionary<string, string[]> {
            ["rPr"] = "rStyle rFonts b bCs i iCs caps smallCaps strike dstrike outline shadow emboss imprint noProof snapToGrid vanish webHidden color spacing w kern position sz szCs highlight u effect bdr shd fitText vertAlign rtl cs em lang eastAsianLayout specVanish oMath rPrChange".Split(' '),
            ["pPr"] = "pStyle keepNext keepLines pageBreakBefore framePr widowControl numPr suppressLineNumbers pBdr shd tabs suppressAutoHyphens kinsoku wordWrap overflowPunct topLinePunct autoSpaceDE autoSpaceDN bidi adjustRightInd snapToGrid spacing ind contextualSpacing mirrorIndents suppressOverlap jc textDirection textAlignment textboxTightWrap outlineLvl divId cnfStyle rPr sectPr pPrChange".Split(' '),
            ["sectPr"] = "headerReference footerReference footnotePr endnotePr type pgSz pgMar paperSrc pgBorders lnNumType pgNumType cols formProt vAlign noEndnote titlePg textDirection bidi rtlGutter docGrid printerSettings sectPrChange".Split(' ')
        };
        foreach (var properties in root.DescendantsAndSelf().Where(e => e.Name.Namespace == W && orders.ContainsKey(e.Name.LocalName)).ToArray()) { var order = orders[properties.Name.LocalName]; var children = properties.Elements().OrderBy(e => { var i = Array.IndexOf(order, e.Name.LocalName); return i < 0 ? order.Length : i; }).ToArray(); properties.RemoveNodes(); properties.Add(children); }
    }
}
