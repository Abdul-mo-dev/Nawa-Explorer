using System.IO.Compression;
using System.Text;
using System.Text.Json.Nodes;
using System.Xml.Linq;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Validation;
using Nawa.Core.Contracts;
using Nawa.Documents;
using PdfSharp.Pdf;
using PdfSharp.Pdf.IO;

namespace Nawa.Documents.Tests;

public sealed class DocumentEngineTests : IDisposable
{
    private readonly string folder = Path.Combine(Path.GetTempPath(), "nawa-managed-documents-" + Guid.NewGuid().ToString("N"));
    private readonly DocumentEngine engine = new();
    public DocumentEngineTests() => Directory.CreateDirectory(folder);
    public void Dispose() => Directory.Delete(folder, true);
    private string FilePath(string name) => Path.Combine(folder, name);
    private static JsonObject Arguments(string json) => (JsonObject)JsonNode.Parse(json)!;
    private static readonly XNamespace W = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";
    private static readonly XNamespace S = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";

    [Theory]
    [InlineData("docs", "docx")]
    [InlineData("sheets", "xlsx")]
    [InlineData("slides", "pptx")]
    public async Task CreatedOfficeFilesAreValidPackagesAndContainUnicode(string kind, string extension)
    {
        var path = FilePath("created." + extension);
        await using var session = await engine.CreateAsync(path, kind, "Nawa 日本語", "English 日本語 العربية");
        Assert.Contains("日本語", (await session.ReadAsync())["text"]!.GetValue<string>());
        using OpenXmlPackage package = kind switch { "docs" => WordprocessingDocument.Open(path, false), "sheets" => SpreadsheetDocument.Open(path, false), _ => PresentationDocument.Open(path, false) };
        var errors = new OpenXmlValidator().Validate(package).Select(x => x.Description + " at " + x.Path?.XPath).Take(10).ToArray();
        Assert.True(errors.Length == 0, string.Join('\n', errors));
        var hash = await File.ReadAllBytesAsync(path); var result = await session.SaveAsync();
        Assert.True(result["unchanged"]!.GetValue<bool>()); Assert.Equal(hash, await File.ReadAllBytesAsync(path));
    }

    [Fact]
    public async Task WordRunReplacementPreservesOtherPartsFormattingAndUndo()
    {
        var path = FilePath("preserve.docx"); await using (var original = await engine.CreateAsync(path, "docs", content: "Old title\nSecond paragraph")) { }
        var media = new byte[] { 1, 3, 5, 7, 9 };
        PatchArchive(path, parts =>
        {
            var document = ReadXml(parts["word/document.xml"]); var paragraph = document.Descendants(W + "p").First();
            paragraph.ReplaceNodes(new XElement(W + "pPr", new XElement(W + "jc", new XAttribute(W + "val", "right"))), new XElement(W + "r", new XElement(W + "rPr", new XElement(W + "b")), new XElement(W + "t", "Old ")), new XElement(W + "r", new XElement(W + "t", "title")));
            parts["word/document.xml"] = Encoding.UTF8.GetBytes(document.ToString()); parts["customData/unknown.bin"] = media;
        });
        await using var session = await engine.OpenAsync(path); var before = await File.ReadAllBytesAsync(path);
        await session.ExecuteAsync("replace_text", Arguments("""{"find":"Old title","replace":"新しい العربية"}"""));
        Assert.True(session.Dirty); Assert.Equal(before, await File.ReadAllBytesAsync(path));
        var snapshot = await session.ReadAsync(); Assert.Contains("新しい العربية", snapshot["text"]!.GetValue<string>());
        Assert.True(snapshot["structure"]!["paragraphs"]![0]!["runs"]![0]!["bold"]!.GetValue<bool>());
        Assert.Equal("right", snapshot["structure"]!["paragraphs"]![0]!["alignment"]!.GetValue<string>());
        await session.UndoAsync(); Assert.False(session.Dirty); await session.UndoAsync(true); Assert.True(session.Dirty);
        await session.SaveAsync(); Assert.Equal(media, ReadArchive(path)["customData/unknown.bin"]);
        await using var reopened = await engine.OpenAsync(path); Assert.Contains("新しい العربية", (await reopened.ReadAsync())["text"]!.GetValue<string>());
    }

    [Fact]
    public async Task WordParagraphFormattingAndTablesProduceValidXml()
    {
        var path = FilePath("table.docx"); await using var session = await engine.CreateAsync(path, "docs", content: "Heading");
        await session.ExecuteAsync("format_paragraph", Arguments("""{"paragraphId":"p:0","alignment":"center","bold":true,"fontSize":18}"""));
        await session.ExecuteAsync("append_paragraph", Arguments("""{"text":"日本語 العربية"}"""));
        await session.ExecuteAsync("insert_table", Arguments("""{"rows":[["Name","Value"],["Nawa","42"]]}"""));
        await session.SaveAsync(); using var document = WordprocessingDocument.Open(path, false);
        Assert.Empty(new OpenXmlValidator().Validate(document));
        Assert.Contains("42", (await session.ReadAsync())["text"]!.GetValue<string>());
    }

    [Fact]
    public async Task WordLineBreaksAndRunPropertiesRemainSchemaValid()
    {
        var path = FilePath("line-breaks.docx"); await using var session = await engine.CreateAsync(path, "docs", content: "Initial");
        await session.ExecuteAsync("format_paragraph", Arguments("""{"paragraphId":"p:0","fontSize":20}"""));
        await session.ExecuteAsync("format_paragraph", Arguments("""{"paragraphId":"p:0","bold":true,"italic":true}"""));
        await session.ExecuteAsync("set_paragraph_text", Arguments("""{"paragraphId":"p:0","text":"First line\nSecond line"}"""));
        Assert.Equal("First line\nSecond line", (await session.ReadAsync())["text"]!.GetValue<string>());
        var noMatch = await session.ExecuteAsync("replace_text", Arguments("""{"find":"lineSecond","replace":"wrong"}""")); Assert.Equal(0, noMatch["changes"]!.GetValue<int>());
        await session.SaveAsync(); using var document = WordprocessingDocument.Open(path, false); Assert.Empty(new OpenXmlValidator().Validate(document));
    }

    [Fact]
    public async Task WorkbookCellEditsRecalculateFormulaCachesAndRejectPartialBatches()
    {
        var path = FilePath("cells.xlsx"); await using var session = await engine.CreateAsync(path, "sheets");
        await session.ExecuteAsync("set_cells", Arguments("""{"sheetId":"1","cells":[{"address":"A1","value":"Revenue"},{"address":"B1","value":12.5},{"address":"B2","formula":"=B1*2"},{"address":"A2","value":"日本語 العربية"}]}"""));
        var before = await session.BytesAsync();
        await Assert.ThrowsAsync<ArgumentException>(() => session.ExecuteAsync("set_cells", Arguments("""{"sheetId":"1","cells":[{"address":"A1","value":"Do not commit"},{"address":"XFE1","value":4}]}""")));
        Assert.Equal(before, await session.BytesAsync());
        await session.ExecuteAsync("add_sheet", Arguments("""{"name":"Forecast"}"""));
        await session.ExecuteAsync("rename_sheet", Arguments("""{"sheetId":"1","name":"Renamed"}"""));
        await session.SaveAsync(); using var workbook = SpreadsheetDocument.Open(path, false); Assert.Empty(new OpenXmlValidator().Validate(workbook));
        var parts = ReadArchive(path); var sheet = ReadXml(parts["xl/worksheets/sheet1.xml"]);
        Assert.Equal("25", sheet.Descendants(S + "c").Single(x => (string?)x.Attribute("r") == "B2").Element(S + "v")?.Value);
        var read = await session.ReadAsync(); Assert.Equal(2, read["structure"]!["sheets"]!.AsArray().Count); Assert.Contains("日本語 العربية", read["text"]!.GetValue<string>());
    }

    [Fact]
    public async Task WorkbookProtectionAndArrayFormulaRangesRejectWrites()
    {
        var path = FilePath("array.xlsx"); await using (var created = await engine.CreateAsync(path, "sheets", content: "1\t2")) { }
        PatchArchive(path, parts =>
        {
            var xml = ReadXml(parts["xl/worksheets/sheet1.xml"]); var first = xml.Descendants(S + "c").First(); first.Attribute("t")?.Remove(); first.RemoveNodes();
            first.Add(new XElement(S + "f", new XAttribute("t", "array"), new XAttribute("ref", "A1:B1"), "{1,2}")); parts["xl/worksheets/sheet1.xml"] = Encoding.UTF8.GetBytes(xml.ToString());
        });
        await using (var session = await engine.OpenAsync(path))
        {
            var rejected = await Assert.ThrowsAsync<DocumentOperationException>(() => session.ExecuteAsync("set_cell", Arguments("""{"sheetId":"1","address":"B1","value":5}"""))); Assert.Equal("UNSUPPORTED_FORMULA", rejected.Code); Assert.False(session.Dirty);
        }
        PatchArchive(path, parts =>
        {
            var xml = ReadXml(parts["xl/worksheets/sheet1.xml"]); xml.Root!.Add(new XElement(S + "sheetProtection", new XAttribute("sheet", "1"))); parts["xl/worksheets/sheet1.xml"] = Encoding.UTF8.GetBytes(xml.ToString());
        });
        await using var protectedSession = await engine.OpenAsync(path);
        var protectedError = await Assert.ThrowsAsync<DocumentOperationException>(() => protectedSession.ExecuteAsync("set_cell", Arguments("""{"sheetId":"1","address":"C1","value":5}"""))); Assert.Equal("PROTECTED_DOCUMENT", protectedError.Code);
    }

    [Fact]
    public async Task PowerPointEditsTextAndReordersSlidesWithoutReplacingOtherParts()
    {
        var path = FilePath("slides.pptx"); await using (var created = await engine.CreateAsync(path, "slides", "Original", "Body")) { }
        PatchArchive(path, parts => parts["customData/retained.bin"] = [2, 4, 6]);
        await using var session = await engine.OpenAsync(path);
        await session.ExecuteAsync("set_slide_text", Arguments("""{"slideId":"256","shapeId":"2","text":"日本語 العربية"}"""));
        await session.ExecuteAsync("add_slide", Arguments("""{"title":"Second","text":"More content"}"""));
        await session.ExecuteAsync("move_slide", Arguments("""{"slideId":"256","index":1}"""));
        await session.SaveAsync();
        var read = await session.ReadAsync(); Assert.Equal("256", read["structure"]!["slides"]![1]!["id"]!.GetValue<string>());
        Assert.Contains("日本語 العربية", read["text"]!.GetValue<string>()); Assert.Equal(new byte[] { 2, 4, 6 }, ReadArchive(path)["customData/retained.bin"]);
        using var presentation = PresentationDocument.Open(path, false); Assert.Empty(new OpenXmlValidator().Validate(presentation));
    }

    [Fact]
    public async Task PdfCreatesExtractsAndPersistsUnicodeNotesAndRotation()
    {
        var path = FilePath("notes.pdf"); await using var session = await engine.CreateAsync(path, "pdf", "PDF test", "Nawa PDF evidence\nSecond line");
        Assert.Contains("Nawa PDF evidence", (await session.ReadAsync())["text"]!.GetValue<string>());
        await session.ExecuteAsync("add_annotation", Arguments("""{"page":1,"text":"日本語 العربية","x":36,"y":700,"width":24,"height":24}"""));
        var beforeSave = await session.ReadAsync(); Assert.Equal("日本語 العربية", beforeSave["structure"]!["pages"]![0]!["annotations"]![0]!["text"]!.GetValue<string>());
        await session.ExecuteAsync("rotate_page", Arguments("""{"page":1,"degrees":90}""")); await session.SaveAsync();
        using var pdf = PdfReader.Open(path, PdfDocumentOpenMode.Import); Assert.Equal(90, pdf.Pages[0].Rotate); Assert.Equal("日本語 العربية", pdf.Pages[0].Annotations[0].Contents);
        Assert.Contains("Nawa PDF evidence", (await engine.ExtractAsync(path))["text"]!.GetValue<string>());
        await session.ExecuteAsync("delete_annotation", new JsonObject { ["page"] = 1, ["annotationId"] = beforeSave["structure"]!["pages"]![0]!["annotations"]![0]!["id"]!.DeepClone() });
        await session.ExecuteAsync("add_blank_page", new JsonObject()); Assert.Equal(2, (await session.ReadAsync())["structure"]!["pages"]!.AsArray().Count);
        Assert.Empty((await session.ReadAsync())["structure"]!["pages"]![0]!["annotations"]!.AsArray());
        var unsupported = await Assert.ThrowsAsync<DocumentOperationException>(() => session.ExecuteAsync("redact", new JsonObject())); Assert.Equal("UNSUPPORTED_OPERATION", unsupported.Code);
    }

    [Theory]
    [InlineData("markdown", "md")]
    [InlineData("html", "html")]
    [InlineData("text", "txt")]
    public async Task SourceEditingPreservesEncodingAndExactUnicode(string kind, string extension)
    {
        var path = FilePath("source." + extension); var encoding = new UnicodeEncoding(false, true, true); var original = "日本語\r\nالعربية\r\n";
        await File.WriteAllBytesAsync(path, [.. encoding.GetPreamble(), .. encoding.GetBytes(original)]);
        await using var session = await engine.OpenAsync(path); Assert.Equal(kind, session.Kind);
        await session.ExecuteAsync("set_content", new JsonObject { ["content"] = original + "New line" }); await session.SaveAsync();
        Assert.Equal(new byte[] { 255, 254 }, (await File.ReadAllBytesAsync(path))[..2]);
        Assert.Equal(original + "New line", (await session.ReadAsync())["text"]!.GetValue<string>());
    }

    [Fact]
    public async Task ExternalModificationStaleEditsAndDirtyCloseNeverDiscardContent()
    {
        var path = FilePath("conflict.md"); await using var session = await engine.CreateAsync(path, "markdown", content: "Original");
        await session.ExecuteAsync("set_content", new JsonObject { ["content"] = "Unsaved change" }, 0);
        var stale = await Assert.ThrowsAsync<DocumentOperationException>(() => session.ExecuteAsync("set_content", new JsonObject { ["content"] = "Stale" }, 0)); Assert.Equal("STALE_REVISION", stale.Code);
        Assert.False(await session.TryCloseAsync()); await File.WriteAllTextAsync(path, "External edit");
        var conflict = await Assert.ThrowsAsync<DocumentOperationException>(() => session.SaveAsync()); Assert.Equal("FILE_CHANGED", conflict.Code);
        Assert.Equal("External edit", await File.ReadAllTextAsync(path)); Assert.Equal("Unsaved change", (await session.ReadAsync())["text"]!.GetValue<string>());
        var copy = FilePath("saved-copy.md"); await session.SaveAsync(copy); Assert.Equal("Unsaved change", await File.ReadAllTextAsync(copy)); Assert.True(await session.TryCloseAsync());
    }

    [Fact]
    public async Task SignedOfficePackagesAreReadOnlyAndUnknownFormatsFailExplicitly()
    {
        var path = FilePath("signed.docx"); await using (var created = await engine.CreateAsync(path, "docs", content: "Keep signature")) { }
        PatchArchive(path, parts => parts["_xmlsignatures/origin.sigs"] = Encoding.UTF8.GetBytes("signature marker"));
        var signedBytes = await File.ReadAllBytesAsync(path);
        await using var session = await engine.OpenAsync(path); Assert.False((await session.ReadAsync())["canSave"]!.GetValue<bool>());
        var readOnly = await Assert.ThrowsAsync<DocumentOperationException>(() => session.ExecuteAsync("append_paragraph", new JsonObject { ["text"] = "No" }));
        Assert.Equal("READ_ONLY", readOnly.Code);
        Assert.Equal("READ_ONLY", (await Assert.ThrowsAsync<DocumentOperationException>(() => session.SaveAsync())).Code);
        Assert.False(session.Dirty); Assert.Equal(signedBytes, await session.BytesAsync()); Assert.Equal(signedBytes, await File.ReadAllBytesAsync(path));

        Assert.Equal("docs", DocumentEngine.KindForPath("legacy.doc"));
        var unsupported = Assert.Throws<DocumentOperationException>(() => DocumentEngine.KindForPath("archive.zip"));
        Assert.Equal("UNSUPPORTED_FORMAT", unsupported.Code);
        var unknownPath = FilePath("unknown.nawa-binary"); byte[] unknownBytes = [78, 65, 87, 65, 0, 1, 2, 3];
        await File.WriteAllBytesAsync(unknownPath, unknownBytes);
        var binary = await Assert.ThrowsAsync<DocumentOperationException>(() => engine.OpenAsync(unknownPath));
        Assert.Equal("BINARY_FILE", binary.Code); Assert.Equal(unknownBytes, await File.ReadAllBytesAsync(unknownPath));


    }

    [Fact]
    public async Task ModuleExposesUnsavedBytesEventsAndBothDocumentIdAliases()
    {
        var bus = new NawaEventBus(); var events = new List<string>(); bus.Published += item => events.Add(item.Type);
        await using var module = new DocumentModule(new NoNativeHost(), bus);
        var created = await module.InvokeAsync("documents.new", new JsonObject { ["path"] = FilePath("module.md"), ["kind"] = "markdown" }); var id = created!["id"]!.GetValue<string>();
        await module.InvokeAsync("documents.execute", new JsonObject { ["documentId"] = id, ["operation"] = "set_content", ["args"] = new JsonObject { ["content"] = "Current unsaved text" } });
        var read = await module.InvokeAsync("documents.read", new JsonObject { ["id"] = id }); Assert.True(read!["dirty"]!.GetValue<bool>());
        var bytes = await module.InvokeAsync("documents.bytes", new JsonObject { ["id"] = id }); Assert.Equal("Current unsaved text", Encoding.UTF8.GetString(Convert.FromBase64String(bytes!["base64"]!.GetValue<string>())));
        var close = await module.InvokeAsync("documents.close", new JsonObject { ["id"] = id }); Assert.True(close!["requiresConfirmation"]!.GetValue<bool>());
        Assert.Contains("document.changed", events); Assert.Contains("documents.changed", events);
        await module.InvokeAsync("documents.save", new JsonObject { ["id"] = id });
        Assert.True((await module.InvokeAsync("documents.close", new JsonObject { ["id"] = id }))!["closed"]!.GetValue<bool>());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ACloseDecisionCannotDiscardAnEditMadeAfterItsReviewedRevision(bool discard)
    {
        var path = FilePath("close-race.txt"); await File.WriteAllTextAsync(path, "Saved contents");
        await using var module = new DocumentModule(new NoNativeHost(), new());
        var opened = await module.InvokeAsync("documents.open", new JsonObject { ["path"] = path }); var id = opened!["id"]!.GetValue<string>();
        await module.InvokeAsync("documents.execute", new JsonObject { ["id"] = id, ["operation"] = "set_content", ["args"] = new JsonObject { ["content"] = "Reviewed draft" } });
        var reviewed = await module.InvokeAsync("documents.read", new JsonObject { ["id"] = id });
        var reviewedRevision = reviewed!["revision"]!.GetValue<long>();

        // An approved background document edit can finish while a close dialog is open.
        await module.InvokeAsync("documents.execute", new JsonObject { ["id"] = id, ["operation"] = "set_content", ["args"] = new JsonObject { ["content"] = "Newer background edit" } });
        var error = await Assert.ThrowsAsync<DocumentOperationException>(() => module.InvokeAsync("documents.close", new JsonObject { ["documentId"] = id, ["discard"] = discard, ["expectedRevision"] = reviewedRevision }));
        Assert.Equal("STALE_REVISION", error.Code);
        var stillOpen = await module.InvokeAsync("documents.read", new JsonObject { ["id"] = id });
        Assert.Equal("Newer background edit", stillOpen!["text"]!.GetValue<string>());
        Assert.True(stillOpen["dirty"]!.GetValue<bool>()); Assert.True(stillOpen["canUndo"]!.GetValue<bool>());
        Assert.Single((await module.InvokeAsync("documents.list", new JsonObject()))!.AsArray());
        Assert.Equal("Saved contents", await File.ReadAllTextAsync(path));

        // The rejected close must retain the undo history as well as the contents.
        await module.InvokeAsync("documents.undo", new JsonObject { ["id"] = id });
        var current = await module.InvokeAsync("documents.read", new JsonObject { ["id"] = id });
        Assert.Equal("Reviewed draft", current!["text"]!.GetValue<string>());
        var guarded = await module.InvokeAsync("documents.close", new JsonObject { ["id"] = id, ["expectedRevision"] = current["revision"]!.DeepClone() });
        Assert.True(guarded!["requiresConfirmation"]!.GetValue<bool>());
        var closed = await module.InvokeAsync("documents.close", new JsonObject { ["id"] = id, ["discard"] = true, ["expectedRevision"] = current["revision"]!.DeepClone() });
        Assert.True(closed!["closed"]!.GetValue<bool>());
        Assert.Equal("Saved contents", await File.ReadAllTextAsync(path));
    }

    [Fact]
    public async Task DiscardRequiresAnExplicitNumericRevisionAndIntegerEditsCannotBypassTheGuard()
    {
        var path = FilePath("revision-validation.txt"); await File.WriteAllTextAsync(path, "Saved contents");
        await using var module = new DocumentModule(new NoNativeHost(), new());
        var opened = await module.InvokeAsync("documents.open", new JsonObject { ["path"] = path }); var id = opened!["id"]!.GetValue<string>();
        await module.InvokeAsync("documents.execute", new JsonObject { ["id"] = id, ["operation"] = "set_content", ["expectedRevision"] = 0, ["args"] = new JsonObject { ["content"] = "Current draft" } });
        var missing = await Assert.ThrowsAsync<DocumentOperationException>(() => module.InvokeAsync("documents.close", new JsonObject { ["id"] = id, ["discard"] = true })); Assert.Equal("REVISION_REQUIRED", missing.Code);
        await Assert.ThrowsAsync<ArgumentException>(() => module.InvokeAsync("documents.close", new JsonObject { ["id"] = id, ["discard"] = true, ["expectedRevision"] = "1" }));
        await Assert.ThrowsAsync<ArgumentException>(() => module.InvokeAsync("documents.close", new JsonObject { ["id"] = id, ["discard"] = true, ["expectedRevision"] = -1 }));
        var stale = await Assert.ThrowsAsync<DocumentOperationException>(() => module.InvokeAsync("documents.execute", new JsonObject { ["id"] = id, ["operation"] = "set_content", ["expectedRevision"] = 0, ["args"] = new JsonObject { ["content"] = "Stale replacement" } })); Assert.Equal("STALE_REVISION", stale.Code);
        var stillOpen = await module.InvokeAsync("documents.read", new JsonObject { ["id"] = id });
        Assert.Equal("Current draft", stillOpen!["text"]!.GetValue<string>());
        Assert.Equal("Saved contents", await File.ReadAllTextAsync(path));
        Assert.True((await module.InvokeAsync("documents.close", new JsonObject { ["id"] = id, ["discard"] = true, ["expectedRevision"] = 1 }))!["closed"]!.GetValue<bool>());
    }

    private sealed class NoNativeHost : INativeHost { public Task<JsonNode?> InvokeAsync(string operation, JsonObject args, CancellationToken ct = default) => throw new NotSupportedException(operation); }
    private static Dictionary<string, byte[]> ReadArchive(string path)
    {
        using var zip = ZipFile.OpenRead(path); return zip.Entries.ToDictionary(entry => entry.FullName, entry => { using var input = entry.Open(); using var output = new MemoryStream(); input.CopyTo(output); return output.ToArray(); });
    }
    private static void PatchArchive(string path, Action<Dictionary<string, byte[]>> patch)
    {
        var parts = ReadArchive(path); patch(parts);
        var types = ReadXml(parts["[Content_Types].xml"]); XNamespace ns = "http://schemas.openxmlformats.org/package/2006/content-types";
        foreach (var extension in new[] { "bin", "sigs" }) if (!types.Root!.Elements().Any(x => (string?)x.Attribute("Extension") == extension)) types.Root.Add(new XElement(ns + "Default", new XAttribute("Extension", extension), new XAttribute("ContentType", "application/octet-stream")));
        parts["[Content_Types].xml"] = Encoding.UTF8.GetBytes(types.ToString());
        using var file = new FileStream(path, FileMode.Create); using var zip = new ZipArchive(file, ZipArchiveMode.Create);
        foreach (var (name, data) in parts) { using var entry = zip.CreateEntry(name).Open(); entry.Write(data); }
    }
    private static XDocument ReadXml(byte[] bytes) { using var memory = new MemoryStream(bytes); return XDocument.Load(memory); }
}
