using System.Text;
using System.Text.Json;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Content;

namespace Nawa.Desktop.Smoke;

internal static class WordRenderingSmoke
{
    internal static void CheckArabicGeometry(byte[] bytes, string label, string output, Action<bool, string> check)
    {
        using var pdf = PdfDocument.Open(bytes);
        var letters = pdf.GetPages().SelectMany(page => page.Letters).ToArray();
        var arabic = letters.SkipWhile(letter => !HasArabic(letter))
            .TakeWhile(letter => HasArabic(letter) || string.IsNullOrWhiteSpace(letter.Value))
            .Where(HasArabic).ToArray();
        var edited = letters.FirstOrDefault(letter => letter.Value == "E");
        check(arabic.Sum(letter => letter.Value.EnumerateRunes().Count(IsArabic)) == "العربية".Length && edited is not null,
            label + " keeps the full Arabic word and adjacent English in the PDF");
        if (arabic.Length == 0 || edited is null) return;
        var arabicLeft = arabic.Min(letter => letter.BoundingBox.Left);
        var arabicRight = arabic.Max(letter => letter.BoundingBox.Right);
        check(arabicRight <= edited.BoundingBox.Left + .5 && arabicRight - arabicLeft > 5,
            label + " Arabic glyph bounds stay before adjacent English without overlapping it");
        File.WriteAllText(Path.Combine(output, label.Contains("independent", StringComparison.OrdinalIgnoreCase) ? "word-independent-geometry.json" : "word-native-geometry.json"),
            JsonSerializer.Serialize(new { arabicLeft, arabicRight, followingEnglishLeft = edited.BoundingBox.Left, visibleArabicGlyphs = arabic.Length }, new JsonSerializerOptions { WriteIndented = true }));
    }
    private static bool HasArabic(Letter letter) => letter.Value.EnumerateRunes().Any(IsArabic);
    private static bool IsArabic(Rune rune) => rune.Value is >= 0x0600 and <= 0x08ff or >= 0xfb50 and <= 0xfdff or >= 0xfe70 and <= 0xfeff;
}
