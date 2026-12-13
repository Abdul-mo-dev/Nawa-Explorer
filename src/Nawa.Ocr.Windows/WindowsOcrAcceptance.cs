using System.Reflection;
using System.Text;
using System.Text.Json;
using Nawa.Documents;

namespace Nawa.Ocr.Windows;

/// <summary>Invokes the actual installed Windows OCR engine. Results are never inferred from mocks.</summary>
internal static class WindowsOcrAcceptance
{
    public static async Task<JsonElement> RunAsync(OcrAvailability readiness, CancellationToken cancellationToken)
    {
        var started = DateTimeOffset.UtcNow; var checks = new List<object>(); var failed = !readiness.Available;
        checks.Add(new { id = "packaged-windows-readiness", status = readiness.Available ? "passed" : "blocked", code = readiness.Code, message = readiness.Message, packageIdentity = readiness.PackageIdentity });
        if (readiness.Available)
        {
            foreach (var sample in new[] { (Tag: "en", File: "en.png", Expected: "NAWA123", Required: true), (Tag: "ja", File: "ja.png", Expected: "日本語123", Required: false), (Tag: "ar", File: "ar.png", Expected: "العربية123", Required: false) })
            {
                var installed = readiness.Languages.FirstOrDefault(tag => tag.Equals(sample.Tag, StringComparison.OrdinalIgnoreCase) || tag.StartsWith(sample.Tag + "-", StringComparison.OrdinalIgnoreCase));
                if (installed is null)
                {
                    checks.Add(new { id = "recognize-" + sample.Tag, status = sample.Required ? "blocked" : "unavailable", language = sample.Tag, message = "This recognition language is not installed or is not supported by this Windows installation. No alternate OCR engine was used." }); failed |= sample.Required; continue;
                }
                try
                {
                    var result = await WindowsOcrEngine.RecognizeAsync(ReadFixture(sample.File), installed, readiness, cancellationToken).ConfigureAwait(false);
                    OcrProtocol.ValidateResult(result);
                    var normalized = string.Concat(result.Text.Normalize(NormalizationForm.FormKC).Where(character => !char.IsWhiteSpace(character)));
                    var passed = normalized.Contains(sample.Expected, StringComparison.OrdinalIgnoreCase) && result.Words.Count > 0 && result.Confidence is null;
                    checks.Add(new { id = "recognize-" + sample.Tag, status = passed ? "passed" : "failed", language = result.Language, text = result.Text, width = result.Width, height = result.Height, wordCount = result.Words.Count, words = result.Words, provider = result.Provider }); failed |= !passed;
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception error) { failed = true; checks.Add(new { id = "recognize-" + sample.Tag, status = "failed", message = error.Message }); }
            }
            using var cancelled = new CancellationTokenSource(); cancelled.Cancel();
            try { await WindowsOcrEngine.RecognizeAsync(ReadFixture("en.png"), "auto", readiness, cancelled.Token).ConfigureAwait(false); checks.Add(new { id = "cancellation-before-recognition", status = "failed" }); failed = true; }
            catch (OperationCanceledException) { checks.Add(new { id = "cancellation-before-recognition", status = "passed" }); }
        }
        return JsonSerializer.SerializeToElement(new { schema = "nawa.windows-ocr.acceptance.v1", status = failed ? "failed" : "passed", startedAtUtc = started, completedAtUtc = DateTimeOffset.UtcNow, platform = Environment.OSVersion.VersionString, packageIdentity = readiness.PackageIdentity, installedLanguages = readiness.Languages, maxImageDimension = readiness.MaxImageDimension, checks }, OcrProtocol.Json);
    }

    private static byte[] ReadFixture(string name)
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("Nawa.Ocr.Windows.Acceptance." + name) ?? throw new FileNotFoundException("The packaged OCR acceptance fixture is missing: " + name);
        using var output = new MemoryStream(); stream.CopyTo(output); return output.ToArray();
    }
}
