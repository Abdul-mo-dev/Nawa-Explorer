using System.Text.Json.Nodes;
using ClosedXML.Excel;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Validation;
using MiPdf;
using MiPdf.Fonts;
using MiPdf.Graphics;
using MiPdf.Images;
using Nawa.Core.Contracts;
using SkiaSharp;
using W = DocumentFormat.OpenXml.Wordprocessing;
using D = DocumentFormat.OpenXml.Drawing;
using P = DocumentFormat.OpenXml.Presentation;

namespace Nawa.Documents.Tests;

public sealed class PdfOfficeConversionTests : IDisposable
{
    private readonly string folder = Path.Combine(Path.GetTempPath(), "nawa-pdf-office-" + Guid.NewGuid().ToString("N"));
    public PdfOfficeConversionTests() => Directory.CreateDirectory(folder);
    public void Dispose() => Directory.Delete(folder, true);

    [Theory]
    [InlineData("docx", "docs")]
    [InlineData("xlsx", "sheets")]
    [InlineData("pptx", "slides")]
    public async Task RealPdfReconstructionProducesValidEditableOfficeTablesPicturesAndSelectablePreview(string format, string kind)
    {
        var source = Fixture(); var result = await PdfOfficeConverter.ConvertAsync(source, format);
        Assert.Equal(2, result.PageCount); Assert.NotEmpty(result.Warnings);
        using var stream = new MemoryStream(result.Bytes, false);
        using (OpenXmlPackage package = format switch { "docx" => WordprocessingDocument.Open(stream, false), "xlsx" => SpreadsheetDocument.Open(stream, false), _ => PresentationDocument.Open(stream, false) })
        {
            var errors = new OpenXmlValidator(DocumentFormat.OpenXml.FileFormatVersions.Microsoft365).Validate(package).Select(error => error.Description + " " + error.Path?.XPath).Take(20).ToArray();
            Assert.True(errors.Length == 0, string.Join('\n', errors));
            if (package is WordprocessingDocument word)
            {
                Assert.Contains("Quarterly report", word.MainDocumentPart!.Document!.InnerText);
                Assert.NotEmpty(word.MainDocumentPart.Document!.Descendants<W.Table>());
                Assert.NotEmpty(word.MainDocumentPart.Document!.Descendants<W.Drawing>());
                Assert.NotEmpty(word.MainDocumentPart.Document!.Descendants<W.Bold>());
            }
            if (package is PresentationDocument presentation)
            {
                var slides = presentation.PresentationPart!.Presentation!.SlideIdList!.Elements<P.SlideId>().Select(id => (SlidePart)presentation.PresentationPart.GetPartById(id.RelationshipId!)).ToArray();
                Assert.Equal(2, slides.Length); Assert.Contains("Quarterly report", slides[0].Slide!.InnerText);
                Assert.NotEmpty(slides[0].Slide!.Descendants<D.Table>()); Assert.NotEmpty(slides[0].Slide!.Descendants<D.CustomGeometry>());
                Assert.NotEmpty(slides[0].ImageParts);
                using var image = SKBitmap.Decode(slides[0].ImageParts.First().GetStream()); Assert.NotNull(image);
                Assert.True(image.GetPixel(image.Width / 4, image.Height / 4).Red > 200);
                Assert.True(image.GetPixel(image.Width * 3 / 4, image.Height * 3 / 4).Blue > 200);
            }
        }
        if (format == "xlsx")
        {
            using var input = new MemoryStream(result.Bytes, false); using var workbook = new XLWorkbook(input);
            Assert.Equal(2, workbook.Worksheets.Count); var cells = workbook.Worksheet(1).CellsUsed().ToArray();
            Assert.Contains(cells, cell => cell.DataType == XLDataType.Number && Math.Abs(cell.GetDouble() - 12.5) < .001);
            Assert.Contains(cells, cell => cell.GetString() == "00123" && cell.DataType == XLDataType.Text);
            Assert.Contains(cells, cell => cell.GetString() == "=1+1" && !cell.HasFormula);
            Assert.NotEmpty(workbook.Worksheet(1).Pictures);
        }
        var path = Path.Combine(folder, "converted." + format); await File.WriteAllBytesAsync(path, result.Bytes);
        await using var reopened = await new DocumentEngine().OpenAsync(path);
        Assert.Contains("Quarterly report", (await reopened.ReadAsync())["text"]!.GetValue<string>());
        var rendered = await NativeDocumentRenderer.RenderPdfAsync(kind, result.Bytes);
        using var independent = UglyToad.PdfPig.PdfDocument.Open(rendered);
        var previewText = string.Concat(independent.GetPages().Select(page => page.Text));
        Assert.Contains("Quarterly", previewText); Assert.Contains("Second", previewText);
        if (OperatingSystem.IsWindowsVersionAtLeast(6, 1) || OperatingSystem.IsLinux() || OperatingSystem.IsMacOS())
        {
            using var raster = PDFtoImage.Conversion.ToImage(rendered, page: 0);
            Assert.True(raster.Width > 0 && raster.Height > 0);
        }
    }

    [Fact]
    public async Task ConversionExportKeepsSourceChecksRevisionAndRefusesOverwriting()
    {
        var source = Path.Combine(folder, "source.pdf"); var target = Path.Combine(folder, "converted.docx"); var original = Fixture(); await File.WriteAllBytesAsync(source, original);
        await using var module = new DocumentModule(new NoNative(), new()); var opened = await module.InvokeAsync("documents.open", new() { ["path"] = source });
        var args = new JsonObject { ["id"] = opened!["id"]!.GetValue<string>(), ["path"] = target, ["format"] = "docx", ["expectedRevision"] = 99 };
        Assert.Equal("STALE_REVISION", (await Assert.ThrowsAsync<DocumentOperationException>(() => module.InvokeAsync("documents.export", args))).Code); Assert.False(File.Exists(target));
        args["expectedRevision"] = 0; var receipt = await module.InvokeAsync("documents.export", args);
        Assert.True(receipt!["exported"]!.GetValue<bool>()); Assert.NotEmpty(receipt["warnings"]!.AsArray()); Assert.Equal(original, await File.ReadAllBytesAsync(source));
        var output = await File.ReadAllBytesAsync(target); await Assert.ThrowsAsync<IOException>(() => module.InvokeAsync("documents.export", args)); Assert.Equal(output, await File.ReadAllBytesAsync(target));
    }

    [Fact]
    public async Task CroppedAndRotatedPageUsesDisplayGeometryAndScansRemainPicturesWithoutPretendOcr()
    {
        using var pdf = PdfDocument.Create(); var page = pdf.AddPage(); page.CropBox = PdfRectangle.FromSize(40, 50, 400, 300); page.Rotation = 90;
        using (var canvas = page.GetCanvas()) canvas.DrawImage(PdfImage.FromBytes(Picture()), 100, 150, 120, 80);
        var result = await PdfOfficeConverter.ConvertAsync(pdf.ToArray(), "pptx");
        Assert.Contains(result.Warnings, warning => warning.Contains("no embedded text", StringComparison.Ordinal));
        using var input = new MemoryStream(result.Bytes, false); using var package = PresentationDocument.Open(input, false);
        var size = package.PresentationPart!.Presentation!.SlideSize!; Assert.Equal(300 * 12700, size.Cx!.Value); Assert.Equal(400 * 12700, size.Cy!.Value);
        var slideId = package.PresentationPart.Presentation!.SlideIdList!.Elements<P.SlideId>().Single(); var slide = (SlidePart)package.PresentationPart.GetPartById(slideId.RelationshipId!);
        Assert.Single(slide.ImageParts); Assert.Empty(slide.Slide!.Descendants<D.Text>());
        var picture = slide.Slide!.Descendants<P.Picture>().Single(); var transform = picture.ShapeProperties!.GetFirstChild<D.Transform2D>()!;
        Assert.True(transform.Offset!.X!.Value >= 0 && transform.Offset.Y!.Value >= 0);
        Assert.Equal(80 * 12700, transform.Extents!.Cx!.Value); Assert.Equal(120 * 12700, transform.Extents.Cy!.Value);
        using var cancelled = new CancellationTokenSource(); cancelled.Cancel(); await Assert.ThrowsAnyAsync<OperationCanceledException>(() => PdfOfficeConverter.ConvertAsync(pdf.ToArray(), "docx", ct: cancelled.Token));
    }

    private static byte[] Fixture()
    {
        using var pdf = PdfDocument.Create(); var page = pdf.AddPage();
        using (var canvas = page.GetCanvas())
        {
            canvas.DrawText("Quarterly report", PdfStandardFont.HelveticaBold, 22, 48, 760, PdfColor.Rgb(.1, .2, .6));
            canvas.DrawText("Editable evidence", PdfStandardFont.Helvetica, 11, 48, 725);
            const double left = 50, top = 680, width = 350, rowHeight = 30;
            for (var row = 0; row <= 4; row++) canvas.DrawLine(left, top - row * rowHeight, left + width, top - row * rowHeight, PdfColor.Rgb(0, 0, 0));
            foreach (var x in new[] { left, left + 160, left + width }) canvas.DrawLine(x, top, x, top - 4 * rowHeight, PdfColor.Rgb(0, 0, 0));
            var values = new[] { ("Identifier", "Amount"), ("00123", "12.50"), ("=1+1", "25%"), ("Total", "-3") };
            for (var row = 0; row < values.Length; row++)
            {
                var font = row == 0 ? PdfStandardFont.HelveticaBold : PdfStandardFont.Helvetica;
                canvas.DrawText(values[row].Item1, font, 11, left + 8, top - row * rowHeight - 20);
                canvas.DrawText(values[row].Item2, font, 11, left + 168, top - row * rowHeight - 20);
            }
            canvas.DrawImage(PdfImage.FromBytes(Picture()), 50, 420, 120, 80);
            canvas.SetFillColor(PdfColor.Rgb(.2, .65, .3)); canvas.MoveTo(250, 420); canvas.LineTo(320, 420); canvas.LineTo(285, 490); canvas.ClosePath(); canvas.Fill();
        }
        var second = pdf.AddPage(); using (var canvas = second.GetCanvas()) canvas.DrawText("Second page marker", PdfStandardFont.Helvetica, 16, 50, 750);
        return pdf.ToArray();
    }
    private static byte[] Picture()
    {
        using var bitmap = new SKBitmap(120, 80); using var canvas = new SKCanvas(bitmap); canvas.Clear(SKColors.Red); using var paint = new SKPaint { Color = SKColors.Blue }; canvas.DrawRect(new SKRect(60, 40, 120, 80), paint);
        using var image = SKImage.FromBitmap(bitmap); using var data = image.Encode(SKEncodedImageFormat.Png, 100); return data.ToArray();
    }
    private sealed class NoNative : INativeHost { public Task<JsonNode?> InvokeAsync(string operation, JsonObject args, CancellationToken ct = default) => throw new InvalidOperationException("Conversion must not require a native dialog or external converter."); }
}
