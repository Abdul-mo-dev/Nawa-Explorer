using System.Globalization;
using System.Text.Json.Nodes;
using ProEdit.Controls.Skia;
using ProEdit.OpenXml;
using SkiaSharp;

namespace Nawa.Documents;

/// <summary>Headless Office rendering, shared by native UI exports and agent/CLI operations.</summary>
public static class NativeDocumentRenderer
{
    public static bool CanRenderPdf(string kind) => kind is "docs" or "sheets" or "slides" or "pdf" or "image";
    public static Task<byte[]> RenderPdfAsync(string kind, byte[] bytes, JsonObject? options = null, CancellationToken cancellationToken = default)
        => Task.Run(() => RenderPdf(kind, bytes, options ?? new(), cancellationToken), cancellationToken);
    public static byte[] RenderPdf(string kind, byte[] bytes, JsonObject options, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (bytes.LongLength > DocumentEngine.MaximumDocumentBytes) throw new InvalidDataException("The render source exceeds 64 MB.");
        byte[] result;
        switch (kind)
        {
            case "pdf": _ = new PdfDocumentFormat().Read(bytes); return (byte[])bytes.Clone();
            case "docs":
                _ = new WordDocumentFormat().Read(bytes);
                using (var host = new ProEditDocumentHost())
                using (var input = new MemoryStream(bytes, false))
                using (var output = new MemoryStream())
                {
                    var document = NativeWordDocumentCodec.Load(bytes); document.Macros.IsTrusted = false; foreach (var macro in document.Macros.Items) macro.IsTrusted = false;
                    host.LoadDocument(document); NativeDocumentFonts.Apply(host); host.SetViewport(1000, 1400); host.EditorSession.RefreshLayout();
                    if (host.Layout.Pages.Count is < 1 or > 1000) throw new DocumentOperationException("RENDER_PAGE_LIMIT", "Render between 1 and 1,000 pages per document.");
                    using (var pdf = SKDocument.CreatePdf(output, new SKDocumentPdfMetadata { Title = options.Text("title"), Creator = "Nawa" }))
                    {
                        foreach (var page in host.Layout.Pages)
                        {
                            cancellationToken.ThrowIfCancellationRequested();
                            var canvas = pdf.BeginPage(page.Bounds.Width * .75f, page.Bounds.Height * .75f);
                            canvas.Scale(.75f); canvas.Translate(-page.Bounds.X, -page.Bounds.Y); canvas.ClipRect(new SKRect(page.Bounds.X, page.Bounds.Y, page.Bounds.Right, page.Bounds.Bottom));
                            host.Renderer.Render(canvas, host.Document, host.Layout, new ProEdit.Rendering.RenderOptions { ShowCaret = false, UsePictureCache = false, VisibleBounds = page.Bounds }); pdf.EndPage();
                        }
                        pdf.Close();
                    }
                    result = output.ToArray();
                }
                break;
            case "slides":
                var structure = new PresentationDocumentFormat().Read(bytes).Structure; var slides = structure["slides"].Objects().ToArray();
                if (slides.Length is < 1 or > 1000) throw new DocumentOperationException("RENDER_PAGE_LIMIT", "Render between 1 and 1,000 slides.");
                using (var renderer = new SlideRenderer()) { renderer.LoadImages(bytes, slides.SelectMany(slide => slide["shapes"].Objects()).Select(shape => shape.Text("imagePart")).Where(path => path.Length > 0)); result = renderer.Pdf(slides, structure.Number("widthEmu", 12192000) / 9525d, structure.Number("heightEmu", 6858000) / 9525d); }
                break;
            case "sheets":
                var workbook = new SpreadsheetDocumentFormat().Read(bytes).Structure;
                result = SpreadsheetPdfRenderer.Render(workbook, options.Text("sheetId") is { Length: > 0 } sheetId ? sheetId : null, options.Text("title", "Workbook"), SpreadsheetPrintLayout.OptionsFromJson(options["pageLayout"] as JsonObject ?? options), options.Text("language", "en"), cancellationToken, workbook: bytes);
                break;
            case "image":
                _ = new ImageDocumentFormat().Read(bytes);
                using (var bitmap = SKBitmap.Decode(bytes))
                using (var output = new MemoryStream())
                using (var pdf = SKDocument.CreatePdf(output))
                {
                    var canvas = pdf.BeginPage(595.28f, 841.89f); canvas.Clear(SKColors.White);
                    var scale = Math.Min(523.28f / bitmap.Width, 769.89f / bitmap.Height); var width = bitmap.Width * scale; var height = bitmap.Height * scale;
                    canvas.DrawBitmap(bitmap, new SKRect((595.28f - width) / 2, (841.89f - height) / 2, (595.28f + width) / 2, (841.89f + height) / 2)); pdf.EndPage(); pdf.Close(); result = output.ToArray();
                }
                break;
            default: throw new DocumentOperationException("UNSUPPORTED_EXPORT", "Use the native source preview to render this document to PDF.");
        }
        if (result.LongLength > DocumentEngine.MaximumDocumentBytes) throw new DocumentOperationException("RENDER_SIZE_LIMIT", "The PDF exceeds 64 MB. Export a smaller range or reduce embedded images.");
        return result;
    }
}

internal static class RenderJson
{
    internal static IEnumerable<JsonObject> Objects(this JsonNode? node) => node is JsonArray array ? array.OfType<JsonObject>() : [];
    internal static string Text(this JsonNode? node, string key, string fallback = "") => node?[key] is JsonValue value && value.TryGetValue<string>(out var text) ? text : fallback;
    internal static bool Bool(this JsonNode? node, string key, bool fallback = false) => node?[key] is JsonValue value && value.TryGetValue<bool>(out var flag) ? flag : fallback;
    internal static double Number(this JsonNode? node, string key, double fallback = 0) => double.TryParse(node?[key]?.ToString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var value) && double.IsFinite(value) ? value : fallback;
}
