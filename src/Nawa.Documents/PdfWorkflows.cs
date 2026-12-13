using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json.Nodes;
using MiPdf;
using MiPdf.Fonts;
using MiPdf.Forms;
using MiPdf.Graphics;
using MiPdf.IO;
using MiPdf.Objects;
using MiPdf.Redaction;
using MiPdf.Signatures;
using PigDocument = UglyToad.PdfPig.PdfDocument;
using PdfDocument = MiPdf.PdfDocument;

namespace Nawa.Documents;

/// <summary>Managed PDF editing, page assembly, real content redaction and local certificate signing.</summary>
public static class PdfWorkflows
{
    private static readonly HashSet<string> Operations = ["delete_pages", "reorder_pages", "merge_pages", "fill_form", "flatten_form", "add_form_field", "redact_text", "redact_area", "replace_text", "add_text", "highlight_text", "flatten_annotations", "add_ocr_text"];
    internal static bool Supports(string operation) => Operations.Contains(operation) || PdfNativeObjects.Supports(operation);
    private static readonly PdfSaveOptions FullSave = new() { Incremental = false };
    internal static void AddDetails(byte[] bytes, JsonObject structure, ICollection<string> warnings)
    {
        using var document = PdfDocument.Open(bytes);
        if (structure["pages"] is JsonArray pages)
            for (var i = 0; i < Math.Min(pages.Count, document.PageCount); i++)
            {
                var box = document.GetPage(i + 1).CropBox;
                pages[i]!["cropBox"] = new JsonObject { ["x"] = box.Left, ["y"] = box.Bottom, ["width"] = box.Width, ["height"] = box.Height };
            }
        var fields = new JsonArray();
        foreach (var field in document.GetForm()?.Fields ?? [])
        {
            var options = field switch { PdfChoiceField choice => choice.Options.Select(option => option.Item1).ToArray(), PdfRadioButtonGroup radio => radio.Options.ToArray(), PdfCheckBox check => new[] { "Off", check.OnValue }, _ => [] };
            var widgets = new JsonArray(field.Widgets.Select(widget => (JsonNode)new JsonObject { ["page"] = widget.Page is null ? 0 : document.Pages.ToList().IndexOf(widget.Page) + 1, ["x"] = widget.Rect.Left, ["y"] = widget.Rect.Bottom, ["width"] = widget.Rect.Width, ["height"] = widget.Rect.Height }).ToArray());
            fields.Add(new JsonObject { ["name"] = field.FullName, ["type"] = field.FieldType, ["value"] = field is PdfTextField { Password: true } ? "" : field.Value, ["password"] = field is PdfTextField { Password: true }, ["readOnly"] = field.ReadOnly || field is PdfSignatureField or PdfPushButton, ["required"] = field.Required, ["options"] = Input.Strings(options), ["widgets"] = widgets });
        }
        structure["fields"] = fields;
        if (document.GetForm()?.Dictionary.ContainsKey("XFA") == true) warnings.Add("This document has XFA data. Only standard AcroForm fields are edited; dynamic XFA layout is not supported.");
        if (structure.Flag("signed")) structure["signatures"] = VerifySignatures(bytes);
    }
    private static PdfDocument OpenEditable(byte[] bytes)
    {
        if (bytes.LongLength > DocumentEngine.MaximumDocumentBytes) throw new InvalidDataException("PDF files are limited to 64 MiB.");
        var document = PdfDocument.Open(bytes);
        try
        {
            if (document.IsEncrypted) throw new DocumentOperationException("PROTECTED_DOCUMENT", "Encrypted PDFs are read-only.");
            if (document.GetObjectNumbers().Select(document.GetObject).OfType<PdfDictionary>().Any(item => item.ContainsKey("ByteRange") || item.GetName("FT")?.Value == "Sig" || item.GetName("Type")?.Value == "Sig")) throw new DocumentOperationException("SIGNED_DOCUMENT", "Signed PDFs and PDFs with signature fields are read-only. Work with an unsigned original.");
            if (document.PageCount > 2000) throw new DocumentOperationException("PDF_PAGE_LIMIT", "Interactive PDF workflows are limited to 2,000 pages.");
            return document;
        }
        catch { document.Dispose(); throw; }
    }
    internal static DocumentEdit Apply(byte[] bytes, string operation, JsonObject args)
    {
        using var document = OpenEditable(bytes); var changes = 1; string? verifyRemovedText = null; var notes = new List<string>();
        if (PdfNativeObjects.Supports(operation)) return PdfNativeObjects.Apply(bytes, operation, args);
        PdfPage Page() { var number = args.Int("page", -1); if (number < 1 || number > document.PageCount) throw new ArgumentException("Choose an existing one-based page number."); return document.GetPage(number); }
        switch (operation)
        {
            case "delete_pages":
                var deleted = PageNumbers(args["pages"], document.PageCount);
                if (deleted.Length == document.PageCount) throw new ArgumentException("Keep at least one PDF page.");
                foreach (var number in deleted.OrderDescending()) document.RemovePage(number - 1); changes = deleted.Length; break;
            case "reorder_pages":
                var order = PageNumbers(args["pages"], document.PageCount);
                if (order.Length != document.PageCount) throw new ArgumentException("The order must list each current page exactly once.");
                document.ReorderPages(order.Select(number => number - 1)); break;
            case "merge_pages":
                if (args["documents"] is not JsonArray sources || sources.Count is < 1 or > 16 || sources.Any(item => item is not JsonObject)) throw new ArgumentException("Supply 1–16 source PDFs as base64 objects.");
                var insertion = args.Int("index", document.PageCount); if (insertion < 0 || insertion > document.PageCount) throw new ArgumentException("The insertion index is outside the document.");
                var imports = new List<PdfDocument>(); long total = bytes.Length;
                try
                {
                    foreach (var item in sources.Cast<JsonObject>())
                    {
                        var data = Decode(item.Required("base64", 90_000_000), 64 * 1024 * 1024); total += data.Length; if (total > 128 * 1024 * 1024) throw new InvalidDataException("Combined merge inputs exceed 128 MiB.");
                        var source = OpenEditable(data); imports.Add(source); var pages = item["pages"] is null ? Enumerable.Range(1, source.PageCount).ToArray() : PageNumbers(item["pages"], source.PageCount);
                        if (document.PageCount + pages.Length > 2000) throw new InvalidDataException("A merged document is limited to 2,000 pages.");
                        document.ImportPages(source, pages, insertion); insertion += pages.Length;
                    }
                    return new(Save(document), "Merged PDF pages; review imported form field names and links before saving.");
                }
                finally { foreach (var import in imports) import.Dispose(); }
            case "fill_form":
                var form = document.GetForm() ?? throw new ArgumentException("This PDF has no form fields.");
                if (form.Dictionary.ContainsKey("XFA")) throw new DocumentOperationException("UNSUPPORTED_XFA", "Dynamic XFA forms cannot be filled safely by this editor.");
                if (args["fields"] is not JsonObject values || values.Count is < 1 or > 1000) throw new ArgumentException("Supply 1–1,000 named form values.");
                foreach (var (name, fieldValue) in values)
                {
                    var field = form.GetField(name) ?? throw new ArgumentException($"Unknown form field: {name}.");
                    if (field.ReadOnly || field is PdfSignatureField or PdfPushButton) throw new ArgumentException($"Field {name} is not an editable value.");
                    var enteredText = fieldValue is JsonValue scalar && scalar.TryGetValue<string>(out var entered) ? entered : fieldValue?.ToString() ?? "";
                    if (enteredText.Length > 100_000 || field is PdfTextField textField && textField.MaxLength > 0 && enteredText.Length > textField.MaxLength) throw new ArgumentException($"The value for {name} exceeds the field's length limit.");
                    if (field.Required && string.IsNullOrWhiteSpace(enteredText)) throw new ArgumentException($"Field {name} is required.");
                    if (field is PdfChoiceField choice && !choice.IsEditable && !choice.Options.Any(option => option.Item1 == enteredText)) throw new ArgumentException($"Choose an available value for {name}.");
                    if (field is PdfRadioButtonGroup radio && !radio.Options.Contains(enteredText)) throw new ArgumentException($"Choose an available value for {name}.");
                    if (field is PdfCheckBox check && enteredText is "true" or "false") check.IsChecked = enteredText == "true"; else field.Value = enteredText;
                }
                changes = values.Count; break;
            case "flatten_form":
                var flatten = document.GetForm() ?? throw new ArgumentException("This PDF has no form fields.");
                if (flatten.Dictionary.ContainsKey("XFA")) throw new DocumentOperationException("UNSUPPORTED_XFA", "Dynamic XFA forms cannot be flattened safely by this editor.");
                var selected = args["names"] is JsonArray names ? names.Select(name => flatten.GetField(name?.GetValue<string>() ?? "") ?? throw new ArgumentException("Unknown form field.")).ToArray() : flatten.Fields.ToArray();
                changes = selected.Length; flatten.Flatten(selected); break;
            case "add_form_field":
                var newForm = document.GetOrCreateForm(); var fieldName = args.Required("name", 200);
                if (string.IsNullOrWhiteSpace(fieldName) || newForm.GetField(fieldName) is not null) throw new ArgumentException("Choose a nonempty, unique form field name.");
                var target = Page(); var rect = Rectangle(target, args); var value = args.Text("value");
                switch (args.Text("type", "text"))
                {
                    case "text": newForm.AddTextField(target, fieldName, rect, value, FontSize(args), args.Flag("multiline")); break;
                    case "checkbox": newForm.AddCheckBox(target, fieldName, rect, args.Flag("checked")); break;
                    case "choice":
                        var choices = (args["options"] as JsonArray)?.Select(option => option?.GetValue<string>() ?? "").ToArray() ?? [];
                        if (choices.Length is < 1 or > 1000 || choices.Any(option => option.Length > 2000) || choices.Distinct().Count() != choices.Length) throw new ArgumentException("Provide 1–1,000 distinct choices.");
                        newForm.AddComboBox(target, fieldName, rect, choices, value); break;
                    default: throw new ArgumentException("Supported field types: text, checkbox, choice.");
                }
                break;
            case "redact_text":
                verifyRemovedText = args.Required("text", 10000); if (string.IsNullOrWhiteSpace(verifyRemovedText)) throw new ArgumentException("Enter the exact text to remove.");
                var result = document.RedactText(verifyRemovedText, args.Flag("matchCase", true) ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase, Redaction());
                changes = result.GlyphsRemoved + result.DocumentTextsRedacted; notes.AddRange(result.Warnings); document.RemoveHiddenInformation(); break;
            case "redact_area":
                var redactPage = Page(); var redaction = redactPage.Redact([Rectangle(redactPage, args)], Redaction());
                changes = redaction.GlyphsRemoved + redaction.ImagesModified + redaction.ImagesRemoved + redaction.PathsRemoved + redaction.AnnotationsRemoved; notes.AddRange(redaction.Warnings); document.RemoveHiddenInformation(); break;
            case "replace_text":
                var find = args.Required("find", 10000); var replacement = args.Required("replace", 10000);
                if (find.Length == 0 || find.Contains('\n') || replacement.Contains('\n')) throw new ArgumentException("Text replacement edits single-line matches. Use Add text for a new block.");
                var font = Font(args, replacement); var comparison = args.Flag("matchCase", true) ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
                var pageNumbers = args.ContainsKey("page") ? new[] { args.Int("page") } : Enumerable.Range(1, document.PageCount).ToArray(); changes = 0;
                foreach (var number in pageNumbers)
                {
                    if (number < 1 || number > document.PageCount) throw new ArgumentException("Invalid page number.");
                    var current = document.GetPage(number); var boxes = current.FindText(find, comparison).ToArray(); if (boxes.Length == 0) continue;
                    if (boxes.Length + changes > 1000) throw new ArgumentException("Text replacement is limited to 1,000 matches per operation.");
                    current.Redact(boxes, new RedactionOptions { FillColor = null, RemoveAnnotations = false, RemoveVectorGraphics = false, Timeout = TimeSpan.FromSeconds(10), MaxGlyphs = 200000 });
                    using var canvas = current.GetCanvas();
                    foreach (var box in boxes)
                    {
                        var size = Math.Min(FontSize(args), Math.Max(1, box.Height)); var measured = font.GetTextWidth(replacement, size);
                        if (measured > box.Width && measured > 0) size *= box.Width / measured;
                        if (size < 3 && replacement.Length > 0) throw new ArgumentException("The replacement does not fit legibly. Use a shorter replacement or edit a larger text region.");
                        if (replacement.Length > 0) canvas.DrawText(replacement, font, size, box.Left, box.Bottom); changes++;
                    }
                }
                if (changes == 0) throw new ArgumentException("No matching embedded text was found. OCR text and outlines may require a different edit.");
                break;
            case "add_text":
                var textPage = Page(); var text = args.Required("text", 100000); var textFont = Font(args, text);
                using (var canvas = textPage.GetCanvas()) canvas.DrawTextBox(text, textFont, FontSize(args), Rectangle(textPage, args)); break;
            case "highlight_text":
                changes = Page().HighlightText(args.Required("text", 10000), PdfColor.Yellow, args.Flag("matchCase", true) ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase).Count; break;
            case "flatten_annotations": changes = Page().FlattenAnnotations(); break;
            case "add_ocr_text":
                AddOcrText(Page(), args); break;
            default: Input.Unsupported("pdf", operation); break;
        }
        var output = Save(document);
        if (verifyRemovedText is not null)
        {
            using var independent = PigDocument.Open(output); var comparison = args.Flag("matchCase", true) ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
            if (independent.GetPages().Any(page => page.Text.Contains(verifyRemovedText, comparison))) throw new DocumentOperationException("REDACTION_VERIFICATION_FAILED", "The removed text can still be extracted. No change was applied.");
        }
        return new(output, $"Applied {operation}." + (notes.Count > 0 ? " " + string.Join(' ', notes.Distinct()) : ""), changes);
    }
    private static RedactionOptions Redaction() => new() { Timeout = TimeSpan.FromSeconds(10), MaxGlyphs = 200000, RemoveAnnotations = true, RemoveVectorGraphics = true, GlyphOverlapThreshold = .01 };
    private static byte[] Save(PdfDocument document) { var bytes = document.ToArray(FullSave); if (bytes.LongLength > DocumentEngine.MaximumDocumentBytes) throw new InvalidDataException("The resulting PDF exceeds 64 MiB."); return bytes; }
    private static int[] PageNumbers(JsonNode? node, int count)
    {
        if (node is not JsonArray array || array.Count is < 1 or > 2000) throw new ArgumentException("Supply 1–2,000 page numbers.");
        var pages = array.Select(value => value is JsonValue item && item.TryGetValue<int>(out var number) ? number : -1).ToArray();
        if (pages.Any(number => number < 1 || number > count) || pages.Distinct().Count() != pages.Length) throw new ArgumentException("Page numbers must be valid, one-based and distinct."); return pages;
    }
    private static PdfRectangle Rectangle(PdfPage page, JsonObject args)
    {
        var x = Number(args, "x", double.NaN); var y = Number(args, "y", double.NaN); var width = Number(args, "width", double.NaN); var height = Number(args, "height", double.NaN); var box = page.MediaBox;
        if (!double.IsFinite(x + y + width + height) || width <= 0 || height <= 0 || x < box.Left || y < box.Bottom || x + width > box.Right || y + height > box.Top) throw new ArgumentException("The area must fit the page, in unrotated PDF points from its bottom-left corner.");
        return PdfRectangle.FromSize(x, y, width, height);
    }
    private static double Number(JsonObject args, string key, double fallback) => args[key] is JsonValue scalar && scalar.GetValueKind() == System.Text.Json.JsonValueKind.Number && double.TryParse(scalar.ToJsonString(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var number) && double.IsFinite(number) ? number : fallback;
    private static double FontSize(JsonObject args) { var size = Number(args, "fontSize", 12); if (size < 3 || size > 300) throw new ArgumentException("Font size must be 3–300 points."); return size; }
    private static PdfFont Font(JsonObject args, string text)
    {
        if (args.Text("fontBase64") is { Length: > 0 } encoded)
        {
            var font = PdfTrueTypeFont.FromBytes(Decode(encoded, 20 * 1024 * 1024));
            if (text.EnumerateRunes().Any(rune => !char.IsControl((char)rune.Value) && !font.CanDisplay(rune.Value))) throw new ArgumentException("The selected font does not contain all required characters."); return font;
        }
        if (text.Any(character => character > 126)) throw new DocumentOperationException("PDF_FONT_REQUIRED", "Provide an embedded TrueType/OpenType font containing these characters for Unicode PDF text.");
        return PdfStandardFont.Helvetica;
    }
    private static byte[] Decode(string encoded, int limit)
    {
        if (encoded.Length > (long)limit * 4 / 3 + 4) throw new InvalidDataException("The imported content exceeds its size limit.");
        var bytes = Convert.FromBase64String(encoded); if (bytes.Length > limit) throw new InvalidDataException("The imported content exceeds its size limit."); return bytes;
    }
    /// <summary>Exports selected pages without changing the source session; signed/encrypted documents remain guarded.</summary>
    public static byte[] ExtractPages(byte[] pdf, IReadOnlyList<int> pages)
    {
        using var source = OpenEditable(pdf); var selected = PageNumbers(new JsonArray(pages.Select(number => (JsonNode?)JsonValue.Create(number)).ToArray()), source.PageCount);
        using var result = source.ExtractPages(selected); return Save(result);
    }
    /// <summary>Signs in memory. Call only from the local certificate dialog, never through agent tool arguments.</summary>
    public static byte[] Sign(byte[] pdf, byte[] pkcs12, string password, string reason = "")
    {
        using var source = OpenEditable(pdf);
        if (pkcs12.Length > 4 * 1024 * 1024 || password.Length > 1024 || reason.Length > 2000) throw new ArgumentException("Certificate input is too large.");
        using var certificate = X509CertificateLoader.LoadPkcs12(pkcs12, password, X509KeyStorageFlags.EphemeralKeySet);
        if (!certificate.HasPrivateKey) throw new CryptographicException("The certificate does not contain a private key.");
        if (DateTime.UtcNow < certificate.NotBefore.ToUniversalTime() || DateTime.UtcNow > certificate.NotAfter.ToUniversalTime()) throw new CryptographicException("The signing certificate is not currently valid.");
        var options = new PdfSignatureOptions { DigestAlgorithm = HashAlgorithmName.SHA256, Reason = reason, SignerName = certificate.GetNameInfo(X509NameType.SimpleName, false) };
        var result = PdfSigner.Sign(pdf, certificate, options);
        var checks = PdfSignatureValidator.Validate(result, new SignatureValidationOptions { CheckCertificateChain = false, RevocationMode = X509RevocationMode.NoCheck });
        if (checks.Count == 0 || checks.Any(check => !check.IsIntegrityValid)) throw new CryptographicException("The generated PDF signature did not pass integrity verification.");
        return result;
    }
    /// <summary>Offline integrity inspection. Certificate trust and revocation are explicitly not asserted.</summary>
    public static JsonArray VerifySignatures(byte[] pdf) => new(PdfSignatureValidator.Validate(pdf, new SignatureValidationOptions { CheckCertificateChain = false, RevocationMode = X509RevocationMode.NoCheck }).Select(result => (JsonNode)new JsonObject
    {
        ["field"] = result.FieldName, ["signer"] = result.SignerName, ["integrityValid"] = result.IsIntegrityValid, ["coversWholeDocument"] = result.CoversWholeDocument,
        ["certificateTrustChecked"] = false, ["revocationChecked"] = false, ["claimedSigningTime"] = result.SigningTime?.ToString("O"), ["verdictReason"] = result.VerdictReason.ToString(), ["verdict"] = result.Verdict.ToString()
    }).ToArray());
    private static void AddOcrText(PdfPage page, JsonObject args)
    {
        if (args["words"] is not JsonArray words || words.Count is < 1 or > 10000) throw new ArgumentException("Supply 1–10,000 recognized words.");
        if (words.Any(word => word is not JsonObject)) throw new ArgumentException("Each OCR word must contain text and page geometry.");
        var existingWords = PdfOcrExtraction.EmbeddedWords(page); var added = 0;
        var text = string.Join(' ', words.OfType<JsonObject>().Select(word => word.Text("text"))); var suppliedFont = args.Text("fontBase64") is { Length: > 0 } ? Font(args, text) : null;
        var fonts = new Dictionary<string, PdfTrueTypeFont>(StringComparer.Ordinal);
        PdfFont WordFont(string content)
        {
            if (suppliedFont is not null) return suppliedFont;
            if (content.All(character => character <= 126)) return PdfStandardFont.Helvetica;
            var candidates = content.EnumerateRunes().Any(rune => rune.Value is >= 0x0600 and <= 0x08ff or >= 0xfb50 and <= 0xfdff or >= 0xfe70 and <= 0xfeff)
                ? new[] { "NotoNaskhArabic-Regular.ttf", "NotoSans-Regular.ttf", "NotoSansCJK-Regular.ttc" }
                : new[] { "NotoSans-Regular.ttf", "NotoSansCJK-Regular.ttc", "NotoNaskhArabic-Regular.ttf" };
            foreach (var name in candidates)
            {
                if (!fonts.TryGetValue(name, out var font))
                {
                    using var resource = typeof(PdfWorkflows).Assembly.GetManifestResourceStream("Nawa.Documents.Fonts." + name) ?? throw new InvalidOperationException("A bundled OCR text-layer font is missing.");
                    fonts[name] = font = PdfTrueTypeFont.FromStream(resource);
                }
                if (content.EnumerateRunes().All(rune => Rune.IsControl(rune) || font.CanDisplay(rune.Value))) return font;
            }
            throw new DocumentOperationException("PDF_FONT_REQUIRED", "The recognized text contains characters outside the bundled fonts. Choose an embedded font containing those characters.");
        }
        using var canvas = page.GetCanvas(); canvas.SetTextRenderingMode(TextRenderingMode.Invisible);
        foreach (var word in words.OfType<JsonObject>())
        {
            var x = Number(word, "x", double.NaN); var y = Number(word, "y", double.NaN); var width = Number(word, "width", double.NaN); var height = Number(word, "height", double.NaN); var rotation = Number(word, "rotation", 0);
            if (!double.IsFinite(x + y + width + height + rotation) || width <= 0 || height <= 0 || Math.Abs(rotation) > 360) throw new ArgumentException("The OCR text layer requires finite positive word geometry.");
            var radians = rotation * Math.PI / 180; var cosine = Math.Cos(radians); var sine = Math.Sin(radians); var crop = page.CropBox;
            (double X, double Y)[] corners = [(x, y), (x + width * cosine, y + width * sine), (x - height * sine, y + height * cosine), (x + width * cosine - height * sine, y + width * sine + height * cosine)];
            if (corners.Any(point => point.X < crop.Left - .01 || point.Y < crop.Bottom - .01 || point.X > crop.Right + .01 || point.Y > crop.Top + .01)) throw new ArgumentException("The OCR word must fit the visible page crop after its rotation is applied.");
            var content = word.Required("text", 2000);
            if (PdfOcrExtraction.IsDuplicate(new(content, x, y, width, height, rotation), existingWords)) continue;
            var font = WordFont(content); var size = Math.Clamp(height, 3, 100); var measured = font.GetTextWidth(content, size); if (measured > width && measured > 0) size *= width / measured;
            canvas.SaveState();
            try { canvas.Transform(cosine, sine, -sine, cosine, x, y); canvas.DrawText(content, font, size, 0, 0); added++; }
            finally { canvas.RestoreState(); }
        }
        if (added == 0) throw new ArgumentException("All recognized words are already represented by embedded text at the same locations. A duplicate searchable layer was not added.");
    }
}
