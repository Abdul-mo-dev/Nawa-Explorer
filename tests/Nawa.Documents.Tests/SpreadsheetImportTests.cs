using System.IO.Compression;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json.Nodes;
using System.Xml.Linq;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Validation;

namespace Nawa.Documents.Tests;

public sealed class SpreadsheetImportTests : IDisposable
{
    private readonly string folder = Path.Combine(Path.GetTempPath(), "nawa-spreadsheet-import-" + Guid.NewGuid().ToString("N"));
    private readonly DocumentEngine engine = new();
    public SpreadsheetImportTests() => Directory.CreateDirectory(folder);
    public void Dispose() => Directory.Delete(folder, true);
    private static string Fixture(string name, [CallerFilePath] string source = "") => Path.Combine(Path.GetDirectoryName(source)!, "Fixtures", "Spreadsheet", name);
    private async Task<DocumentSession> OpenResult(SpreadsheetImportResult result, string name)
    { var path = Path.Combine(folder, name + ".xlsx"); await File.WriteAllBytesAsync(path, result.Bytes); return await engine.OpenAsync(path); }
    private static JsonObject Sheet(JsonObject snapshot, string name) => snapshot["structure"]!["sheets"]!.AsArray().OfType<JsonObject>().Single(s => s["name"]!.ToString() == name);
    private static JsonObject Cell(JsonObject sheet, string address) => sheet["cells"]!.AsArray().OfType<JsonObject>().Single(c => c["address"]!.ToString() == address);
    private static void Valid(byte[] bytes)
    { using var memory = new MemoryStream(bytes); using var document = SpreadsheetDocument.Open(memory, false); var errors = new OpenXmlValidator().Validate(document).Take(10).Select(e => e.Description + " at " + e.Path?.XPath).ToArray(); Assert.True(errors.Length == 0, string.Join('\n', errors)); }
    [Fact]
    public async Task GenuineBinaryXlsPreservesUnicodeTypesAndCachedFormulaValuesWithoutChangingSource()
    {
        var source = Fixture("binary.xls"); var original = await File.ReadAllBytesAsync(source); var result = await SpreadsheetImportService.ConvertAsync(source);
        Assert.Equal(original, await File.ReadAllBytesAsync(source)); Assert.Equal("xls", result.SourceFormat); Assert.Null(result.FormulasAsValues); Assert.Contains(result.Warnings, w => w.Contains("saved calculated values", StringComparison.Ordinal)); Valid(result.Bytes);
        await using var converted = await OpenResult(result, "xls"); var sheet = Sheet(await converted.ReadAsync(), "Inventory");
        Assert.Equal("00123", Cell(sheet, "A2")["value"]!.GetValue<string>()); Assert.Equal("日本語", Cell(sheet, "A3")["value"]!.GetValue<string>()); Assert.Equal("مرحبا بالعالم", Cell(sheet, "C3")["value"]!.GetValue<string>());
        Assert.Equal("=1+1", Cell(sheet, "C4")["value"]!.GetValue<string>()); Assert.Null(Cell(sheet, "C4")["formula"]); Assert.Equal(22.5m, Cell(sheet, "B5")["value"]!.GetValue<decimal>());
        await converted.ExecuteAsync("set_cell", new() { ["sheetId"] = sheet["id"]!.DeepClone(), ["address"] = "B2", ["value"] = 50 }); await converted.SaveAsync(); Assert.Equal(original, await File.ReadAllBytesAsync(source));
    }
    [Theory]
    [InlineData("any_sheets.xlsb")]
    [InlineData("date_1904.xlsb")]
    public async Task GenuineXlsbImportsToValidEditableXlsx(string filename)
    {
        var original = await File.ReadAllBytesAsync(Fixture(filename)); var result = SpreadsheetImportService.Convert(original, "xlsb"); Assert.True(result.Sheets > 0); Assert.True(result.Cells > 0); Valid(result.Bytes);
        await using var session = await OpenResult(result, filename); var snapshot = await session.ReadAsync(); Assert.Equal(result.Sheets, snapshot["structure"]!["sheets"]!.AsArray().Count);
        if (filename == "date_1904.xlsb")
        {
            var all = snapshot["structure"]!["sheets"]!.AsArray().OfType<JsonObject>().SelectMany(s => s["cells"]!.AsArray().OfType<JsonObject>()).ToArray();
            Assert.Contains(all, c => c["style"]?["numberFormat"]?.ToString().Contains('y') == true && c["formattedValue"]!.ToString().Length > 4);
            using var stream = new MemoryStream(result.Bytes); using var workbook = new ClosedXML.Excel.XLWorkbook(stream); Assert.False(workbook.Use1904DateSystem);
            using var binary = ExcelDataReader.ExcelReaderFactory.CreateReader(new MemoryStream(original)); var dates = 0;
            do { var row = 0; while (binary.Read()) { row++; for (var column = 0; column < binary.FieldCount; column++) if (binary.GetValue(column) is DateTime date) { dates++; Assert.Equal(date, workbook.Worksheet(binary.Name).Cell(row, column + 1).GetDateTime()); } } } while (binary.NextResult());
            Assert.True(dates > 0);
        }
        var first = snapshot["structure"]!["sheets"]![0]!["id"]!.DeepClone(); await session.ExecuteAsync("set_cell", new() { ["sheetId"] = first, ["address"] = "Z1", ["value"] = "native edit" }); Assert.True(session.Dirty);
    }
    [Fact]
    public async Task OdsConvertsLocalAndCrossSheetFormulasAndReportsOnlyUnsupportedFallback()
    {
        var source = Fixture("basic.ods"); var original = await File.ReadAllBytesAsync(source); var result = await SpreadsheetImportService.ConvertAsync(source);
        Assert.Equal(2, result.Sheets); Assert.Equal(1, result.FormulasAsValues); Assert.Equal(original, await File.ReadAllBytesAsync(source)); Valid(result.Bytes);
        await using var session = await OpenResult(result, "ods"); var sheet = Sheet(await session.ReadAsync(), "Data");
        Assert.Equal("SUM(A1:B1)", Cell(sheet, "C1")["formula"]!.GetValue<string>()); Assert.Equal(30d, Cell(sheet, "C1")["value"]!.GetValue<double>());
        Assert.Equal(7d, Cell(sheet, "B2")["value"]!.GetValue<double>()); Assert.Contains("Other Sheet", Cell(sheet, "B2")["formula"]!.ToString());
        Assert.Equal(42m, Cell(sheet, "C2")["value"]!.GetValue<decimal>()); Assert.Null(Cell(sheet, "C2")["formula"]);
        Assert.Equal("a;[.B1]", Cell(sheet, "A3")["value"]!.GetValue<string>()); Assert.Equal("2024-01-02 00:00:00", Cell(sheet, "A2")["formattedValue"]!.GetValue<string>());
        await session.ExecuteAsync("set_cell", new() { ["sheetId"] = sheet["id"]!.DeepClone(), ["address"] = "A1", ["value"] = 50 }); Assert.Equal(70d, Cell(Sheet(await session.ReadAsync(), "Data"), "C1")["value"]!.GetValue<double>());
    }
    [Fact]
    public void OdsRejectsRepeatExpansionDtdEncryptionAndInvalidMetadata()
    {
        var source = File.ReadAllBytes(Fixture("basic.ods"));
        byte[] Change(string part, Func<string, string> edit) => Patch(source, parts => parts[part] = Encoding.UTF8.GetBytes(edit(Encoding.UTF8.GetString(parts[part]))));
        var huge = Change("content.xml", text => text.Replace("<table:table-row>", "<table:table-row table:number-rows-repeated=\"1048576\">", StringComparison.Ordinal));
        Assert.Equal("IMPORT_LIMIT", Assert.Throws<DocumentOperationException>(() => SpreadsheetImportService.Convert(huge, "ods")).Code);
        var dtd = Change("content.xml", text => text.Replace("<office:document-content", "<!DOCTYPE x [<!ENTITY bad 'boom'>]><office:document-content", StringComparison.Ordinal)); Assert.Throws<System.Xml.XmlException>(() => SpreadsheetImportService.Convert(dtd, "ods"));
        var encrypted = Change("META-INF/manifest.xml", text => text.Replace("</manifest:manifest>", "<manifest:encryption-data/></manifest:manifest>", StringComparison.Ordinal)); Assert.Equal("ENCRYPTED_DOCUMENT", Assert.Throws<DocumentOperationException>(() => SpreadsheetImportService.Convert(encrypted, "ods")).Code);
        var mismatch = Patch(source, parts => parts["mimetype"] = Encoding.ASCII.GetBytes("application/vnd.oasis.opendocument.text")); Assert.Throws<InvalidDataException>(() => SpreadsheetImportService.Convert(mismatch, "ods"));
    }
    [Theory]
    [InlineData("basic.ods", "ods", "content.xml")]
    [InlineData("any_sheets.xlsb", "xlsb", "unrelated/extra.bin")]
    public void ImportRejectsForgedZipLengthBeforeParsingRetainedOrUnretainedParts(string fixture,string format,string part)
    {
        var source = File.ReadAllBytes(Fixture(fixture));
        if (part.EndsWith(".bin",StringComparison.Ordinal)) source = Patch(source,parts => parts[part] = new byte[131072]);
        var forged = ForgeLength(source,part);
        Assert.Throws<InvalidDataException>(() => SpreadsheetImportService.Convert(forged,format));
    }
    [Fact]
    public async Task ModernWorkbookOpenRejectsAnExtraPartWithForgedExpandedLength()
    {
        var path = Path.Combine(folder,"forged-length.xlsx"); await using (var document = await engine.CreateAsync(path,"sheets",content:"5")) { }
        var source = Patch(await File.ReadAllBytesAsync(path),parts => parts["custom/extra.bin"] = new byte[131072]);
        await File.WriteAllBytesAsync(path,ForgeLength(source,"custom/extra.bin"));
        await Assert.ThrowsAsync<InvalidDataException>(() => engine.OpenAsync(path));
    }
    [Fact]
    public async Task DelimitedImportHonorsBomQuotesLeadingZerosAndLiteralFormulas()
    {
        var text = "Name\tValue\tNote\r\n00123\t12.5\t\"日本語\nالعربية\"\r\nformula\t2\t=1+1"; var encoding = new UnicodeEncoding(false, true); var bytes = encoding.GetPreamble().Concat(encoding.GetBytes(text)).ToArray();
        var result = SpreadsheetImportService.Convert(bytes, "tsv"); Valid(result.Bytes); await using var session = await OpenResult(result, "tsv"); var sheet = Sheet(await session.ReadAsync(), "Sheet1");
        Assert.Equal("00123", Cell(sheet, "A2")["value"]!.GetValue<string>()); Assert.Equal("日本語\nالعربية", Cell(sheet, "C2")["value"]!.GetValue<string>()); Assert.Null(Cell(sheet, "C3")["formula"]); Assert.Equal("=1+1", Cell(sheet, "C3")["value"]!.GetValue<string>());
    }
    [Fact]
    public async Task TemplateAndMacroSaveTypesPreserveUntouchedVbaAndRefuseSilentMacroLoss()
    {
        var path = Path.Combine(folder, "template.xlsx"); await using var created = await engine.CreateAsync(path, "sheets", content: "template"); var original = await created.BytesAsync();
        var template = SpreadsheetPackageVariants.PrepareSave(original, "book.xltx"); Assert.Equal(".xltx", SpreadsheetPackageVariants.InspectPackageType(template)); Valid(template);
        var macro = SpreadsheetPackageVariants.PrepareSave(template, "book.xlsm");
        macro = Patch(macro, parts =>
        {
            parts["xl/vbaProject.bin"] = [1, 7, 9, 2]; var relationships = XDocument.Load(new MemoryStream(parts["xl/_rels/workbook.xml.rels"])); var ns = relationships.Root!.Name.Namespace; relationships.Root.Add(new XElement(ns + "Relationship", new XAttribute("Id", "rVba"), new XAttribute("Type", "http://schemas.microsoft.com/office/2006/relationships/vbaProject"), new XAttribute("Target", "vbaProject.bin"))); parts["xl/_rels/workbook.xml.rels"] = Encoding.UTF8.GetBytes(relationships.ToString());
            var types = XDocument.Load(new MemoryStream(parts["[Content_Types].xml"])); types.Root!.Add(new XElement(types.Root.Name.Namespace + "Override", new XAttribute("PartName", "/xl/vbaProject.bin"), new XAttribute("ContentType", "application/vnd.ms-office.vbaProject"))); parts["[Content_Types].xml"] = Encoding.UTF8.GetBytes(types.ToString());
        });
        Assert.True(SpreadsheetPackageVariants.ContainsMacros(macro)); var converted = SpreadsheetPackageVariants.PrepareSave(macro, "book.xltm"); Assert.Equal(".xltm", SpreadsheetPackageVariants.InspectPackageType(converted));
        Assert.Equal("MACRO_PRESERVATION", Assert.Throws<DocumentOperationException>(() => SpreadsheetPackageVariants.PrepareSave(converted, "book.xlsx")).Code);
        using var zip = new ZipArchive(new MemoryStream(converted)); using var input = zip.GetEntry("xl/vbaProject.bin")!.Open(); using var payload = new MemoryStream(); input.CopyTo(payload); Assert.Equal(new byte[] { 1, 7, 9, 2 }, payload.ToArray());
    }
    private static byte[] Patch(byte[] source, Action<Dictionary<string, byte[]>> edit)
    {
        var entries = new Dictionary<string, byte[]>(); using (var input = new ZipArchive(new MemoryStream(source))) foreach (var entry in input.Entries) { using var stream = entry.Open(); using var memory = new MemoryStream(); stream.CopyTo(memory); entries[entry.FullName] = memory.ToArray(); }
        edit(entries); using var output = new MemoryStream(); using (var zip = new ZipArchive(output, ZipArchiveMode.Create, true)) foreach (var (name, bytes) in entries) { using var stream = zip.CreateEntry(name).Open(); stream.Write(bytes); } return output.ToArray();
    }
    private static byte[] ForgeLength(byte[] archive,string part)
    {
        var bytes = (byte[])archive.Clone();
        for (var offset = 0; offset <= bytes.Length - 46; offset++)
        {
            if (!bytes.AsSpan(offset,4).SequenceEqual(new byte[] { 0x50,0x4b,0x01,0x02 })) continue;
            var nameLength = System.Buffers.Binary.BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(offset + 28,2));
            if (offset + 46 + nameLength > bytes.Length || Encoding.UTF8.GetString(bytes,offset + 46,nameLength) != part) continue;
            System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(offset + 24,4),1); return bytes;
        }
        throw new InvalidOperationException("Fixture ZIP part not found.");
    }
}
