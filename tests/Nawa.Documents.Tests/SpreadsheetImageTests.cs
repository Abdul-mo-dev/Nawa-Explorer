using System.IO.Compression;
using System.Text;
using System.Text.Json.Nodes;
using System.Xml.Linq;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Validation;
using Nawa.Documents;
using SkiaSharp;
using UglyToad.PdfPig;

namespace Nawa.Documents.Tests;

public sealed class SpreadsheetImageTests : IDisposable
{
    private readonly string folder = Path.Combine(Path.GetTempPath(), "nawa-sheet-images-" + Guid.NewGuid().ToString("N"));
    private static readonly XNamespace S = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
    public SpreadsheetImageTests() => Directory.CreateDirectory(folder);
    public void Dispose() => Directory.Delete(folder, true);
    private static JsonObject Sheet(JsonObject state) => state["structure"]!["sheets"]![0]!.AsObject();
    private static byte[] Image()
    { using var surface = SKSurface.Create(new SKImageInfo(40, 20)); surface.Canvas.Clear(SKColors.Red); using var paint = new SKPaint { Color = SKColors.Blue }; surface.Canvas.DrawRect(20, 0, 20, 20, paint); using var image = surface.Snapshot(); using var png = image.Encode(SKEncodedImageFormat.Png, 100); return png.ToArray(); }
    [Fact]
    public async Task RichValueImagesAppendMetadataAndFollowCellsWithoutReplacingOtherRecords()
    {
        var engine = new DocumentEngine(); await using var blank = await engine.CreateAsync(Path.Combine(folder, "blank.xlsx"), "sheets", "Pictures", ""); var original = await blank.BytesAsync(); var seeded = SeedMetadata(original); var path = Path.Combine(folder, "rich.xlsx"); await File.WriteAllBytesAsync(path, seeded); await using var session = await engine.OpenAsync(path);
        var image = Image(); await session.ExecuteAsync("insert_image", new() { ["sheetId"] = "1", ["kind"] = "cell", ["address"] = "B2", ["base64"] = Convert.ToBase64String(image), ["altText"] = "Red and blue" });
        var state = await session.ReadAsync(); var picture = Assert.Single(Sheet(state)["images"]!.AsArray())!; Assert.Equal("cell:B2", picture["id"]!.ToString()); Assert.Equal(2, picture["metadataIndex"]!.GetValue<int>()); Assert.Equal("Red and blue", picture["altText"]!.ToString());
        Assert.Equal(image, SpreadsheetImages.ReadAssets(await session.BytesAsync(), [picture["imagePart"]!.ToString()]).Single().Value);
        var metadata = XDocument.Parse(Encoding.UTF8.GetString(Part(await session.BytesAsync(), "xl/metadata.xml"))); Assert.Equal("RetainedMetadata", metadata.Root!.Element(S + "metadataTypes")!.Elements().First().Attribute("name")!.Value); Assert.Equal("RetainedMetadata", metadata.Root.Elements(S + "futureMetadata").First().Attribute("name")?.Value);
        await session.ExecuteAsync("insert_rows", new() { ["sheetId"] = "1", ["index"] = 1, ["count"] = 2 }); picture = Assert.Single(Sheet(await session.ReadAsync())["images"]!.AsArray())!; Assert.Equal("cell:B4", picture["id"]!.ToString());
        await session.ExecuteAsync("copy_range", new() { ["sheetId"] = "1", ["range"] = "B4", ["address"] = "C4" }); Assert.Equal(2, Sheet(await session.ReadAsync())["images"]!.AsArray().Count);
        await session.ExecuteAsync("set_cell", new() { ["sheetId"] = "1", ["address"] = "B4", ["value"] = "Replaced" }); picture = Assert.Single(Sheet(await session.ReadAsync())["images"]!.AsArray())!; Assert.Equal("cell:C4", picture["id"]!.ToString());
        await session.SaveAsync(); using var office = SpreadsheetDocument.Open(session.Path, false); var errors = new OpenXmlValidator(FileFormatVersions.Office2021).Validate(office).Take(12).Select(e => e.Description + " " + e.Path?.XPath).ToArray(); Assert.True(errors.Length == 0, string.Join('\n', errors));
    }
    [Fact]
    public async Task DrawingImagesKeepOriginalBytesCropAndExportInsideNativePdf()
    {
        var engine = new DocumentEngine(); await using var session = await engine.CreateAsync(Path.Combine(folder, "drawing.xlsx"), "sheets", "Pictures", ""); var image = Image();
        await session.ExecuteAsync("insert_image", new() { ["sheetId"] = "1", ["address"] = "B2", ["width"] = 160, ["height"] = 80, ["base64"] = Convert.ToBase64String(image) });
        var picture = Assert.Single(Sheet(await session.ReadAsync())["images"]!.AsArray())!; var id = picture["id"]!.ToString(); var part = picture["imagePart"]!.ToString();
        await session.ExecuteAsync("set_image_crop", new() { ["sheetId"] = "1", ["imageId"] = id, ["left"] = .5 });
        await session.ExecuteAsync("insert_columns", new() { ["sheetId"] = "1", ["index"] = 1, ["count"] = 1 });
        var state = await session.ReadAsync(); picture = Assert.Single(Sheet(state)["images"]!.AsArray())!; Assert.Equal(3, picture["from"]!["column"]!.GetValue<int>()); Assert.Equal(.5, picture["crop"]!["left"]!.GetValue<double>()); Assert.Equal(image, Part(await session.BytesAsync(), part));
        var structure = state["structure"]!.AsObject(); Assert.Equal("IMAGE_SOURCE_REQUIRED", Assert.Throws<DocumentOperationException>(() => SpreadsheetPdfRenderer.Render(structure, "1", "Images")).Code);
        var pdf = SpreadsheetPdfRenderer.Render(structure, "1", "Images", workbook: await session.BytesAsync()); using var rendered = PdfDocument.Open(pdf); Assert.True(rendered.GetPage(1).NumberOfImages > 0);
        var model = new SpreadsheetImageLayout(Sheet(state)); var rectangle = model.Bounds(picture.AsObject()); Assert.Equal(220, rectangle.X); Assert.Equal(25, rectangle.Y); Assert.Equal(160, rectangle.Width); Assert.Equal(80, rectangle.Height);
        await session.SaveAsync(); using (var office = SpreadsheetDocument.Open(session.Path, false)) { var errors = new OpenXmlValidator(FileFormatVersions.Office2021).Validate(office).Take(12).Select(e => e.Description + " " + e.Path?.XPath).ToArray(); Assert.True(errors.Length == 0, string.Join('\n', errors)); }
        await session.ExecuteAsync("delete_image", new() { ["sheetId"] = "1", ["imageId"] = id }); Assert.Empty(Sheet(await session.ReadAsync())["images"]!.AsArray());
    }
    private static byte[] Part(byte[] bytes, string name) { using var memory = new MemoryStream(bytes); using var archive = new ZipArchive(memory, ZipArchiveMode.Read); using var input = archive.GetEntry(name)!.Open(); using var output = new MemoryStream(); input.CopyTo(output); return output.ToArray(); }
    private static byte[] SeedMetadata(byte[] bytes)
    {
        using var memory = new MemoryStream(); memory.Write(bytes); using (var archive = new ZipArchive(memory, ZipArchiveMode.Update, true))
        {
            void Write(string name, string content) { archive.GetEntry(name)?.Delete(); var entry = archive.CreateEntry(name); using var writer = new StreamWriter(entry.Open(), new UTF8Encoding(false)); writer.Write(content); }
            XDocument Xml(string name) { using var stream = archive.GetEntry(name)!.Open(); return XDocument.Load(stream); }
            Write("xl/metadata.xml", "<metadata xmlns=\"" + S + "\"><metadataTypes count=\"1\"><metadataType name=\"RetainedMetadata\" minSupportedVersion=\"120000\"/></metadataTypes><futureMetadata name=\"RetainedMetadata\" count=\"1\"><bk/></futureMetadata><valueMetadata count=\"1\"><bk><rc t=\"1\" v=\"0\"/></bk></valueMetadata></metadata>");
            var relationships = Xml("xl/_rels/workbook.xml.rels"); var r = relationships.Root!.Name.Namespace; relationships.Root.Add(new XElement(r + "Relationship", new XAttribute("Id", "metadataBeforeImages"), new XAttribute("Type", "http://schemas.openxmlformats.org/officeDocument/2006/relationships/sheetMetadata"), new XAttribute("Target", "metadata.xml"))); Write("xl/_rels/workbook.xml.rels", relationships.ToString());
            var types = Xml("[Content_Types].xml"); var ct = types.Root!.Name.Namespace; types.Root.Add(new XElement(ct + "Override", new XAttribute("PartName", "/xl/metadata.xml"), new XAttribute("ContentType", "application/vnd.openxmlformats-officedocument.spreadsheetml.sheetMetadata+xml"))); Write("[Content_Types].xml", types.ToString());
        }
        return memory.ToArray();
    }
}
