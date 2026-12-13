using System.Text;
using Nawa.Documents;
using Nawa.Licensing;
using Windows.Globalization;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;
using Windows.Storage.Streams;
using Result = Nawa.Documents.OcrResult;

namespace Nawa.Ocr.Windows;

internal sealed class OcrFailure(string code, string message) : Exception(message)
{
    public string Code { get; } = code;
}

/// <summary>The strongly typed Windows.Media.Ocr implementation. No scripting or alternate engine is used.</summary>
internal static class WindowsOcrEngine
{
    public static OcrAvailability Readiness()
    {
        var identity = WindowsPackageIdentity.Current();
        if (identity is null) return new(false, [], "Windows.Media.Ocr requires package identity. Install and launch the signed Nawa MSIX package.", "OCR_PACKAGE_IDENTITY_REQUIRED");
#if !DEBUG
        var authority = ApprovalAuthority.LoadEmbedded();
        var directory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Nawa", "Licensing", authority.AuthorityId);
        var approval = new OfflineApprovalService(authority, new WindowsDeviceIdentity(), directory).Status();
        if (!approval.Approved) return new(false, [], "This PC needs its existing signed Nawa approval. Open Nawa to export a device request and import the signed approval. " + approval.Message, "OCR_APPROVAL_REQUIRED", PackageIdentity: identity);
#endif
        var languages = OcrEngine.AvailableRecognizerLanguages.Select(language => new OcrLanguage(language.LanguageTag, language.DisplayName, language.NativeName)).OrderBy(language => language.Tag, StringComparer.OrdinalIgnoreCase).ToArray();
        return new(languages.Length > 0, languages.Select(language => language.Tag).ToArray(), languages.Length > 0 ? "Windows system OCR is ready. Only the recognition languages installed in Windows are offered." : "Windows has no installed OCR recognition languages. Add a supported language with Optical character recognition under Windows Settings > Time & language > Language & region, then refresh.", languages.Length > 0 ? "ready" : "OCR_LANGUAGES_MISSING", PackageIdentity: identity, MaxImageDimension: OcrEngine.MaxImageDimension, LanguageDetails: languages);
    }

    public static async Task<Result> RecognizeAsync(byte[] image, string? language, OcrAvailability readiness, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!readiness.Available) throw new OcrFailure(readiness.Code, readiness.Message);
        if (image.Length is < 1 or > OcrProtocol.MaximumImageBytes) throw new ArgumentException("OCR images must contain 1 byte to 64 MiB.");
        var selected = OcrProtocol.NormalizeLanguage(language);
        OcrEngine? engine;
        if (selected == "auto") engine = OcrEngine.TryCreateFromUserProfileLanguages();
        else
        {
            var installed = readiness.Languages.FirstOrDefault(tag => tag.Equals(selected, StringComparison.OrdinalIgnoreCase))
                ?? readiness.Languages.FirstOrDefault(tag => tag.StartsWith(selected + "-", StringComparison.OrdinalIgnoreCase));
            if (installed is null) throw new OcrFailure("OCR_LANGUAGE_MISSING", "The requested recognition language is not installed in Windows. Choose from the installed-language list or add that language's OCR capability in Windows Settings.");
            engine = OcrEngine.TryCreateFromLanguage(new Language(installed));
        }
        if (engine is null) throw new OcrFailure("OCR_LANGUAGE_MISSING", selected == "auto" ? "None of this Windows user's preferred languages has an installed OCR recognizer. Select an installed language explicitly." : "Windows could not create the selected OCR recognizer.");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken); timeout.CancelAfter(TimeSpan.FromSeconds(OcrProtocol.RecognitionTimeoutSeconds)); var token = timeout.Token;
        try
        {
            using var stream = new InMemoryRandomAccessStream();
            using (var writer = new DataWriter(stream)) { writer.WriteBytes(image); await writer.StoreAsync().AsTask(token).ConfigureAwait(false); writer.DetachStream(); }
            stream.Seek(0); var decoder = await BitmapDecoder.CreateAsync(stream).AsTask(token).ConfigureAwait(false);
            var width = checked((int)decoder.PixelWidth); var height = checked((int)decoder.PixelHeight); OcrProtocol.ValidateDimensions(width, height);
            var tiles = OcrGeometry.PlanTiles(width, height, readiness.MaxImageDimension); var words = new List<Nawa.Documents.OcrWord>(); var segments = new List<(double Y, double X, string Text)>(); var warnings = new List<string>(); var nextLine = 0; string? fullText = null;
            foreach (var tile in tiles)
            {
                token.ThrowIfCancellationRequested();
                var transform = new BitmapTransform { Bounds = new BitmapBounds { X = (uint)tile.X, Y = (uint)tile.Y, Width = (uint)tile.Width, Height = (uint)tile.Height } };
                using var bitmap = await decoder.GetSoftwareBitmapAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore, transform, ExifOrientationMode.IgnoreExifOrientation, ColorManagementMode.DoNotColorManage).AsTask(token).ConfigureAwait(false);
                var recognized = await engine.RecognizeAsync(bitmap).AsTask(token).ConfigureAwait(false);
                var dropped = false;
                foreach (var line in recognized.Lines)
                {
                    var kept = new List<Nawa.Documents.OcrWord>(); var lineId = nextLine++;
                    foreach (var word in line.Words)
                    {
                        var rectangle = word.BoundingRect;
                        var mapped = OcrGeometry.FromWindowsBounds(word.Text, rectangle.X, rectangle.Y, rectangle.Width, rectangle.Height, recognized.TextAngle, tile, width, height, lineId);
                        if (mapped is null) { dropped = true; continue; }
                        if (!tile.Owns(mapped)) continue;
                        kept.Add(mapped); words.Add(mapped);
                        if (words.Count > OcrProtocol.MaximumWords) throw new InvalidDataException("Windows OCR exceeded 100,000 recognized words.");
                    }
                    if (kept.Count > 0)
                    {
                        var lineText = kept.Count == line.Words.Count ? line.Text : string.Join(engine.RecognizerLanguage.LanguageTag.StartsWith("ja", StringComparison.OrdinalIgnoreCase) ? "" : " ", kept.Select(word => word.Text));
                        segments.Add((kept.Min(word => word.Y), kept.Min(word => word.X), lineText));
                    }
                }
                if (tiles.Count == 1 && !dropped) fullText = recognized.Text;
                if (dropped && !warnings.Contains("Some words at the image edge had incomplete geometry and were omitted from the searchable layer.")) warnings.Add("Some words at the image edge had incomplete geometry and were omitted from the searchable layer.");
            }
            if (tiles.Count > 1) warnings.Add("This image exceeded Windows' single-image OCR dimension limit and was recognized in overlapping tiles. Review reading order across tile boundaries.");
            var isRightToLeft = engine.RecognizerLanguage.LanguageTag.StartsWith("ar", StringComparison.OrdinalIgnoreCase) || engine.RecognizerLanguage.LanguageTag.StartsWith("he", StringComparison.OrdinalIgnoreCase);
            var text = fullText ?? string.Join(Environment.NewLine, segments.OrderBy(line => Math.Round(line.Y / 8)).ThenBy(line => isRightToLeft ? -line.X : line.X).Select(line => line.Text));
            if (text.Length > OcrProtocol.MaximumTextCharacters) throw new InvalidDataException("Windows OCR exceeded two million recognized characters.");
            token.ThrowIfCancellationRequested();
            var result = new Result(text, null, width, height, words, engine.RecognizerLanguage.LanguageTag, Warnings: warnings); OcrProtocol.ValidateResult(result); return result;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        { throw new OcrFailure("OCR_TIMEOUT", "Windows OCR did not finish within 45 seconds. Reduce the image dimensions and try again."); }
    }
}
