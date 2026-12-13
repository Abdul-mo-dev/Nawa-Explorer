namespace Nawa.Documents;

/// <summary>Bounded native PDFium page rendering shared by the editor and OCR extraction.</summary>
public static class PdfRendering
{
    public static Task<byte[]> RenderPageAsync(byte[] pdf, int page, int maximumSide = 2200, CancellationToken cancellationToken = default) => Task.Run(() =>
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!OperatingSystem.IsWindows() && !OperatingSystem.IsLinux() && !OperatingSystem.IsMacOS()) throw new PlatformNotSupportedException("PDF rendering requires Windows, Linux or macOS.");
        if (pdf.LongLength > DocumentEngine.MaximumDocumentBytes || maximumSide is < 100 or > 4096) throw new ArgumentException("PDF render size is outside its supported bounds.");
        using var document = MiPdf.PdfDocument.Open(pdf);
        if (page < 1 || page > document.PageCount) throw new ArgumentException("Choose an existing one-based PDF page.");
        var selected = document.GetPage(page); var width = selected.CropBox.Width; var height = selected.CropBox.Height;
        if (selected.Rotation % 180 != 0) (width, height) = (height, width);
        if (!double.IsFinite(width + height) || width <= 0 || height <= 0) throw new InvalidDataException("The PDF page has invalid dimensions.");
        var factor = Math.Min((double)maximumSide / width, (double)maximumSide / height); using var output = new MemoryStream();
        if (OperatingSystem.IsWindows() || OperatingSystem.IsLinux() || OperatingSystem.IsMacOS())
            PDFtoImage.Conversion.SavePng(output, pdf, page - 1, options: new PDFtoImage.RenderOptions(Width: Math.Clamp((int)Math.Ceiling(width * factor), 1, maximumSide), Height: Math.Clamp((int)Math.Ceiling(height * factor), 1, maximumSide), WithAspectRatio: false, WithAnnotations: true));
        cancellationToken.ThrowIfCancellationRequested(); return output.ToArray();
    }, cancellationToken);

    public static async Task<OcrResult> RecognizePageAsync(byte[] pdf, int page, string language = "auto", CancellationToken cancellationToken = default) => await NativeOcr.RecognizeImageAsync(await RenderPageAsync(pdf, page, cancellationToken: cancellationToken), language, cancellationToken);
}
