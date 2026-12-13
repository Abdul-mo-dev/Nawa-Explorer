using System.IO.Compression;
using System.Text;
using System.Text.Json.Nodes;
using System.Xml.Linq;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Validation;
using SkiaSharp;
using UglyToad.PdfPig;

namespace Nawa.Documents.Tests;

public sealed class SlideTableRenderingTests : IDisposable
{
    private readonly string folder = Path.Combine(Path.GetTempPath(), "nawa-table-preview-" + Guid.NewGuid().ToString("N"));
    private static readonly XNamespace A = "http://schemas.openxmlformats.org/drawingml/2006/main";
    private static readonly XNamespace P = "http://schemas.openxmlformats.org/presentationml/2006/main";
    public SlideTableRenderingTests() => Directory.CreateDirectory(folder);
    public void Dispose() => Directory.Delete(folder, true);
    private static JsonObject Table(JsonObject snapshot) => Assert.Single(snapshot["structure"]!["slides"]![0]!["shapes"]!.AsArray().OfType<JsonObject>(), s => s["kind"]!.ToString() == "table");
    private async Task<byte[]> Base()
    {
        await using var session = await new DocumentEngine().CreateAsync(Path.Combine(folder, Guid.NewGuid().ToString("N") + ".pptx"), "slides", "Tables", "");
        await session.ExecuteAsync("insert_table", new() { ["slideId"] = "256", ["x"] = 1, ["y"] = 1, ["width"] = 6, ["height"] = 3, ["rows"] = new JsonArray(new JsonArray("MERGED 日本語 العربية", "covered", "RIGHT"), new JsonArray("BOTTOM_A", "BOTTOM_B", "BOTTOM_C")) }); return await session.BytesAsync();
    }
    private static byte[] Edit(byte[] bytes, Action<XDocument> change, XDocument? style = null)
    {
        using var memory = new MemoryStream(); memory.Write(bytes);
        using (var archive = new ZipArchive(memory, ZipArchiveMode.Update, true))
        {
            XDocument Read(string name) { using var stream = archive.GetEntry(name)!.Open(); return XDocument.Load(stream); }
            void Write(string name, XDocument xml) { archive.GetEntry(name)?.Delete(); using var output = archive.CreateEntry(name).Open(); using var writer = new StreamWriter(output, new UTF8Encoding(false)); writer.Write(xml.ToString()); }
            var slide = Read("ppt/slides/slide1.xml"); change(slide); Write("ppt/slides/slide1.xml", slide);
            if (style is not null)
            {
                Write("ppt/tableStyles.xml", style); var rel = Read("ppt/_rels/presentation.xml.rels"); var ns = rel.Root!.Name.Namespace; rel.Root.Add(new XElement(ns + "Relationship", new XAttribute("Id", "rTestTableStyles"), new XAttribute("Type", "http://schemas.openxmlformats.org/officeDocument/2006/relationships/tableStyles"), new XAttribute("Target", "tableStyles.xml"))); Write("ppt/_rels/presentation.xml.rels", rel);
                var types = Read("[Content_Types].xml"); ns = types.Root!.Name.Namespace; types.Root.Add(new XElement(ns + "Override", new XAttribute("PartName", "/ppt/tableStyles.xml"), new XAttribute("ContentType", "application/vnd.openxmlformats-officedocument.presentationml.tableStyles+xml"))); Write("[Content_Types].xml", types);
            }
        }
        return memory.ToArray();
    }
    private async Task<DocumentSession> Open(byte[] bytes)
    { var path = Path.Combine(folder, Guid.NewGuid().ToString("N") + ".pptx"); await File.WriteAllBytesAsync(path, bytes); return await new DocumentEngine().OpenAsync(path); }
    private static XElement Solid(string color) => new(A + "solidFill", new XElement(A + "srgbClr", new XAttribute("val", color)));
    private static XElement Region(string name, string color, string? text = null) => new(A + name, text is null ? null : new XElement(A + "tcTxStyle", new XElement(A + "fontRef", new XAttribute("idx", "minor"), new XElement(A + "srgbClr", new XAttribute("val", text))), new XElement(A + "srgbClr", new XAttribute("val", text))), new XElement(A + "tcStyle", new XElement(A + "fill", Solid(color))));
    [Fact]
    public async Task ProportionalMergedRtlCellsUseActualStylesAndVectorMultilingualText()
    {
        const string styleId = "{C9000000-0000-0000-0000-000000000001}";
        var styles = new XDocument(new XElement(A + "tblStyleLst", new XAttribute("def", styleId), new XElement(A + "tblStyle", new XAttribute("styleId", styleId), new XAttribute("styleName", "Custom regions"), Region("wholeTbl", "FFFFFF", "000000"), Region("firstCol", "FFFF00"), Region("firstRow", "FF0000", "FFFFFF"), Region("nwCell", "00BB00", "000000"))));
        var bytes = Edit(await Base(), slide =>
        {
            var table = slide.Descendants(A + "tbl").Single(); var properties = table.Element(A + "tblPr")!; properties.SetAttributeValue("rtl", "1"); properties.SetAttributeValue("firstCol", "1"); properties.Element(A + "tableStyleId")?.Remove(); properties.Add(new XElement(A + "tableStyleId", styleId));
            var widths = new[] { 914400L, 2743200L, 1828800L }; foreach (var (col, i) in table.Element(A + "tblGrid")!.Elements().Select((c, i) => (c, i))) col.SetAttributeValue("w", widths[i]);
            var rows = table.Elements(A + "tr").ToArray(); rows[0].SetAttributeValue("h", 914400); rows[1].SetAttributeValue("h", 1828800); var cells = rows[0].Elements(A + "tc").ToArray(); cells[0].SetAttributeValue("gridSpan", 2); cells[1].SetAttributeValue("hMerge", "1"); cells[2].Element(A + "tcPr")!.Add(Solid("3366CC"));
            cells[0].Element(A + "tcPr")!.Add(new XElement(A + "lnB", new XAttribute("w", 38100), Solid("FF00FF")));
        }, styles);
        await using var session = await Open(bytes); var snapshot = await session.ReadAsync(); var table = Table(snapshot); var cells = table["tableCells"]!.AsArray(); Assert.Equal("#00BB00", cells[0]![0]!["fill"]!.ToString()); Assert.Equal("#3366CC", cells[0]![2]!["fill"]!.ToString()); Assert.Equal(2, cells[0]![0]!["columnSpan"]!.GetValue<int>()); Assert.True(table["tableRtl"]!.GetValue<bool>()); Assert.Equal(bytes, await session.BytesAsync());
        using var renderer = new SlideRenderer(); var slideModel = snapshot["structure"]!["slides"]![0]!.AsObject(); using var bitmap = SKBitmap.Decode(renderer.Png(slideModel, 1280, 720));
        Assert.Equal(SKColor.Parse("#3366CC"), bitmap.GetPixel(190, 177)); Assert.Equal(SKColor.Parse("#00BB00"), bitmap.GetPixel(570, 177)); Assert.Equal(SKColor.Parse("#FFFF00"), bitmap.GetPixel(650, 360));
        Assert.Equal(SKColor.Parse("#FF00FF"), bitmap.GetPixel(450, 192));
        using var pdf = PdfDocument.Open(renderer.Pdf([slideModel], 1280, 720)); var page = pdf.GetPage(1); Assert.Empty(page.GetImages()); Assert.Contains("MERGED", page.Text); Assert.Contains("RIGHT", page.Text); Assert.DoesNotContain("covered", page.Text); Assert.Contains("日本語", page.Text.Normalize(NormalizationForm.FormKC)); Assert.Contains(page.Letters, l => l.Value.Normalize(NormalizationForm.FormKC).Any(c => c is >= '\u0600' and <= '\u08ff'));
        var right = Assert.Single(page.Letters, l => l.Value == "R" && l.StartBaseLine.X < 216 && l.StartBaseLine.Y > 350); Assert.InRange(right.StartBaseLine.X, 72, 144);
        using var office = PresentationDocument.Open(new MemoryStream(bytes), false); var errors = new OpenXmlValidator().Validate(office).Take(10).Select(e => e.Description + " " + e.Path?.XPath).ToArray(); Assert.True(errors.Length == 0, string.Join('\n', errors));
    }
    [Theory]
    [InlineData(0, "#FFFFFF")]
    [InlineData(100000, "#000000")]
    public async Task DrawingMlTintEndpointsKeepOriginalColorOrProduceWhite(int tint, string expected)
    {
        var bytes = Edit(await Base(), slide => { var cp = slide.Descendants(A + "tbl").Single().Elements(A + "tr").First().Elements(A + "tc").First().Element(A + "tcPr")!; cp.Add(new XElement(A + "solidFill", new XElement(A + "srgbClr", new XAttribute("val", "000000"), new XElement(A + "tint", new XAttribute("val", tint))))); });
        await using var session = await Open(bytes); Assert.Equal(expected, Table(await session.ReadAsync())["tableCells"]![0]![0]!["fill"]!.ToString());
    }
    [Theory]
    [InlineData("{5C22544A-7EE6-4342-B048-85BDC9FD1C3A}", "#2563EB")]
    [InlineData("{2D5ABB26-0587-4C30-8999-92F81FD0307C}", "transparent")]
    public async Task KnownBuiltInStylesResolveWithoutRequiringAnEmbeddedStyleDefinition(string styleId, string headerFill)
    {
        var bytes = Edit(await Base(), slide => { var properties = slide.Descendants(A + "tblPr").Single(); properties.Element(A + "tableStyleId")?.Remove(); properties.Add(new XElement(A + "tableStyleId", styleId)); }); await using var session = await Open(bytes); var table = Table(await session.ReadAsync()); Assert.Equal(headerFill, table["tableCells"]![0]![0]!["fill"]!.ToString()); Assert.Equal(bytes, await session.BytesAsync());
    }
}
