// C# adaptation of GenOffice ppt2pptx/text-style.ts (Apache-2.0).
using System.Text;
using System.Text.RegularExpressions;

namespace Nawa.Documents;

public static partial class NativePptImporter
{
    private sealed class Props : Dictionary<string, long>
    {
        public List<TabStop>? Tabs;
        public long Value(string key, long fallback = 0) => TryGetValue(key, out var value) ? value : fallback;
        public long? Optional(string key) => TryGetValue(key, out var value) ? value : null;
        public bool Flag(string key) => Value(key) != 0;
        public static Props Merge(params Props?[] layers)
        {
            var result = new Props(); foreach (var layer in layers) if (layer is not null) { foreach (var pair in layer) result[pair.Key] = pair.Value; if (layer.Tabs is not null) result.Tabs = layer.Tabs; } return result;
        }
    }
    private sealed record TabStop(int Position, int Type);
    private sealed record RunStyle(long Count, Props Properties);
    private sealed record Styles(List<RunStyle> Paragraphs, List<RunStyle> Chars);
    private sealed record LevelStyle(Props Paragraph, Props Chars);
    private sealed record Ruler(List<Props> Levels, List<TabStop> Tabs);
    private sealed record AutoNumber(int Scheme, int Start);
    private sealed record ResolvedRun(string Text, Props Props, string Color, string? Shadow, string? Font, string? EastAsiaFont, string? Field = null);
    private sealed class ResolvedParagraph
    {
        public Props Props = new(); public string? BulletFont, BulletColor; public List<TabStop>? Tabs; public AutoNumber? Number;
        public List<ResolvedRun> Runs = []; public long EndSize = 18;
    }
    private sealed record TextBody(int Kind, List<ResolvedParagraph> Paragraphs, uint[] Insets, string Anchor, bool Center, bool Wrap, bool AutoFit, string? Vertical);
    private sealed class Cursor(byte[] bytes)
    {
        public readonly byte[] Bytes = bytes; public int At; public bool Ok => At <= Bytes.Length;
        public uint UInt() { var value = At + 4L <= Bytes.Length ? U32(Bytes, At) : 0; At = Math.Min(Bytes.Length + 1, At + 4); return value; }
        public int UShort() { var value = At + 2L <= Bytes.Length ? U16(Bytes, At) : 0; At = Math.Min(Bytes.Length + 1, At + 2); return value; }
        public int Short() { var value = At + 2L <= Bytes.Length ? I16(Bytes, At) : 0; At = Math.Min(Bytes.Length + 1, At + 2); return value; }
        public void Skip(long count) { if (count < 0 || count > Bytes.Length - At) At = Bytes.Length + 1; else At += (int)count; }
    }
    private static List<TabStop> ReadTabs(Cursor c)
    {
        var count = Math.Min(c.UShort(), 4096); var tabs = new List<TabStop>();
        for (var i = 0; i < count && c.At + 4 <= c.Bytes.Length; i++) tabs.Add(new(c.Short(), c.UShort())); return tabs;
    }
    private static Props ParagraphProps(Cursor c)
    {
        var p = new Props(); var mask = c.UInt();
        if ((mask & 15) != 0)
        {
            var flags = c.UShort(); foreach (var (bit, key) in new[] { (1u, "bullet"), (2u, "bulletHasFont"), (4u, "bulletHasColor"), (8u, "bulletHasSize") }) if ((mask & bit) != 0) p[key] = (flags & bit) != 0 ? 1 : 0;
        }
        if ((mask & 0x80) != 0) p["bulletChar"] = c.UShort(); if ((mask & 0x10) != 0) p["bulletFont"] = c.UShort();
        if ((mask & 0x40) != 0) p["bulletSize"] = c.Short(); if ((mask & 0x20) != 0) p["bulletColor"] = c.UInt();
        if ((mask & 0x800) != 0) p["align"] = c.UShort(); if ((mask & 0x1000) != 0) p["lineSpacing"] = c.Short();
        if ((mask & 0x2000) != 0) p["spaceBefore"] = c.Short(); if ((mask & 0x4000) != 0) p["spaceAfter"] = c.Short();
        if ((mask & 0x100) != 0) p["leftMargin"] = c.Short(); if ((mask & 0x400) != 0) p["indent"] = c.Short();
        if ((mask & 0x8000) != 0) c.UShort(); if ((mask & 0x100000) != 0) p.Tabs = ReadTabs(c);
        if ((mask & 0x10000) != 0) c.UShort(); if ((mask & 0xe0000) != 0) c.UShort();
        if ((mask & 0x200000) != 0) p["direction"] = c.UShort(); return p;
    }
    private static Props CharacterProps(Cursor c)
    {
        var p = new Props(); var mask = c.UInt();
        if ((mask & 0x3eb7) != 0)
        {
            var flags = c.UShort(); foreach (var (bit, key) in new[] { (1u, "bold"), (2u, "italic"), (4u, "underline"), (16u, "shadow") }) if ((mask & bit) != 0) p[key] = (flags & bit) != 0 ? 1 : 0;
        }
        if ((mask & 0x10000) != 0) p["font"] = c.UShort(); if ((mask & 0x200000) != 0) p["eaFont"] = c.UShort();
        if ((mask & 0x400000) != 0) c.UShort(); if ((mask & 0x800000) != 0) c.UShort();
        if ((mask & 0x20000) != 0) p["size"] = c.UShort(); if ((mask & 0x40000) != 0) p["color"] = c.UInt();
        if ((mask & 0x80000) != 0) p["position"] = c.Short(); return p;
    }
    private static Styles ReadStyles(byte[] bytes, int length)
    {
        var c = new Cursor(bytes); var paragraphs = new List<RunStyle>(); var chars = new List<RunStyle>(); long covered = 0;
        while (covered < length + 1L && c.At + 10 <= bytes.Length)
        {
            var count = c.UInt(); var level = c.UShort(); var p = ParagraphProps(c); p["level"] = Math.Min(level, 4);
            if (!c.Ok) break; paragraphs.Add(new(count, p)); covered += count; if (count == 0) break;
        }
        covered = 0; while (covered < length + 1L && c.At + 8 <= bytes.Length)
        {
            var count = c.UInt(); var p = CharacterProps(c); if (!c.Ok) break; chars.Add(new(count, p)); covered += count; if (count == 0) break;
        }
        return new(paragraphs, chars);
    }
    private static List<AutoNumber?> ReadAutoNumbers(byte[] bytes)
    {
        var c = new Cursor(bytes); var result = new List<AutoNumber?>();
        while (c.At + 12 <= bytes.Length && result.Count < 100000)
        {
            var mask = c.UInt(); if ((mask & 0x800000) != 0) c.UShort(); int? enabled = (mask & 0x2000000) != 0 ? c.UShort() : null;
            var scheme = (mask & 0x1000000) != 0 ? new AutoNumber(c.UShort(), c.UShort()) : null;
            result.Add((enabled is null ? scheme is not null : enabled != 0) ? scheme ?? new AutoNumber(3, 1) : null);
            mask = c.UInt(); if ((mask & 0x100000) != 0) c.UInt(); mask = c.UInt();
            if ((mask & 1) != 0) c.UShort(); if ((mask & 2) != 0) c.UShort(); if ((mask & 4) != 0) c.UShort(); if ((mask & 0x40) != 0) c.UShort();
            if ((mask & 0x20) != 0) c.UInt(); if ((mask & 0x200) != 0) { var count = c.UInt(); c.Skip(4L + 4L * count); }
        }
        return result;
    }
    private static Ruler ReadRuler(byte[] bytes)
    {
        var c = new Cursor(bytes); var mask = c.UInt(); if ((mask & 2) != 0) c.UShort(); if ((mask & 1) != 0) c.UShort();
        var tabs = (mask & 4) != 0 ? ReadTabs(c) : []; var levels = new List<Props>();
        for (var i = 0; i < 5; i++) { var p = new Props(); if ((mask & (8u << i)) != 0) p["leftMargin"] = c.Short(); if ((mask & (0x100u << i)) != 0) p["indent"] = c.Short(); levels.Add(p); } return new(levels, tabs);
    }
    private static List<LevelStyle> ReadMasterStyle(byte[] bytes, int instance)
    {
        var c = new Cursor(bytes); var count = Math.Min(c.UShort(), 5); var result = new List<LevelStyle>();
        for (var level = 0; level < count && c.At < bytes.Length; level++)
        {
            if (instance >= 5) c.UShort(); var p = ParagraphProps(c); var ch = CharacterProps(c); if (!c.Ok) break;
            var previous = result.LastOrDefault(); p = Props.Merge(previous?.Paragraph, p); p["level"] = level;
            result.Add(new(p, Props.Merge(previous?.Chars, ch)));
        }
        return result;
    }
    private static List<LevelStyle> LayerLevels(List<LevelStyle> basis, List<LevelStyle>? over)
    {
        if (over is not { Count: > 0 }) return basis; var result = new List<LevelStyle>();
        for (var i = 0; i < Math.Max(basis.Count, over.Count); i++)
        {
            var below = basis.Count == 0 ? null : basis[Math.Min(i, basis.Count - 1)]; var above = over[Math.Min(i, over.Count - 1)];
            var p = Props.Merge(below?.Paragraph, above.Paragraph); p["level"] = i; result.Add(new(p, Props.Merge(below?.Chars, above.Chars)));
        }
        return result;
    }
    private static (List<LevelStyle> Levels, List<LevelStyle> Base) LevelsFor(ShapeContext ctx, int kind)
    {
        List<LevelStyle>? Get(int index) => ctx.Master?.Styles.GetValueOrDefault(index) ?? ctx.Doc.Styles.GetValueOrDefault(index);
        var basis = ctx.Doc.Styles.GetValueOrDefault(4) ?? ctx.Master?.Styles.GetValueOrDefault(4) ?? [];
        if (kind == 4 && !ctx.IsMaster) return (basis, basis);
        var index = kind switch { 0 or 6 => 0, 1 or 5 or 7 or 8 => 1, 2 => 2, _ => 4 };
        var levels = Get(index) ?? []; return (kind is >= 5 and <= 8 ? LayerLevels(levels, Get(kind)) : levels, basis);
    }
    private static List<ResolvedParagraph> ResolveText(ShapeContext ctx, int kind, string raw, Styles? styles, Ruler? ruler, List<AutoNumber?>? numbers)
    {
        var (levels, basis) = LevelsFor(ctx, kind); var paragraphs = Regex.Split(raw, "\\r\\n|\\r|\\n").ToList(); if (paragraphs.Count > 1 && paragraphs[^1].Length == 0) paragraphs.RemoveAt(paragraphs.Count - 1);
        if (paragraphs.Count > 100000) throw Limit("One legacy text shape has too many paragraphs.");
        var result = new List<ResolvedParagraph>(); var pi = 0; var ci = 0; long paraLeft = styles?.Paragraphs.FirstOrDefault()?.Count ?? long.MaxValue; long charLeft = styles?.Chars.FirstOrDefault()?.Count ?? long.MaxValue;
        string? Font(long? index) => index is >= 0 && index < ctx.Doc.Fonts.Count ? ctx.Doc.Fonts[(int)index.Value] : null;
        foreach (var text in paragraphs)
        {
            ctx.Doc.Step(); var prun = styles is not null && pi < styles.Paragraphs.Count ? styles.Paragraphs[pi] : null;
            var level = (int)Math.Clamp(prun?.Properties.Value("level") ?? 0, 0, 4); var ls = levels.ElementAtOrDefault(level) ?? levels.FirstOrDefault(); var bs = basis.ElementAtOrDefault(level) ?? basis.FirstOrDefault();
            var p = Props.Merge(bs?.Paragraph, ls?.Paragraph, ruler?.Levels.ElementAtOrDefault(level), prun?.Properties); p["level"] = level;
            var paragraph = new ResolvedParagraph
            {
                Props = p, BulletFont = p.Value("bulletHasFont", 1) != 0 ? Font(p.Optional("bulletFont")) : null,
                BulletColor = p.Value("bulletHasColor", 1) != 0 && p.Optional("bulletColor") is { } bc ? IndexedColor((uint)bc, ctx.Scheme) : null,
                Tabs = p.Tabs is { Count: > 0 } ? p.Tabs : ruler?.Tabs, Number = numbers?.ElementAtOrDefault(pi)
            };
            var consumed = 0; var length = text.Length + 1;
            while (consumed < length)
            {
                var crun = styles is not null && ci < styles.Chars.Count ? styles.Chars[ci] : null;
                if (charLeft <= 0) { ci++; charLeft = styles?.Chars.ElementAtOrDefault(ci)?.Count ?? long.MaxValue; continue; }
                var take = (int)Math.Min(charLeft, length - consumed); var end = Math.Min(text.Length, consumed + take); var slice = consumed < text.Length ? text[consumed..end] : "";
                var c = Props.Merge(bs?.Chars, ls?.Chars, crun?.Properties); if (c.Value("size") <= 0) c["size"] = 18;
                if (consumed + take >= length) paragraph.EndSize = c.Value("size", 18);
                if (slice.Length > 0) paragraph.Runs.Add(new(slice, c, c.Optional("color") is { } co ? IndexedColor((uint)co, ctx.Scheme) ?? ctx.Scheme[1] : ctx.Scheme[1], c.Flag("shadow") ? ctx.Scheme[2] : null, Font(c.Optional("font")), Font(c.Optional("eaFont"))));
                consumed += take; charLeft -= take;
                if (charLeft <= 0) { ci++; charLeft = styles?.Chars.ElementAtOrDefault(ci)?.Count ?? long.MaxValue; }
            }
            paraLeft -= length; while (paraLeft <= 0 && styles is not null && pi < styles.Paragraphs.Count) { pi++; paraLeft += styles.Paragraphs.ElementAtOrDefault(pi)?.Count ?? long.MaxValue; }
            result.Add(paragraph);
        }
        return result;
    }
    private static void MarkFields(List<ResolvedParagraph> paragraphs, List<TextField> fields)
    {
        if (fields.Count == 0) return; var offset = 0;
        foreach (var paragraph in paragraphs)
        {
            var runs = new List<ResolvedRun>();
            foreach (var run in paragraph.Runs)
            {
                var start = offset; var end = start + run.Text.Length; var cursor = start;
                foreach (var hit in fields.Where(field => field.Position >= start && field.Position < end).DistinctBy(field => field.Position).OrderBy(field => field.Position))
                {
                    if (hit.Position > cursor) runs.Add(run with { Text = run.Text[(cursor - start)..(hit.Position - start)] });
                    runs.Add(run with { Text = run.Text.Substring(hit.Position - start, 1), Field = hit.Type }); cursor = hit.Position + 1;
                }
                if (cursor < end) runs.Add(run with { Text = run.Text[(cursor - start)..] }); offset = end;
            }
            paragraph.Runs = runs; offset++;
        }
    }
    private static readonly string[] AutoNumberSchemes = ["alphaLcPeriod", "alphaUcPeriod", "arabicParenR", "arabicPeriod", "romanLcParenBoth", "romanLcParenR", "romanLcPeriod", "romanUcPeriod", "alphaLcParenBoth", "alphaLcParenR", "alphaUcParenBoth", "alphaUcParenR", "arabicParenBoth", "arabicPlain", "romanUcParenBoth", "romanUcParenR", "ea1ChsPlain", "ea1ChsPeriod", "circleNumDbPlain", "circleNumWdWhitePlain", "circleNumWdBlackPlain", "ea1ChtPlain", "ea1ChtPeriod", "arabic1Minus", "arabic2Minus", "hebrew2Minus", "ea1JpnKorPlain", "ea1JpnKorPeriod", "arabicDbPlain", "arabicDbPeriod", "thaiAlphaPeriod", "thaiAlphaParenR", "thaiAlphaParenBoth", "thaiNumPeriod", "thaiNumParenR", "thaiNumParenBoth", "hindiAlphaPeriod", "hindiNumPeriod", "hindiAlpha1Period", "hindiNumParenR"];
}
