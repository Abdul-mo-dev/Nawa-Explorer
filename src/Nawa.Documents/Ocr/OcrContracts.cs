using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace Nawa.Documents;

/// <summary>A point in the unrotated, original image's pixel coordinate system.</summary>
public sealed record OcrPoint(double X, double Y);
/// <summary>Unrotated PDF user-space bounds, in points from the bottom-left.</summary>
public sealed record PdfOcrBounds(double X, double Y, double Width, double Height)
{
    public double Right => X + Width;
    public double Top => Y + Height;
    public double Area => Width * Height;
    public double Intersection(PdfOcrBounds other) => Math.Max(0, Math.Min(Right, other.Right) - Math.Max(X, other.X)) * Math.Max(0, Math.Min(Top, other.Top) - Math.Max(Y, other.Y));
}
/// <summary>Word bounds and clockwise-oriented corners in original image pixels. Windows does not expose confidence.</summary>
public sealed record OcrWord(string Text, double X, double Y, double Width, double Height, double? Confidence = null, IReadOnlyList<OcrPoint>? Corners = null, int Line = 0);
/// <summary>Recognized text and original-image geometry, with the actual OS recognizer language.</summary>
public sealed record OcrResult(string Text, double? Confidence, int Width, int Height, IReadOnlyList<OcrWord> Words, string Language, string Provider = "windows-media-ocr", IReadOnlyList<string>? Warnings = null);
public sealed record OcrLanguage(string Tag, string DisplayName, string NativeName);
public sealed record OcrAvailability(bool Available, string[] Languages, string Message, string Code = "ready", string Provider = "windows-media-ocr", string? PackageIdentity = null, uint MaxImageDimension = 0, IReadOnlyList<OcrLanguage>? LanguageDetails = null);

/// <summary>Bounded, versioned protocol shared with the strongly typed Windows OCR helper.</summary>
public static class OcrProtocol
{
    public const int Version = 1;
    public const int MaximumImageBytes = 64 * 1024 * 1024;
    public const long MaximumPixels = 40_000_000;
    public const int MaximumSide = 12000;
    public const int MaximumWords = 100000;
    public const int MaximumTextCharacters = 2_000_000;
    public const int MaximumRequestCharacters = 90_000_000;
    public const int MaximumResponseCharacters = 24_000_000;
    public const int RecognitionTimeoutSeconds = 45;
    public static JsonSerializerOptions Json { get; } = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase, PropertyNameCaseInsensitive = false,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow, MaxDepth = 16
    };

    public static string NormalizeLanguage(string? language)
    {
        language = string.IsNullOrWhiteSpace(language) ? "auto" : language.Trim();
        if (language.Contains('+', StringComparison.Ordinal))
            throw new ArgumentException("Windows system OCR uses one installed recognition language per request. Choose a language from the installed list; combined Tesseract identifiers are not supported.");
        language = language.ToLowerInvariant() switch { "eng" => "en", "jpn" => "ja", "ara" => "ar", _ => language };
        if (language != "auto" && !Regex.IsMatch(language, "^[A-Za-z]{2,3}(?:-[A-Za-z0-9]{2,8}){0,3}$", RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100)))
            throw new ArgumentException("Choose auto or an installed Windows BCP47 language tag, such as en-US or ja.");
        return language;
    }

    public static void ValidateDimensions(int width, int height)
    {
        if (width < 1 || height < 1 || width > MaximumSide || height > MaximumSide || (long)width * height > MaximumPixels)
            throw new InvalidDataException("OCR images must be within 40 million pixels and 12,000 pixels per side. Large supported images are tiled to the Windows engine's reported limit.");
    }

    public static void ValidateResult(OcrResult result)
    {
        ValidateDimensions(result.Width, result.Height);
        if (result.Provider != "windows-media-ocr" || result.Confidence is not null || result.Text.Length > MaximumTextCharacters || result.Words.Count > MaximumWords)
            throw new InvalidDataException("The Windows OCR helper returned invalid output metadata or exceeded its output budget.");
        _ = NormalizeLanguage(result.Language);
        foreach (var word in result.Words)
        {
            if (string.IsNullOrWhiteSpace(word.Text) || word.Text.Length > 2000 || word.Confidence is not null || word.Line < 0
                || !double.IsFinite(word.X + word.Y + word.Width + word.Height) || word.Width <= 0 || word.Height <= 0
                || word.X < -.01 || word.Y < -.01 || word.X + word.Width > result.Width + .01 || word.Y + word.Height > result.Height + .01
                || word.Corners is not { Count: 4 } corners || corners.Any(point => !double.IsFinite(point.X + point.Y) || point.X < -.01 || point.Y < -.01 || point.X > result.Width + .01 || point.Y > result.Height + .01))
                throw new InvalidDataException("The Windows OCR helper returned word geometry outside the original image.");
        }
    }

    public static async Task<string> ReadBoundedAsync(TextReader reader, int limit, CancellationToken cancellationToken)
    {
        var output = new StringBuilder(); var buffer = new char[8192]; int count;
        while ((count = await reader.ReadAsync(buffer.AsMemory(), cancellationToken)) != 0)
        {
            if (output.Length + count > limit) throw new InvalidDataException("OCR protocol output exceeded its bounded size.");
            output.Append(buffer, 0, count);
        }
        return output.ToString();
    }

    public sealed record Request(int Protocol, string Operation, string? Language = null, string? ImageBase64 = null);
    public sealed record Response(int Protocol, string Status, string? Code = null, string? Message = null, OcrAvailability? Readiness = null, OcrResult? Result = null, JsonElement? Acceptance = null);
}
