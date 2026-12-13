using System.Text;
using MiPdf;
using MiPdf.Text;
using SkiaSharp;

namespace Nawa.Documents;

public sealed record PdfRegionContent(string Text, byte[]? Image, int ImageWidth, int ImageHeight, PdfOcrBounds Bounds, int Page);

/// <summary>Captures only an explicit PDF region. Text comes from intersecting native glyphs; sparse/scanned regions include a bounded PNG.</summary>
public static class PdfRegionCapture
{
    public static async Task<PdfRegionContent> CaptureAsync(byte[] bytes, int pageNumber, PdfOcrBounds bounds, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var text = await Task.Run(() =>
        {
            using var document = PdfDocument.Open(bytes); if (pageNumber < 1 || pageNumber > document.PageCount) throw new ArgumentException("Choose an existing one-based PDF page.");
            var page = document.GetPage(pageNumber); ValidateBounds(bounds, PdfOcrExtraction.Bounds(page.CropBox));
            var letters = PdfTextExtractor.ExtractLetters(page, PdfOcrExtraction.TextOptions(visibleOnly: true)); var content = new StringBuilder(); TextLetter? previous = null;
            foreach (var letter in letters)
            {
                cancellationToken.ThrowIfCancellationRequested(); if (string.IsNullOrEmpty(letter.Text)) continue;
                var box = PdfOcrExtraction.Bounds(letter.Bounds); if (box.Area <= 0 || bounds.Intersection(box) < box.Area * .5) continue;
                if (previous is not null)
                {
                    var baselineDistance = Math.Abs(letter.BaselineStart.Y - previous.BaselineEnd.Y);
                    var gap = Math.Sqrt(Math.Pow(letter.BaselineStart.X - previous.BaselineEnd.X, 2) + Math.Pow(letter.BaselineStart.Y - previous.BaselineEnd.Y, 2));
                    if (baselineDistance > Math.Max(letter.FontSize, previous.FontSize) * .7) content.Append('\n');
                    else if (gap > Math.Max(letter.FontSize, previous.FontSize) * .3 && !char.IsWhiteSpace(content[^1])) content.Append(' ');
                }
                content.Append(letter.Text); previous = letter; if (content.Length > 100000) throw new InvalidDataException("The selected PDF region exceeds 100,000 characters. Select a smaller region.");
            }
            return content.ToString().Trim();
        }, cancellationToken).ConfigureAwait(false);
        if (text.Count(character => !char.IsWhiteSpace(character)) >= 8) return new(text, null, 0, 0, bounds, pageNumber);
        var image = await RenderRegionAsync(bytes, pageNumber, bounds, cancellationToken: cancellationToken).ConfigureAwait(false);
        using var codec = SKCodec.Create(new MemoryStream(image, false)) ?? throw new InvalidDataException("The selected PDF region could not be decoded.");
        return new(text, image, codec.Info.Width, codec.Info.Height, bounds, pageNumber);
    }

    public static Task<byte[]> RenderRegionAsync(byte[] bytes, int pageNumber, PdfOcrBounds bounds, int maximumSide = 1600, CancellationToken cancellationToken = default) => Task.Run(() =>
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!OperatingSystem.IsWindows() && !OperatingSystem.IsLinux() && !OperatingSystem.IsMacOS()) throw new PlatformNotSupportedException("PDF region rendering requires Windows, Linux or macOS.");
        if (bytes.LongLength > DocumentEngine.MaximumDocumentBytes || maximumSide is < 100 or > 2200) throw new ArgumentException("The requested PDF region exceeds its render bounds.");
        using var document = PdfDocument.Open(bytes); if (pageNumber < 1 || pageNumber > document.PageCount) throw new ArgumentException("Choose an existing one-based PDF page.");
        var page = document.GetPage(pageNumber); var crop = PdfOcrExtraction.Bounds(page.CropBox); ValidateBounds(bounds, crop);
        var displayWidth = page.Rotation % 180 == 0 ? crop.Width : crop.Height; var displayHeight = page.Rotation % 180 == 0 ? crop.Height : crop.Width;
        var first = OcrGeometry.PdfToImagePoint(new(bounds.X, bounds.Y), displayWidth, displayHeight, crop, page.Rotation);
        var last = OcrGeometry.PdfToImagePoint(new(bounds.Right, bounds.Top), displayWidth, displayHeight, crop, page.Rotation);
        var region = new System.Drawing.RectangleF((float)Math.Min(first.X, last.X), (float)Math.Min(first.Y, last.Y), (float)Math.Abs(first.X - last.X), (float)Math.Abs(first.Y - last.Y));
        var scale = Math.Min(4, (double)maximumSide / Math.Max(region.Width, region.Height)); var width = Math.Max(1, (int)Math.Ceiling(region.Width * scale)); var height = Math.Max(1, (int)Math.Ceiling(region.Height * scale));
        if (OperatingSystem.IsWindows() || OperatingSystem.IsLinux() || OperatingSystem.IsMacOS())
        {
            using var raster = PDFtoImage.Conversion.ToImage(bytes, pageNumber - 1, options: new PDFtoImage.RenderOptions(Width: width, Height: height, WithAspectRatio: false, WithAnnotations: true, Bounds: region, DpiRelativeToBounds: true));
            using var image = SKImage.FromBitmap(raster); using var png = image.Encode(SKEncodedImageFormat.Png, 100); cancellationToken.ThrowIfCancellationRequested();
            if (png.Size > 16 * 1024 * 1024) throw new InvalidDataException("The selected PDF region exceeds the 16 MiB image limit."); return png.ToArray();
        }
        throw new PlatformNotSupportedException("PDF region rendering is unavailable on this platform.");
    }, cancellationToken);

    internal static void ValidateBounds(PdfOcrBounds bounds, PdfOcrBounds crop)
    {
        if (!double.IsFinite(bounds.X + bounds.Y + bounds.Width + bounds.Height) || bounds.Width <= 0 || bounds.Height <= 0 || bounds.X < crop.X - .01 || bounds.Y < crop.Y - .01 || bounds.Right > crop.Right + .01 || bounds.Top > crop.Top + .01) throw new ArgumentException("The selected region must fit the visible PDF crop rectangle.");
    }
}
