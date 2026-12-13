using System.Collections.Concurrent;
using System.Text;
using ProEdit.Controls.Skia;
using ProEdit.Documents;
using ProEdit.Rendering.Skia;
using SkiaSharp;

namespace Nawa.Documents;

/// <summary>
/// Keeps source font names intact while resolving missing or non-drawable system faces to
/// bundled OFL fonts. A successful font match is insufficient: some platform fallbacks
/// expose character mappings but no outlines, producing silently empty PDF text.
/// </summary>
public static class NativeDocumentFonts
{
    // These immutable faces are process-lifetime resources. Consumers must not dispose them.
    private static readonly ConcurrentDictionary<string, Lazy<SKTypeface>> Bundled = new(StringComparer.Ordinal);
    public static void Apply(ProEditDocumentHost host)
    {
        var primary = host.Renderer.TypefaceResolver ?? new SkiaDocumentFontResolver(host.Document.Fonts);
        if (primary is ReliableResolver) return;
        var resolver = new ReliableResolver(primary);
        host.TextMeasurer.TypefaceResolver = resolver;
        host.Renderer.TypefaceResolver = resolver;
        host.EditorSession.RefreshLayout();
    }
    // Slide paragraph layout uses the same outline-checked and bundled fallback rules
    // without creating an editor session. The caller owns the primary resolver.
    internal static ISkiaTypefaceFallbackResolver CreateResolver(ISkiaTypefaceResolver primary)
        => primary is ReliableResolver reliable ? reliable : new ReliableResolver(primary);
    private static SKTypeface Face(string name) => Bundled.GetOrAdd(name, static key => new(() =>
    {
        using var stream = typeof(NativeDocumentFonts).Assembly.GetManifestResourceStream("Nawa.Documents.Fonts." + key)
            ?? throw new InvalidOperationException("A bundled document font is missing: " + key);
        return SKTypeface.FromStream(stream) ?? throw new InvalidDataException("A bundled document font is invalid: " + key);
    }, LazyThreadSafetyMode.ExecutionAndPublication)).Value;
    private static SKTypeface Fallback(TextStyle style, Rune rune)
    {
        if (rune.Value is >= 0x0600 and <= 0x08ff or >= 0xfb50 and <= 0xfdff or >= 0xfe70 and <= 0xfeff)
            return Face(style.FontWeight == DocFontWeight.Bold ? "NotoNaskhArabic-Bold.ttf" : "NotoNaskhArabic-Regular.ttf");
        if (rune.Value is >= 0x2e80 and <= 0x9fff or >= 0xf900 and <= 0xfaff or >= 0xff00 and <= 0xffef or >= 0x20000 and <= 0x3134f)
            return Face("NotoSansCJK-Regular.ttc");
        return Face("NotoSans-" + (style.FontWeight == DocFontWeight.Bold ? style.FontStyle == DocFontStyle.Italic ? "BoldItalic" : "Bold" : style.FontStyle == DocFontStyle.Italic ? "Italic" : "Regular") + ".ttf");
    }
    private sealed class ReliableResolver(ISkiaTypefaceResolver primary) : ISkiaTypefaceFallbackResolver
    {
        private readonly Dictionary<(SKTypeface Face, int Rune), bool> usable = [];
        public SKTypeface ResolveTypeface(TextStyle style)
        {
            var candidate = primary.ResolveTypeface(style);
            return HasOutline(candidate, new Rune('A')) ? candidate : Fallback(style, new Rune('A'));
        }
        public SKTypeface? ResolveFallbackTypeface(TextStyle style, ReadOnlySpan<char> text)
        {
            if (text.IsEmpty || Rune.DecodeFromUtf16(text, out var rune, out _) != System.Buffers.OperationStatus.Done) return null;
            var candidate = (primary as ISkiaTypefaceFallbackResolver)?.ResolveFallbackTypeface(style, text);
            if (candidate is not null && HasOutline(candidate, rune)) return candidate;
            var fallback = Fallback(style, rune);
            return fallback.ContainsGlyphs(text.ToString()) ? fallback : candidate;
        }
        private bool HasOutline(SKTypeface typeface, Rune rune)
        {
            if (Rune.IsWhiteSpace(rune) || Rune.GetUnicodeCategory(rune) == System.Globalization.UnicodeCategory.Format) return true;
            var key = (typeface, rune.Value); if (usable.TryGetValue(key, out var cached)) return cached;
            using var font = new SKFont(typeface, 16);
            var glyphs = font.GetGlyphs(rune.ToString());
            using var path = glyphs.Length > 0 && glyphs[0] != 0 ? font.GetGlyphPath(glyphs[0]) : null;
            return usable[key] = path is not null && !path.IsEmpty;
        }
    }
}
