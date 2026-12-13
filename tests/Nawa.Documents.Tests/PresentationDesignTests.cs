using System.IO.Compression;
using System.Text.Json.Nodes;
using System.Xml.Linq;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Validation;

namespace Nawa.Documents.Tests;

public sealed class PresentationDesignTests : IDisposable
{
    private readonly string folder = Path.Combine(Path.GetTempPath(), "nawa-slide-design-" + Guid.NewGuid().ToString("N"));
    private static readonly XNamespace A = "http://schemas.openxmlformats.org/drawingml/2006/main";
    private static readonly XNamespace P = "http://schemas.openxmlformats.org/presentationml/2006/main";
    public PresentationDesignTests() => Directory.CreateDirectory(folder);
    public void Dispose() => Directory.Delete(folder, true);

    [Fact]
    public async Task ThemeAndMasterDefaultsAreValidOfficePartsAndRespectSlideOverrides()
    {
        await using var session = await new DocumentEngine().CreateAsync(Path.Combine(folder, "theme.pptx"), "slides", "Theme test", "Body text");
        await session.ExecuteAsync("duplicate_slide", new() { ["slideId"] = "256" }); var slides = Slides(await session.ReadAsync()); var second = slides[1]["id"]!.ToString();
        await session.ExecuteAsync("set_master_background", new() { ["slideId"] = "256", ["color"] = "#F1F5F9" });
        Assert.All(Slides(await session.ReadAsync()), slide => Assert.Equal("#F1F5F9", slide["background"]!.ToString()));
        await session.ExecuteAsync("set_background", new() { ["slideId"] = second, ["color"] = "#2563EB" });
        await session.ExecuteAsync("set_master_background", new() { ["slideId"] = "256", ["color"] = "#E1F4E6" });
        Assert.Equal("#2563EB", Slides(await session.ReadAsync())[1]["background"]!.ToString());
        await session.ExecuteAsync("clear_slide_background", new() { ["slideId"] = second }); Assert.All(Slides(await session.ReadAsync()), slide => Assert.Equal("#E1F4E6", slide["background"]!.ToString()));
        await session.ExecuteAsync("set_theme", new() { ["preset"] = "ion" });
        await session.ExecuteAsync("set_master_text_style", new() { ["slideId"] = "256", ["kind"] = "body", ["fontFamily"] = "Arial", ["fontSize"] = 26, ["color"] = "#123456" });
        var bytes = await session.BytesAsync(); AssertValid(bytes);
        using var package = new ZipArchive(new MemoryStream(bytes, false));
        var themePart = package.Entries.Single(entry => entry.FullName.EndsWith("/theme1.xml", StringComparison.Ordinal));
        var theme = Xml(bytes, themePart.FullName); Assert.Equal("4E8542", theme.Descendants(A + "accent1").Single().Element(A + "srgbClr")!.Attribute("val")!.Value);
        Assert.Equal("Century Gothic", theme.Descendants(A + "minorFont").Single().Element(A + "latin")!.Attribute("typeface")!.Value);
        var master = Xml(bytes, Slides(await session.ReadAsync())[0]["masterPart"]!.ToString());
        var defaults = master.Root!.Element(P + "txStyles")!.Element(P + "bodyStyle")!; Assert.Equal(9, defaults.Elements().Count());
        Assert.All(defaults.Elements(), paragraph => { var run = paragraph.Element(A + "defRPr")!; Assert.Equal("2600", run.Attribute("sz")!.Value); Assert.Equal("Arial", run.Element(A + "latin")!.Attribute("typeface")!.Value); });
        await session.UndoAsync(); Assert.NotEqual(bytes, await session.BytesAsync());
    }

    [Fact]
    public async Task SharedMasterTextEditsRenderOnEveryLinkedSlideAndStayUndoableAndScoped()
    {
        await using var session = await new DocumentEngine().CreateAsync(Path.Combine(folder, "master.pptx"), "slides", "Shared master", "Body");
        await session.ExecuteAsync("duplicate_slide", new() { ["slideId"] = "256" });
        await session.ExecuteAsync("insert_master_text", new() { ["slideId"] = "256", ["name"] = "Shared brand", ["text"] = "Original brand", ["x"] = .5, ["y"] = 6.5, ["width"] = 8, ["height"] = .6, ["fontSize"] = 16 });
        var inherited = Shared(Slides(await session.ReadAsync())[0]);
        Assert.False(inherited["editable"]!.GetValue<bool>()); var source = inherited["sourcePart"]!.ToString(); var id = inherited["sourceId"]!.ToString();
        await session.ExecuteAsync("edit_master_shape", new() { ["slideId"] = "256", ["sourcePart"] = source, ["shapeId"] = id, ["text"] = "Updated brand 日本語", ["x"] = 1, ["fontSize"] = 18, ["color"] = "#14532D" });
        Assert.All(Slides(await session.ReadAsync()), slide => { var shape = Shared(slide); Assert.Equal("Updated brand 日本語", shape["text"]!.ToString()); Assert.Equal(1, shape["x"]!.GetValue<double>()); });
        var bytes = await session.BytesAsync(); AssertValid(bytes);
        await Assert.ThrowsAsync<ArgumentException>(() => session.ExecuteAsync("edit_master_shape", new() { ["slideId"] = "256", ["sourcePart"] = "ppt/slides/slide1.xml", ["shapeId"] = "2", ["delete"] = true })); Assert.Equal(bytes, await session.BytesAsync());
        var pdf = await NativeDocumentRenderer.RenderPdfAsync("slides", bytes); using (var rendered = UglyToad.PdfPig.PdfDocument.Open(pdf)) { Assert.Equal(2, rendered.NumberOfPages); Assert.All(rendered.GetPages(), page => Assert.Contains("Updated", page.Text)); }
        await session.ExecuteAsync("edit_master_shape", new() { ["slideId"] = "256", ["sourcePart"] = source, ["shapeId"] = id, ["delete"] = true });
        Assert.All(Slides(await session.ReadAsync()), slide => Assert.DoesNotContain(slide["shapes"]!.AsArray(), shape => shape?["name"]?.ToString() == "Shared brand"));
        await session.UndoAsync(); Assert.Equal("Updated brand 日本語", Shared(Slides(await session.ReadAsync())[0])["text"]!.ToString());
    }

    private static JsonObject[] Slides(JsonObject snapshot) => snapshot["structure"]!["slides"]!.AsArray().OfType<JsonObject>().ToArray();
    private static JsonObject Shared(JsonObject slide) => Assert.Single(slide["shapes"]!.AsArray().OfType<JsonObject>(), shape => shape["name"]?.ToString() == "Shared brand");
    private static XDocument Xml(byte[] bytes, string name) { using var archive = new ZipArchive(new MemoryStream(bytes, false)); using var stream = archive.GetEntry(name)!.Open(); return XDocument.Load(stream); }
    private static void AssertValid(byte[] bytes)
    {
        using var package = PresentationDocument.Open(new MemoryStream(bytes, false), false); var errors = new OpenXmlValidator(DocumentFormat.OpenXml.FileFormatVersions.Microsoft365).Validate(package).Select(error => error.Description + " " + error.Path?.XPath).Take(16).ToArray(); Assert.True(errors.Length == 0, string.Join('\n', errors));
    }
}
