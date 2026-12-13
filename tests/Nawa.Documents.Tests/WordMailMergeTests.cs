using System.IO.Compression;
using System.Text;
using System.Text.Json.Nodes;
using System.Xml.Linq;
using ClosedXML.Excel;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Validation;
using Nawa.Core;
using Nawa.Core.Contracts;
using Nawa.Documents;
using ProEdit.Documents;
using SkiaSharp;

namespace Nawa.Documents.Tests;

public sealed class WordMailMergeTests : IDisposable
{
    private static readonly XNamespace W = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";
    private readonly string folder = Path.Combine(Path.GetTempPath(), "nawa-mailmerge-" + Guid.NewGuid().ToString("N"));
    public WordMailMergeTests() => Directory.CreateDirectory(folder);
    public void Dispose() => Directory.Delete(folder, true);
    private string FilePath(string name) => Path.Combine(folder, name);

    [Fact]
    public void CsvAndXlsxRecipientImportPreservesMultilingualTextQuotedLinesAndDisplayedValues()
    {
        var csv = Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes("Name,Message,Code\r\n日本語,\"Hello, العربية\nSecond line\",0012\r\n")).ToArray();
        var imported = NativeWordMailMerge.Import(csv, "recipients.csv"); var row = Assert.Single(imported.Records);
        Assert.Equal("日本語", row["Name"]); Assert.Equal("Hello, العربية\nSecond line", row["Message"]); Assert.Equal("0012", row["Code"]);
        using var book = new XLWorkbook(); var sheet = book.AddWorksheet("宛先"); sheet.Cell("A1").Value = "Name"; sheet.Cell("B1").Value = "Code";
        sheet.Cell("A2").Value = "العربية"; sheet.Cell("B2").Value = 12; sheet.Cell("B2").Style.NumberFormat.Format = "0000";
        using var output = new MemoryStream(); book.SaveAs(output); var xlsx = NativeWordMailMerge.Import(output.ToArray(), "list.xlsx", "宛先");
        Assert.Equal("0012", Assert.Single(xlsx.Records)["Code"]); Assert.Equal("宛先", xlsx.Sheet);
        Assert.Throws<ArgumentException>(() => NativeWordMailMerge.Import(Encoding.UTF8.GetBytes("Name,name\nA,B"), "list.csv"));
        Assert.Throws<ArgumentException>(() => NativeWordMailMerge.Import(Encoding.UTF8.GetBytes("A,B\n1,2,3"), "list.csv"));
    }

    [Fact]
    public void PreviewReplacesRealFieldsInBodyHeaderAndNotesPreservingStylesImagesAndOriginalBytes()
    {
        var source = Template(); var original = source.ToArray(); var result = NativeWordMailMerge.MergeOne(source, Record("日本語 العربية", "12.5"));
        var body = Xml(result, "word/document.xml"); Assert.Contains("日本語 العربية", body.ToString()); Assert.Contains("12.50", body.ToString());
        Assert.DoesNotContain(body.Descendants(W + "instrText"), text => text.Value.Contains("MERGEFIELD", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(body.Descendants(W + "r"), run => run.Element(W + "rPr")?.Element(W + "b") is not null && run.Descendants(W + "t").Any(text => text.Value == "日本語 العربية"));
        Assert.Contains("日本語 العربية", Xml(result, "word/header1.xml").ToString());
        Assert.Contains("日本語 العربية", Xml(result, "word/footnotes.xml").ToString());
        Assert.Contains("日本語 العربية", Xml(result, "word/comments.xml").ToString());
        Assert.Equal(original, source); Assert.Equal(Part(source, "media/image.png"), Part(result, "media/image.png")); AssertValid(result);
    }

    [Fact]
    public void CombinedOutputHasIndependentRecordsHeadersNotesCommentsAndValidDrawingIdentifiers()
    {
        var source = Template(); var rows = new WordRecipientTable(["Name", "Amount"], [Record("Alice", "1"), Record("日本語 العربية", "2")], []);
        var combined = NativeWordMailMerge.MergeCombined(source, rows); var xml = Xml(combined, "word/document.xml");
        Assert.Contains("Alice", xml.ToString()); Assert.Contains("日本語 العربية", xml.ToString()); Assert.Equal(2, xml.Descendants(W + "drawing").Count());
        Assert.Equal(2, xml.Descendants(W + "sectPr").Count());
        Assert.Equal(2, xml.Descendants(W + "footnoteReference").Select(element => (string?)element.Attribute(W + "id")).Distinct().Count());
        Assert.Equal(2, xml.Descendants(W + "commentReference").Select(element => (string?)element.Attribute(W + "id")).Distinct().Count());
        var bookmarks = xml.Descendants(W + "bookmarkStart").ToArray(); Assert.Equal(2, bookmarks.Select(element => (string?)element.Attribute(W + "name")).Distinct().Count());
        using var archive = new ZipArchive(new MemoryStream(combined, false));
        Assert.Equal(2, archive.Entries.Count(entry => entry.FullName.StartsWith("word/header", StringComparison.Ordinal) && entry.FullName.EndsWith(".xml", StringComparison.Ordinal)));
        Assert.Single(archive.Entries, entry => entry.FullName.StartsWith("media/", StringComparison.Ordinal));
        Assert.Equal(2, Xml(combined, "word/comments.xml").Root!.Elements(W + "comment").Count()); AssertValid(combined);
        using var pdf = UglyToad.PdfPig.PdfDocument.Open(NativeDocumentRenderer.RenderPdf("docs", combined, new()));
        Assert.True(pdf.NumberOfPages >= 2); Assert.Contains("Alice", pdf.GetPage(1).Text);
        Assert.Contains("日本語", string.Concat(pdf.GetPages().Skip(1).Select(page => page.Text)).Normalize(NormalizationForm.FormKC));
    }

    [Fact]
    public void IndividualOutputsAreRealDocxFilesWithSafeUniqueNamesAndNoTemplateMutation()
    {
        var source = Template(); var recipients = new WordRecipientTable(["Name", "Amount"], [Record("First", "1"), Record("Second", "2")], []);
        var bytes = NativeWordMailMerge.MergeArchive(source, recipients, "../../Report.docx");
        using var archive = new ZipArchive(new MemoryStream(bytes, false)); Assert.Equal(2, archive.Entries.Count);
        for (var index = 0; index < archive.Entries.Count; index++)
        {
            var entry = archive.Entries[index]; Assert.DoesNotContain('/', entry.FullName); Assert.EndsWith($"-{index + 1:D4}.docx", entry.FullName);
            using var input = entry.Open(); using var output = new MemoryStream(); input.CopyTo(output); AssertValid(output.ToArray());
            Assert.Contains(index == 0 ? "First" : "Second", Xml(output.ToArray(), "word/document.xml").ToString());
        }
    }

    [Fact]
    public void ComplexFieldBoundaryRunsKeepTheirOutsideTextAndBookmarkReferencesRemainPerRecord()
    {
        var source = EditPart(Template(), "word/document.xml", xml =>
        {
            var field = xml.Descendants(W + "fldSimple").First();
            field.ReplaceWith(new XElement(W + "r", new XElement(W + "t", "Before "), new XElement(W + "fldChar", new XAttribute(W + "fldCharType", "begin")), new XElement(W + "instrText", " MERGEFIELD ")),
                new XElement(W + "r", new XElement(W + "instrText", "Name"), new XElement(W + "fldChar", new XAttribute(W + "fldCharType", "separate")), new XElement(W + "t", "Cached")),
                new XElement(W + "r", new XElement(W + "fldChar", new XAttribute(W + "fldCharType", "end")), new XElement(W + "t", " After")));
            xml.Root!.Element(W + "body")!.Elements(W + "p").Last().Add(new XElement(W + "fldSimple", new XAttribute(W + "instr", " REF Recipient "), new XElement(W + "r", new XElement(W + "t", "Recipient reference"))));
        });
        var first = NativeWordMailMerge.MergeOne(source, Record("Alice", "1"));
        var text = string.Concat(Xml(first, "word/document.xml").Descendants(W + "t").Select(element => element.Value)); Assert.Contains("Before Alice After", text);
        var combined = NativeWordMailMerge.MergeCombined(source, new(["Name", "Amount"], [Record("Alice", "1"), Record("Second", "2")], []));
        var xml = Xml(combined, "word/document.xml"); var bookmarks = xml.Descendants(W + "bookmarkStart").Select(element => (string)element.Attribute(W + "name")!).ToArray();
        var references = xml.Descendants(W + "fldSimple").Select(element => (string?)element.Attribute(W + "instr")).Where(instruction => instruction?.Contains("REF", StringComparison.Ordinal) == true).ToArray();
        Assert.Equal(2, references.Length); Assert.Contains(bookmarks[0], references[0]); Assert.Contains(bookmarks[1], references[1]); Assert.All(bookmarks, name => Assert.InRange(name.Length, 1, 40)); AssertValid(combined);
    }

    [Fact]
    public void UnimplementedMergeRulesAreRejectedBeforeCachedConditionalResultsCanLeak()
    {
        var source = EditPart(Template(), "word/document.xml", xml => xml.Descendants(W + "fldSimple").First().SetAttributeValue(W + "instr", " IF Name = Alice \"Private Alice result\" \"Other result\" "));
        var error = Assert.Throws<DocumentOperationException>(() => NativeWordMailMerge.MergeOne(source, Record("Bob", "1")));
        Assert.Equal("MERGE_RULE_REVIEW", error.Code);
    }

    [Fact]
    public void MissingRecipientFieldsAndCancellationFailBeforeOutput()
    {
        var source = Template(); Assert.Throws<ArgumentException>(() => NativeWordMailMerge.MergeOne(source, new Dictionary<string, string> { ["Unknown"] = "X" }));
        using var cancellation = new CancellationTokenSource(); cancellation.Cancel();
        Assert.Throws<OperationCanceledException>(() => NativeWordMailMerge.MergeOne(source, Record("A", "1"), cancellation.Token));
    }

    [Fact]
    public async Task MailMergeApiPinsRevisionKeepsTemplateAndRefusesOpenOrExistingOutputPaths()
    {
        var templatePath = FilePath("Template.docx"); var source = Template(); await File.WriteAllBytesAsync(templatePath, source);
        await using var module = new DocumentModule(new NullNative(), new NawaEventBus());
        var opened = (await module.InvokeAsync("documents.open", new() { ["path"] = templatePath }))!.AsObject(); var id = opened["id"]!.GetValue<string>();
        var rows = new JsonArray(JsonSerializerRecord("First", "1"), JsonSerializerRecord("Second", "2"));
        var args = new JsonObject { ["id"] = id, ["path"] = FilePath("Merged.docx"), ["records"] = rows, ["mode"] = "combined" };
        Assert.Equal("REVISION_REQUIRED", (await Assert.ThrowsAsync<DocumentOperationException>(() => module.InvokeAsync("documents.mailmerge.export", args))).Code);
        args["expectedRevision"] = 99;
        Assert.Equal("STALE_REVISION", (await Assert.ThrowsAsync<DocumentOperationException>(() => module.InvokeAsync("documents.mailmerge.export", args))).Code);
        args["expectedRevision"] = 0; args["path"] = templatePath;
        await Assert.ThrowsAsync<IOException>(() => module.InvokeAsync("documents.mailmerge.export", args));
        args["path"] = FilePath("Merged.docx"); var result = await module.InvokeAsync("documents.mailmerge.export", args);
        Assert.True(result!["exported"]!.GetValue<bool>()); Assert.Equal(source, await File.ReadAllBytesAsync(templatePath));
        Assert.False((await module.InvokeAsync("documents.read", new() { ["id"] = id }))!["dirty"]!.GetValue<bool>());
        await Assert.ThrowsAsync<IOException>(() => module.InvokeAsync("documents.mailmerge.export", args));
    }
    private static Dictionary<string, string> Record(string name, string amount) => new(StringComparer.OrdinalIgnoreCase) { ["Name"] = name, ["Amount"] = amount };
    private static JsonObject JsonSerializerRecord(string name, string amount) => new() { ["Name"] = name, ["Amount"] = amount };
    private static ParagraphBlock Field(string name, string? format = null)
    {
        var paragraph = new ParagraphBlock(); paragraph.Inlines.Add(new FieldStartInline(" MERGEFIELD \"" + name + "\"" + (format ?? "")));
        paragraph.Inlines.Add(new FieldSeparatorInline()); paragraph.Inlines.Add(new RunInline("«" + name + "»", new TextStyleProperties { FontWeight = DocFontWeight.Bold })); paragraph.Inlines.Add(new FieldEndInline()); return paragraph;
    }
    private static byte[] Template()
    {
        var document = new Document(); document.Blocks.Clear(); var name = Field("Name"); name.Inlines.Insert(0, new BookmarkStartInline(1, "Recipient")); name.Inlines.Add(new BookmarkEndInline(1));
        name.Inlines.Insert(0, new CommentRangeStartInline(1)); name.Inlines.Add(new CommentRangeEndInline(1)); name.Inlines.Add(new CommentReferenceInline(1)); name.Inlines.Add(new FootnoteReferenceInline(1)); document.Blocks.Add(name);
        document.Blocks.Add(Field("Amount", " \\# \"0.00\""));
        using var bitmap = new SKBitmap(10, 10); bitmap.Erase(SKColors.Purple); using var encoded = bitmap.Encode(SKEncodedImageFormat.Png, 100); var picture = new ParagraphBlock(); picture.Inlines.Add(new ImageInline(encoded.ToArray(), 50, 50, "image/png")); document.Blocks.Add(picture);
        document.Header.IsDefined = true; document.Header.Blocks.Add(Field("Name")); var footnote = new FootnoteDefinition(1); footnote.Blocks.Add(Field("Name")); document.Footnotes.Add(1, footnote);
        var comment = new CommentDefinition(1) { Author = "Reviewer", Date = new DateTime(2026, 12, 12, 0, 0, 0, DateTimeKind.Utc), ThreadId = 1 }; comment.Blocks.Add(Field("Name")); document.Comments.Add(1, comment);
        return NativeWordDocumentCodec.Save(document);
    }
    private static byte[] Part(byte[] bytes, string path) { using var archive = new ZipArchive(new MemoryStream(bytes, false)); using var input = archive.GetEntry(path)!.Open(); using var output = new MemoryStream(); input.CopyTo(output); return output.ToArray(); }
    private static byte[] EditPart(byte[] bytes, string path, Action<XDocument> action)
    {
        using var memory = new MemoryStream(); memory.Write(bytes);
        using (var archive = new ZipArchive(memory, ZipArchiveMode.Update, true))
        {
            var entry = archive.GetEntry(path)!; XDocument xml; using (var input = entry.Open()) xml = XDocument.Load(input); action(xml); entry.Delete(); using var output = archive.CreateEntry(path).Open(); xml.Save(output);
        }
        return memory.ToArray();
    }
    private static XDocument Xml(byte[] bytes, string path) => XDocument.Load(new MemoryStream(Part(bytes, path), false));
    private static void AssertValid(byte[] bytes)
    { using var package = WordprocessingDocument.Open(new MemoryStream(bytes, false), false); var errors = new OpenXmlValidator(DocumentFormat.OpenXml.FileFormatVersions.Microsoft365).Validate(package).Select(error => error.Description + " " + error.Path?.XPath).Take(12).ToArray(); Assert.True(errors.Length == 0, string.Join('\n', errors)); }
    private sealed class NullNative : INativeHost
    { public Task<JsonNode?> InvokeAsync(string method, JsonObject args, CancellationToken cancellationToken = default) => Task.FromResult<JsonNode?>(null); }
}
