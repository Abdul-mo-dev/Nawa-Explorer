using System.Text;
using MiPdf;
using MiPdf.Images;
using MiPdf.Text;

namespace Nawa.Documents;

public sealed record PdfEmbeddedWord(string Text, PdfOcrBounds Bounds);
public sealed record PdfOcrPageAnalysis(int Page, PdfOcrBounds Crop, int Rotation, IReadOnlyList<PdfEmbeddedWord> NativeWords, IReadOnlyList<PdfOcrBounds> Images)
{
    public bool NeedsOcr => NativeWords.Count == 0 || Images.Count > 0;
    public string Mode => NativeWords.Count == 0 ? "scanned-page" : "mixed-page";
}
public sealed record PdfOcrSupplement(OcrResult Result, string Mode, int DuplicateWordsRemoved, int OutsideImageWordsRemoved);

/// <summary>Inspects real PDF content and keeps only OCR evidence not already represented by native text at the same place.</summary>
public static class PdfOcrExtraction
{
    public static PdfOcrBounds Bounds(PdfRectangle bounds) => new(bounds.Left, bounds.Bottom, bounds.Width, bounds.Height);
    internal static TextExtractionOptions TextOptions(bool visibleOnly = false) => new() { Timeout = TimeSpan.FromSeconds(5), MaxGlyphs = 100000, IncludeAnnotations = true, IncludeHiddenLayers = !visibleOnly, VisibleTextOnly = visibleOnly };

    public static PdfOcrPageAnalysis Analyze(byte[] bytes, int page)
    {
        using var document = PdfDocument.Open(bytes);
        if (page < 1 || page > document.PageCount) throw new ArgumentException("Choose an existing one-based PDF page.");
        return Analyze(document.GetPage(page), page);
    }
    internal static PdfOcrPageAnalysis Analyze(PdfPage page, int number)
    {
        var crop = Bounds(page.CropBox);
        var words = EmbeddedWords(page);
        var images = page.ExtractImages(new ImageExtractionOptions { Timeout = TimeSpan.FromSeconds(5), MaxImages = 2048 })
            .Where(image => image.Width > 1 && image.Height > 1)
            .Select(image => Bounds(image.Bounds))
            .Where(bounds => double.IsFinite(bounds.X + bounds.Y + bounds.Width + bounds.Height) && bounds.Width > 1 && bounds.Height > 1 && bounds.Intersection(crop) > 1).ToArray();
        return new(number, crop, page.Rotation, words, images);
    }
    internal static IReadOnlyList<PdfEmbeddedWord> EmbeddedWords(PdfPage page) => PdfTextExtractor.ExtractWords(page, TextOptions())
        .Where(word => !string.IsNullOrWhiteSpace(word.Text) && word.Bounds.Width > 0 && word.Bounds.Height > 0)
        .Select(word => new PdfEmbeddedWord(word.Text, Bounds(word.Bounds))).ToArray();

    public static async Task<PdfOcrSupplement> RecognizeAdditionalAsync(byte[] pdf, int page, string language = "auto", CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var analysis = await Task.Run(() => Analyze(pdf, page), cancellationToken).ConfigureAwait(false);
        var recognized = await PdfRendering.RecognizePageAsync(pdf, page, language, cancellationToken).ConfigureAwait(false);
        return AdditionalWords(analysis, recognized);
    }

    public static PdfOcrSupplement AdditionalWords(PdfOcrPageAnalysis analysis, OcrResult recognized)
    {
        OcrProtocol.ValidateResult(recognized); var duplicates = 0; var outside = 0; var kept = new List<OcrWord>();
        foreach (var word in recognized.Words)
        {
            var mapped = OcrGeometry.ToPdf(word, recognized.Width, recognized.Height, analysis.Crop.X, analysis.Crop.Y, analysis.Crop.Width, analysis.Crop.Height, analysis.Rotation);
            if (IsDuplicate(mapped, analysis.NativeWords)) { duplicates++; continue; }
            // On mixed pages, OCR supplements actual raster regions. It must not invent alternative readings of native vector text elsewhere.
            if (analysis.NativeWords.Count > 0 && analysis.Images.Count > 0)
            {
                var box = Bounds(mapped); if (!analysis.Images.Any(image => image.Intersection(box) >= box.Area * .35)) { outside++; continue; }
            }
            kept.Add(word);
        }
        var separator = recognized.Language.StartsWith("ja", StringComparison.OrdinalIgnoreCase) || recognized.Language.StartsWith("zh", StringComparison.OrdinalIgnoreCase) ? "" : " ";
        var text = duplicates == 0 && outside == 0 ? recognized.Text : string.Join("\n", kept.GroupBy(word => word.Line).Select(line => string.Join(separator, line.Select(word => word.Text))));
        var warnings = (recognized.Warnings ?? []).ToList();
        if (duplicates > 0) warnings.Add($"{duplicates} OCR words already represented by embedded text at the same location were omitted.");
        return new(recognized with { Text = text, Words = kept, Warnings = warnings }, analysis.Mode, duplicates, outside);
    }

    public static PdfOcrBounds Bounds(OcrPdfWord word)
    {
        var radians = word.Rotation * Math.PI / 180; var cosine = Math.Cos(radians); var sine = Math.Sin(radians);
        (double X, double Y)[] corners = [(word.X, word.Y), (word.X + word.Width * cosine, word.Y + word.Width * sine), (word.X - word.Height * sine, word.Y + word.Height * cosine), (word.X + word.Width * cosine - word.Height * sine, word.Y + word.Width * sine + word.Height * cosine)];
        var x = corners.Min(point => point.X); var y = corners.Min(point => point.Y);
        return new(x, y, corners.Max(point => point.X) - x, corners.Max(point => point.Y) - y);
    }
    public static bool IsDuplicate(OcrPdfWord word, IReadOnlyList<PdfEmbeddedWord> embedded)
    {
        var box = Bounds(word); if (box.Area <= 0) return false;
        var nearby = embedded.Where(native => native.Bounds.Intersection(box) > 0).ToArray(); if (nearby.Length == 0) return false;
        static string Normalized(string text) => string.Concat(text.Normalize(NormalizationForm.FormKC).EnumerateRunes().Where(Rune.IsLetterOrDigit).Select(rune => rune.ToString())).ToUpperInvariant();
        var text = Normalized(word.Text);
        foreach (var native in nearby)
        {
            var overlap = native.Bounds.Intersection(box);
            if (overlap >= Math.Min(box.Area, native.Bounds.Area) * .25 && text.Length > 0 && Normalized(native.Text) == text) return true;
        }
        // Font ink bounds and OCR ink bounds differ. Strong spatial coverage prevents a second, misspelled OCR paragraph over the original text.
        var coverage = nearby.Sum(native => native.Bounds.Intersection(box));
        if (coverage >= box.Area * .8) return true;
        var nativeText = Normalized(string.Concat(nearby.Select(native => native.Text)));
        return coverage >= box.Area * .4 && text.Length > 0 && nativeText.Length > 0 && (nativeText.Contains(text, StringComparison.Ordinal) || text == nativeText);
    }
}
