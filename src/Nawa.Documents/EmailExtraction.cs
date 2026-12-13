using System.Text.Json.Nodes;
using System.Security.Cryptography;
using OpenMcdf;

namespace Nawa.Documents;

public static partial class EmailReader
{
    /// <summary>Extracts message text and bounded EML/MSG attachment text with explicit attachment provenance.</summary>
    public static async Task<JsonObject> ExtractAsync(byte[] bytes, string language = "auto", CancellationToken cancellationToken = default)
    {
        var budget = new AttachmentBudget(); var blocks = new JsonArray(); var warnings = new List<string>();
        var message = await Task.Run(() => Read(bytes, cancellationToken), cancellationToken);
        await ExtractMessageAsync(bytes, message, blocks, warnings, budget, "message", 0, language, cancellationToken);
        return new JsonObject
        {
            ["text"] = string.Join("\n\n", blocks.OfType<JsonObject>().Select(block => block["text"]?.GetValue<string>() ?? "")), ["blocks"] = blocks,
            ["metadata"] = new JsonObject { ["title"] = message.Subject, ["format"] = message.Format, ["partial"] = budget.Partial, ["warnings"] = Input.Strings(warnings.Distinct()) }
        };
    }
    private sealed class AttachmentBudget { public long Bytes; public int Count, Characters, OcrPages; public bool Partial; }
    private static async Task ExtractMessageAsync(byte[] bytes, EmailMessageContent message, JsonArray blocks, List<string> warnings, AttachmentBudget budget, string locator, int depth, string language, CancellationToken ct)
    {
        warnings.AddRange(message.Warnings);
        AddBlock(blocks, budget, string.Join("\n", new[] { "Subject: " + message.Subject, "From: " + message.From, "To: " + string.Join(", ", message.To), "Cc: " + string.Join(", ", message.Cc), "Date: " + message.Date }), "message-headers", locator + ":headers");
        AddBlock(blocks, budget, message.Body, "message-body", locator + ":body");
        foreach (var item in message.Attachments) AddBlock(blocks, budget, $"Attachment: {item.FileName}\nType: {item.ContentType}\nSize: {item.Size} bytes", "attachment-metadata", locator + ":" + item.Id, item.FileName);
        using var input = new MemoryStream(bytes, false);
        using var mime = message.Format == "eml" ? ParseEml(input, bytes, ct) : null;
        using var compound = message.Format == "msg" ? RootStorage.Open(input, StorageModeFlags.StrictValidation) : null;
        var parts = mime is null ? [] : AttachmentParts(mime.Body, ct).Take(MaximumAttachments).ToArray();
        for (var index = 0; index < message.Attachments.Count; index++)
        {
            ct.ThrowIfCancellationRequested(); var attachment = message.Attachments[index]; var extension = Path.GetExtension(attachment.FileName).ToLowerInvariant();
            if (!attachment.CanSave) { budget.Partial = true; continue; }
            var isMessage = attachment.ContentType is "message/rfc822" or "application/vnd.ms-outlook" || extension is ".eml" or ".msg";
            var known = isMessage || LegacyOfficeImporter.Supports(attachment.FileName) || SpreadsheetImportService.IsImportPath(attachment.FileName) || OfficePackageVariants.IsPackagePath(attachment.FileName) || extension is ".rtf" or ".txt" or ".md" or ".markdown" or ".csv" or ".tsv" or ".json" or ".xml" or ".html" or ".htm" or ".docx" or ".xlsx" or ".pptx" or ".pdf" or ".png" or ".jpg" or ".jpeg" or ".tif" or ".tiff" or ".bmp" or ".webp" || attachment.ContentType.StartsWith("text/", StringComparison.OrdinalIgnoreCase);
            if (!known) continue;
            var itemLocator = locator + ":" + attachment.Id;
            if (++budget.Count > 100 || attachment.Size > 16 * 1024 * 1024 || budget.Bytes + attachment.Size > 64 * 1024 * 1024 || budget.Characters >= MaximumBodyCharacters || isMessage && depth >= 4)
            {
                budget.Partial = true; warnings.Add("Some attachment contents exceeded the extraction size, count or nesting limit; their metadata remains listed."); continue;
            }
            try
            {
                byte[] content;
                if (compound is not null) content = ExtractMsgAttachment(compound, attachment, index, ct).Bytes;
                else { using var decoded = new LimitedMemoryStream(16 * 1024 * 1024); Decode(parts[index], decoded, ct); content = decoded.ToArray(); }
                if (content.Length > 16 * 1024 * 1024 || budget.Bytes + content.Length > 64 * 1024 * 1024) throw new InvalidDataException("The decoded attachment exceeds the remaining extraction budget.");
                budget.Bytes += content.Length;
                if (isMessage) { var child = Read(content, ct); await ExtractMessageAsync(content, child, blocks, warnings, budget, itemLocator, depth + 1, language, ct); continue; }
                if (extension is ".png" or ".jpg" or ".jpeg" or ".tif" or ".tiff" or ".bmp" or ".webp")
                {
                    if (++budget.OcrPages > 20) { budget.Partial = true; warnings.Add("Attachment OCR is limited to 20 images or scanned pages per message."); continue; }
                    var result = await NativeOcr.RecognizeImageAsync(content, language, ct); AddBlock(blocks, budget, result.Text, "attachment-ocr", itemLocator, attachment.FileName, confidence: result.Confidence, language: result.Language, provider: result.Provider); warnings.AddRange(result.Warnings ?? []); continue;
                }
                if (extension == ".pdf")
                {
                    var pdf = await Task.Run(() => new PdfDocumentFormat().Read(content), ct); warnings.AddRange(pdf.Warnings.Select(warning => attachment.FileName + ": " + warning)); using var ocrDocument = MiPdf.PdfDocument.Open(content);
                    foreach (var page in pdf.Structure["pages"]!.AsArray().OfType<JsonObject>())
                    {
                        ct.ThrowIfCancellationRequested(); var text = page.Text("text"); var number = page.Int("number");
                        if (!string.IsNullOrWhiteSpace(text)) AddBlock(blocks, budget, text, "attachment-text", itemLocator + ":page:" + number, attachment.FileName, number, mode: "embedded");
                        try
                        {
                            var analysis = PdfOcrExtraction.Analyze(ocrDocument.GetPage(number), number); if (!analysis.NeedsOcr) continue;
                            if (++budget.OcrPages > 20) { budget.Partial = true; warnings.Add("Attachment OCR is limited to 20 images, scanned pages or mixed pages per message."); continue; }
                            var recognized = await PdfRendering.RecognizePageAsync(content, number, language, ct); var supplement = PdfOcrExtraction.AdditionalWords(analysis, recognized);
                            warnings.AddRange(supplement.Result.Warnings ?? []);
                            if (!string.IsNullOrWhiteSpace(supplement.Result.Text)) AddBlock(blocks, budget, supplement.Result.Text, "attachment-ocr", itemLocator + ":page:" + number + ":ocr", attachment.FileName, number, supplement.Result.Confidence, supplement.Result.Language, supplement.Result.Provider, supplement.Mode);
                        }
                        catch (Exception error) when (error is DocumentOperationException or InvalidDataException or MiPdf.PdfException)
                        { budget.Partial = true; warnings.Add(attachment.FileName + ", page " + number + ": " + error.Message); }
                    }
                    continue;
                }
                if (extension == ".rtf" || attachment.ContentType is "application/rtf" or "text/rtf")
                { AddBlock(blocks, budget, NativeRtfImporter.ReadText(content, ct), "attachment-text", itemLocator, attachment.FileName); continue; }
                var kind = OfficePackageVariants.IsPackagePath(attachment.FileName) ? DocumentEngine.KindForPath(attachment.FileName) : "text"; string? sourceHash = null;
                if (!OfficePackageVariants.IsPackagePath(attachment.FileName) && LegacyOfficeImporter.Supports(attachment.FileName))
                {
                    var imported = await LegacyOfficeImporter.ConvertAsync(content, attachment.FileName, ct); sourceHash = imported.SourceHash; content = imported.Bytes; kind = imported.Kind;
                    warnings.AddRange(imported.Warnings.Select(warning => attachment.FileName + ": " + warning));
                }
                else if (SpreadsheetImportService.IsImportPath(attachment.FileName) && extension is not (".csv" or ".tsv"))
                {
                    sourceHash = Convert.ToHexStringLower(SHA256.HashData(content)); var imported = await Task.Run(() => SpreadsheetImportService.Convert(content, extension, ct), ct); content = imported.Bytes; kind = "sheets";
                    warnings.AddRange(imported.Warnings.Select(warning => attachment.FileName + ": " + warning));
                }
                IDocumentFormat format = kind switch { "docs" => new WordDocumentFormat(), "sheets" when extension is not (".csv" or ".tsv") => new SpreadsheetDocumentFormat(), "slides" => new PresentationDocumentFormat(), _ => new TextDocumentFormat("text") };
                var read = await Task.Run(() => format.Read(content), ct); var extracted = extension is ".html" or ".htm" || attachment.ContentType == "text/html" ? HtmlText(read.Text) : read.Text;
                var previousBlocks = blocks.Count; AddBlock(blocks, budget, extracted, "attachment-text", itemLocator, attachment.FileName, mode: sourceHash is null ? null : "native-import");
                if (sourceHash is not null && blocks.Count > previousBlocks) { blocks[^1]!["sourceSha256"] = sourceHash; blocks[^1]!["sourceFormat"] = extension.TrimStart('.'); }
                warnings.AddRange(read.Warnings.Select(warning => attachment.FileName + ": " + warning));
            }
            catch (Exception error) when (error is InvalidDataException or DocumentOperationException or NotSupportedException or ArgumentException or System.Xml.XmlException or DllNotFoundException)
            { budget.Partial = true; warnings.Add(attachment.FileName + ": " + error.Message); }
        }
    }
    private static void AddBlock(JsonArray blocks, AttachmentBudget budget, string text, string type, string locator, string? attachment = null, int? page = null, double? confidence = null, string? language = null, string? provider = null, string? mode = null)
    {
        var remaining = MaximumBodyCharacters - budget.Characters; if (remaining <= 0) { budget.Partial = true; return; }
        if (text.Length > remaining) { text = text[..remaining]; budget.Partial = true; }
        budget.Characters += text.Length;
        blocks.Add(new JsonObject { ["text"] = text, ["type"] = type, ["locator"] = locator, ["attachment"] = attachment, ["page"] = page, ["confidence"] = confidence, ["language"] = language, ["provider"] = provider, ["extractionMode"] = mode });
    }
}
