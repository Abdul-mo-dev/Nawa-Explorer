using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using SkiaSharp;

namespace Nawa.Documents;

/// <summary>Windows system OCR through a packaged, strongly typed .NET helper. There is no Tesseract fallback.</summary>
public static class NativeOcr
{
    private static readonly SemaphoreSlim Gate = new(1, 1);

    /// <summary>Compatibility entry point for non-UI callers. UI callers should await AvailabilityAsync.</summary>
    public static OcrAvailability Availability() => AvailabilityAsync().GetAwaiter().GetResult();

    public static async Task<OcrAvailability> AvailabilityAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 19041))
            return new(false, [], "Windows system OCR requires Windows 10 version 2004 or later. This platform has no configured OCR provider; embedded document text remains available.", "OCR_PLATFORM_UNSUPPORTED");
        try
        {
            var identity = WindowsPackageIdentity.Current();
            if (identity is null) return new(false, [], "Windows system OCR requires package identity. Install and launch the signed Nawa MSIX package. The portable application can read embedded text, but cannot use this Windows API.", "OCR_PACKAGE_IDENTITY_REQUIRED");
            var helper = ResolveHelper();
            if (helper is null) return new(false, [], "The Windows OCR helper is missing from this installation. Repair or reinstall the complete Nawa package.", "OCR_HELPER_MISSING", PackageIdentity: identity);
            var response = await InvokeAsync(helper, new(OcrProtocol.Version, "status"), TimeSpan.FromSeconds(15), cancellationToken).ConfigureAwait(false);
            if (response.Readiness is not { } ready) throw new InvalidDataException("The Windows OCR helper did not return readiness details.");
            if (!string.Equals(ready.PackageIdentity, identity, StringComparison.Ordinal)) return new(false, [], "The OCR helper did not run under this Nawa package identity. Repair the signed package before using OCR.", "OCR_PACKAGE_IDENTITY_MISMATCH", PackageIdentity: identity);
            return ready;
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception error) when (error is IOException or Win32Exception or InvalidOperationException or JsonException or DocumentOperationException)
        { return new(false, [], error.Message, error is DocumentOperationException document ? document.Code : "OCR_HELPER_UNAVAILABLE"); }
    }

    public static async Task<OcrResult> RecognizeImageAsync(byte[] encodedImage, string language = "auto", CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(encodedImage);
        if (encodedImage.Length is < 1 or > OcrProtocol.MaximumImageBytes) throw new ArgumentException("OCR images must contain 1 byte to 64 MiB.");
        language = OcrProtocol.NormalizeLanguage(language);
        var availability = await AvailabilityAsync(cancellationToken).ConfigureAwait(false);
        if (!availability.Available) throw new DocumentOperationException(availability.Code, availability.Message);
        await Gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            // The native decoder used by Nawa's image surface normalizes formats to actual opaque pixels.
            // Windows.Media.Ocr performs every recognition operation; no external OCR engine is used.
            var normalized = await Task.Run(() => NormalizeImage(encodedImage, cancellationToken), cancellationToken).ConfigureAwait(false);
            var helper = ResolveHelper() ?? throw new DocumentOperationException("OCR_HELPER_MISSING", "The Windows OCR helper is missing.");
            var response = await InvokeAsync(helper, new(OcrProtocol.Version, "recognize", language, Convert.ToBase64String(normalized)), TimeSpan.FromSeconds(OcrProtocol.RecognitionTimeoutSeconds + 10), cancellationToken).ConfigureAwait(false);
            if (response.Readiness?.PackageIdentity != availability.PackageIdentity) throw new DocumentOperationException("OCR_PACKAGE_IDENTITY_MISMATCH", "The OCR helper's package identity changed during recognition.");
            var result = response.Result ?? throw new InvalidDataException("The Windows OCR helper returned no recognized result.");
            OcrProtocol.ValidateResult(result); return result;
        }
        finally { Gate.Release(); }
    }

    private static byte[] NormalizeImage(byte[] encodedImage, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var data = SKData.CreateCopy(encodedImage); using var codec = SKCodec.Create(data) ?? throw new InvalidDataException("The OCR image could not be decoded.");
        OcrProtocol.ValidateDimensions(codec.Info.Width, codec.Info.Height);
        using var bitmap = SKBitmap.Decode(codec) ?? throw new InvalidDataException("The OCR image pixels could not be decoded.");
        cancellationToken.ThrowIfCancellationRequested();
        using var opaque = new SKBitmap(new SKImageInfo(bitmap.Width, bitmap.Height, SKColorType.Bgra8888, SKAlphaType.Opaque));
        using (var canvas = new SKCanvas(opaque)) { canvas.Clear(SKColors.White); canvas.DrawBitmap(bitmap, 0, 0); }
        using var image = SKImage.FromBitmap(opaque); using var png = image.Encode(SKEncodedImageFormat.Png, 100);
        if (png.Size > OcrProtocol.MaximumImageBytes) throw new InvalidDataException("The decoded OCR image exceeds the 64 MiB transfer limit. Reduce its dimensions.");
        cancellationToken.ThrowIfCancellationRequested(); return png.ToArray();
    }

    // No PATH search, environment override, or user-selected executable. CLI may share the installed root helper.
    private static string? ResolveHelper()
    {
        var application = Path.GetFullPath(AppContext.BaseDirectory); var local = Path.Combine(application, "ocr", "nawa-ocr.exe");
        if (File.Exists(local)) return local;
        if (string.Equals(new DirectoryInfo(application).Name, "cli", StringComparison.OrdinalIgnoreCase))
        {
            var root = Directory.GetParent(application.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
            if (root is not null) { var shared = Path.Combine(root.FullName, "ocr", "nawa-ocr.exe"); if (File.Exists(shared)) return shared; }
        }
        return null;
    }

    private static async Task<OcrProtocol.Response> InvokeAsync(string helper, OcrProtocol.Request request, TimeSpan timeout, CancellationToken cancellationToken)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken); deadline.CancelAfter(timeout);
        using var process = new Process { StartInfo = new(helper) { UseShellExecute = false, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true, StandardInputEncoding = new UTF8Encoding(false), StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8, WorkingDirectory = Path.GetDirectoryName(helper)! } };
        process.StartInfo.ArgumentList.Add("--stdio");
        try
        {
            if (!process.Start()) throw new IOException("Could not start the packaged Windows OCR helper.");
            using var registration = deadline.Token.Register(() => { try { if (!process.HasExited) process.Kill(entireProcessTree: true); } catch (Exception error) when (error is InvalidOperationException or Win32Exception) { } });
            var output = OcrProtocol.ReadBoundedAsync(process.StandardOutput, OcrProtocol.MaximumResponseCharacters, deadline.Token);
            var errors = OcrProtocol.ReadBoundedAsync(process.StandardError, 16000, deadline.Token);
            try
            {
                await process.StandardInput.WriteAsync(JsonSerializer.Serialize(request, OcrProtocol.Json).AsMemory(), deadline.Token).ConfigureAwait(false); process.StandardInput.Close();
                await process.WaitForExitAsync(deadline.Token).ConfigureAwait(false);
                var json = await output.ConfigureAwait(false); _ = await errors.ConfigureAwait(false);
                var response = JsonSerializer.Deserialize<OcrProtocol.Response>(json, OcrProtocol.Json) ?? throw new InvalidDataException("The Windows OCR helper returned an empty response.");
                if (response.Protocol != OcrProtocol.Version) throw new InvalidDataException("The Windows OCR helper protocol version does not match this application.");
                if (response.Status != "ok") throw new DocumentOperationException(response.Code ?? "OCR_FAILED", response.Message ?? "Windows OCR failed.");
                if (process.ExitCode != 0) throw new DocumentOperationException("OCR_HELPER_FAILED", "The Windows OCR helper exited without completing the requested operation.");
                return response;
            }
            finally
            {
                try { if (!process.HasExited) process.Kill(entireProcessTree: true); } catch (Exception error) when (error is InvalidOperationException or Win32Exception) { }
                try { await Task.WhenAll(output, errors).ConfigureAwait(false); } catch (Exception error) when (error is OperationCanceledException or IOException) { }
            }
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        { throw new DocumentOperationException("OCR_TIMEOUT", "Windows OCR did not finish within its bounded time. Use a smaller image or recognize fewer pages."); }
    }
}
