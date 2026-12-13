using System.Text.Json.Nodes;
using PdfSharp.Drawing;
using PdfSharp.Pdf;
using PdfSharp.Pdf.Annotations;
using PdfSharp.Pdf.IO;
using PigDocument = UglyToad.PdfPig.PdfDocument;

namespace Nawa.Documents;

internal sealed class PdfDocumentFormat : IDocumentFormat
{
    public string Kind => "pdf";
    public byte[] Create(string title, string content)
    {
        if (content.Length == 0)
        {
            using var document = new PdfDocument(); document.Info.Title = title; document.AddPage().Size = PdfSharp.PageSize.A4;
            using var output = new MemoryStream(); document.Save(output, false); return output.ToArray();
        }
        if (content.Length > 2_000_000) throw new InvalidDataException("New PDF text is limited to two million characters.");
        // The same native shaping, font fallback and pagination pipeline used by Word
        // exports handles Unicode, mixed-direction paragraphs and actual line widths.
        var source = new WordDocumentFormat().Create(title, content);
        return NativeDocumentRenderer.RenderPdf("docs", source, new JsonObject { ["title"] = title });
    }

    private static bool Signed(PdfDocument document) => document.Internals.GetAllObjects().OfType<PdfDictionary>().Any(dictionary => dictionary.Elements.GetName("/Type") == "/Sig" || dictionary.Elements.GetName("/FT") == "/Sig" || dictionary.Elements.ContainsKey("/ByteRange") || dictionary.Elements.GetDictionary("/V")?.Elements.ContainsKey("/ByteRange") == true);
    public DocumentContent Read(byte[] bytes)
    {
        using var textDocument = PigDocument.Open(bytes, new UglyToad.PdfPig.ParsingOptions { UseActualText = true }); using var source = new MemoryStream(bytes, false);
        using var document = PdfReader.Open(source, PdfDocumentOpenMode.Import);
        var warnings = new List<string>(); var signed = Signed(document); var encrypted = document.SecuritySettings.IsEncrypted;
        if (signed) warnings.Add("This PDF has signature fields or signatures. Editing is disabled to avoid invalidating signed content.");
        if (encrypted) warnings.Add("This PDF is encrypted. It is read-only in the native editor.");
        var pages = new JsonArray(); var allText = new List<string>();
        for (var index = 0; index < document.PageCount; index++)
        {
            var page = document.Pages[index]; var annotations = new JsonArray(); var text = PdfTextExtraction.Read(textDocument.GetPage(index + 1)); allText.Add(text);
            for (var annotationIndex = 0; annotationIndex < page.Annotations.Count; annotationIndex++)
            {
                var annotation = page.Annotations[annotationIndex]; var id = annotation.Elements.GetString("/NM"); var rectangle = annotation.Rectangle;
                annotations.Add(new JsonObject { ["id"] = id.Length > 0 ? id : "annotation:" + annotationIndex, ["type"] = annotation.Elements.GetName("/Subtype").TrimStart('/'), ["title"] = annotation.Title, ["text"] = annotation.Contents, ["x"] = rectangle.X1, ["y"] = rectangle.Y1, ["width"] = rectangle.X2 - rectangle.X1, ["height"] = rectangle.Y2 - rectangle.Y1 });
            }
            pages.Add(new JsonObject { ["number"] = index + 1, ["width"] = page.Width.Point, ["height"] = page.Height.Point, ["rotation"] = page.Rotate, ["text"] = text, ["annotations"] = annotations });
        }
        if (allText.All(string.IsNullOrWhiteSpace)) warnings.Add("No embedded text was found. Use Recognize text (OCR) for scanned pages.");
        var structure = new JsonObject { ["pages"] = pages, ["signed"] = signed, ["encrypted"] = encrypted };
        PdfWorkflows.AddDetails(bytes, structure, warnings);
        return new(string.Join("\n\n", allText), structure, warnings, signed || encrypted);
    }
    public DocumentEdit Apply(byte[] bytes, string operation, JsonObject arguments)
    {
        using var source = new MemoryStream(bytes, false); using var document = PdfReader.Open(source, PdfDocumentOpenMode.Modify);
        if (document.SecuritySettings.IsEncrypted) throw new DocumentOperationException("PROTECTED_DOCUMENT", "Encrypted PDFs are read-only in the native editor.");
        if (Signed(document)) throw new DocumentOperationException("SIGNED_DOCUMENT", "Editing would invalidate the PDF's signatures. This document is read-only.");
        if (PdfWorkflows.Supports(operation)) return PdfWorkflows.Apply(bytes, operation, arguments);
        PdfPage Selected()
        {
            var number = arguments.Int("page", -1); if (number < 1 || number > document.PageCount) throw new ArgumentException("Choose a valid one-based page number."); return document.Pages[number - 1];
        }
        switch (operation)
        {
            case "add_annotation":
                var page = Selected(); var text = arguments.Required("text", 100_000); var x = arguments.Number("x", 36); var y = arguments.Number("y", Math.Max(0, page.Height.Point - 60)); var width = arguments.Number("width", 24); var height = arguments.Number("height", 24);
                if (x < 0 || y < 0 || width <= 0 || height <= 0 || x + width > page.Width.Point || y + height > page.Height.Point) throw new ArgumentException("The annotation rectangle must fit within the PDF page, in points from the bottom-left corner.");
                var annotation = new PdfTextAnnotation(document) { Title = arguments.Text("title", "Nawa"), Contents = text, Rectangle = new PdfSharp.Pdf.PdfRectangle(new XRect(x, y, width, height)), Color = XColors.Gold, Icon = PdfTextAnnotationIcon.Note, Open = false, Flags = PdfAnnotationFlags.Print };
                annotation.Elements.SetString("/NM", "nawa-" + Guid.NewGuid().ToString("N")); page.Annotations.Add(annotation); break;
            case "delete_annotation":
                var selectedPage = Selected(); var id = arguments.Required("annotationId", 128); PdfAnnotation? target = null;
                for (var i = 0; i < selectedPage.Annotations.Count; i++)
                {
                    var item = selectedPage.Annotations[i]; var name = item.Elements.GetString("/NM"); if ((name.Length > 0 ? name : "annotation:" + i) == id) { target = item; break; }
                }
                if (target is null) throw new ArgumentException("Choose an annotation ID returned by documents.read."); selectedPage.Annotations.Remove(target); break;
            case "rotate_page":
                var degrees = arguments.Int("degrees", -1); if (degrees is not (0 or 90 or 180 or 270)) throw new ArgumentException("Page rotation must be 0, 90, 180, or 270 degrees."); Selected().Rotate = degrees; break;
            case "add_blank_page": document.AddPage().Size = PdfSharp.PageSize.A4; break;
            default: Input.Unsupported(Kind, operation); break;
        }
        using var output = new MemoryStream(); document.Save(output, false); return new(output.ToArray(), $"Applied {operation}.");
    }
}
