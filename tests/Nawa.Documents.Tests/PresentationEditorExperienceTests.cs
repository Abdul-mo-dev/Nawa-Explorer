using System.IO.Compression;
using System.Text.Json.Nodes;
using System.Xml.Linq;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Validation;

namespace Nawa.Documents.Tests;

public sealed class PresentationEditorExperienceTests : IDisposable
{
    private readonly string folder = Path.Combine(Path.GetTempPath(), "nawa-slide-experience-" + Guid.NewGuid().ToString("N"));
    private static readonly XNamespace A = "http://schemas.openxmlformats.org/drawingml/2006/main";
    private static readonly XNamespace P = "http://schemas.openxmlformats.org/presentationml/2006/main";
    private static readonly XNamespace R = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
    private static readonly XNamespace Relationships = "http://schemas.openxmlformats.org/package/2006/relationships";
    public PresentationEditorExperienceTests() => Directory.CreateDirectory(folder);
    public void Dispose() => Directory.Delete(folder, true);

    [Fact]
    public async Task CharacterFormattingPreservesUneditedRunsHyperlinkThemeParagraphAndBodyAndRoundTripsUndo()
    {
        var path = Path.Combine(folder, "rich.pptx");
        await using (var created = await new DocumentEngine().CreateAsync(path, "slides", "Hello world", "Body remains")) { }
        Rewrite(path, "ppt/slides/slide1.xml", xml =>
        {
            var body = TextBody(xml, "2"); body.Element(A + "bodyPr")!.SetAttributeValue("anchor", "ctr");
            body.Elements(A + "p").Remove();
            body.Add(new XElement(A + "p", new XElement(A + "pPr", new XAttribute("algn", "r"), new XAttribute("rtl", "1"), new XAttribute("marL", "91440"), new XAttribute("indent", "-45720"), new XElement(A + "spcAft", new XElement(A + "spcPts", new XAttribute("val", "600"))), new XElement(A + "buNone")),
                new XElement(A + "r", new XElement(A + "rPr", new XAttribute("lang", "ar-SA"), new XAttribute("sz", "2400"), new XAttribute("kern", "1200"), new XAttribute("spc", "25"), new XElement(A + "solidFill", new XElement(A + "schemeClr", new XAttribute("val", "accent1"))), new XElement(A + "latin", new XAttribute("typeface", "+mn-lt")), new XElement(A + "hlinkClick", new XAttribute(R + "id", "rTestHyperlink"), new XAttribute("tooltip", "Preserved link"))), new XElement(A + "t", "Hello ")),
                new XElement(A + "r", new XElement(A + "rPr", new XAttribute("lang", "ja-JP"), new XAttribute("sz", "2800"), new XAttribute("i", "1")), new XElement(A + "t", "world")), new XElement(A + "endParaRPr", new XAttribute("lang", "ja-JP"), new XAttribute("sz", "2800"))));
        });
        Rewrite(path, "ppt/slides/_rels/slide1.xml.rels", xml => xml.Root!.Add(new XElement(Relationships + "Relationship", new XAttribute("Id", "rTestHyperlink"), new XAttribute("Type", R.NamespaceName + "/hyperlink"), new XAttribute("Target", "https://example.org/reference"), new XAttribute("TargetMode", "External"))));
        await using var session = await new DocumentEngine().OpenAsync(path);
        var before = await session.BytesAsync(); var original = Xml(before, "ppt/slides/slide1.xml");
        var paragraphs = EditableSnapshot(before, "2"); var paragraph = paragraphs[0]!.AsObject(); var first = paragraph["runs"]![0]!.AsObject(); var second = paragraph["runs"]![1]!.DeepClone();
        var left = first.DeepClone().AsObject(); left["text"] = "Hel";
        var selected = first.DeepClone().AsObject(); selected["text"] = "lo "; selected["bold"] = true;
        paragraph["runs"] = new JsonArray(left, selected, second);
        await session.ExecuteAsync("set_rich_text", new() { ["slideId"] = "256", ["shapeId"] = "2", ["paragraphs"] = paragraphs });
        var after = await session.BytesAsync(); var changed = Xml(after, "ppt/slides/slide1.xml"); var runs = TextBody(changed, "2").Element(A + "p")!.Elements(A + "r").ToArray();
        Assert.Equal(new[] { "Hel", "lo ", "world" }, runs.Select(run => run.Element(A + "t")!.Value));
        Assert.Null(runs[0].Element(A + "rPr")!.Attribute("b")); Assert.Equal("1", runs[1].Element(A + "rPr")!.Attribute("b")!.Value);
        Assert.Equal("+mn-lt", runs[1].Element(A + "rPr")!.Element(A + "latin")!.Attribute("typeface")!.Value);
        Assert.Equal("rTestHyperlink", runs[1].Element(A + "rPr")!.Element(A + "hlinkClick")!.Attribute(R + "id")!.Value);
        Assert.Equal("25", runs[1].Element(A + "rPr")!.Attribute("spc")!.Value);
        Assert.True(XNode.DeepEquals(TextBody(original, "2").Element(A + "p")!.Element(A + "pPr"), TextBody(changed, "2").Element(A + "p")!.Element(A + "pPr")));
        Assert.True(XNode.DeepEquals(TextBody(original, "2").Element(A + "bodyPr"), TextBody(changed, "2").Element(A + "bodyPr")));
        Assert.True(XNode.DeepEquals(TextBody(original, "2").Element(A + "p")!.Elements(A + "r").Last(), runs[2]));
        Assert.True(XNode.DeepEquals(TextBody(original, "3"), TextBody(changed, "3"))); AssertValid(after);
        await session.UndoAsync(); Assert.Equal(before, await session.BytesAsync()); await session.UndoAsync(true); Assert.Equal(after, await session.BytesAsync());
        await session.SaveAsync(); await using var reopened = await new DocumentEngine().OpenAsync(path); Assert.Equal("Hello world", Shapes(await reopened.ReadAsync()).Single(s => s["id"]!.ToString() == "2")["text"]!.ToString()); AssertValid(await reopened.BytesAsync());
    }

    [Fact]
    public async Task RichTextListsAndParagraphBreaksStayValidAndLiveFieldsCannotSilentlyDisappear()
    {
        var path = Path.Combine(folder, "fields.pptx"); await using (var created = await new DocumentEngine().CreateAsync(path, "slides", "Item", "Body")) { }
        Rewrite(path, "ppt/slides/slide1.xml", xml => { var paragraph = TextBody(xml, "2").Element(A + "p")!; var field = new XElement(A + "fld", new XAttribute("id", "{09ED0AC4-CC8B-4A93-A7B9-D42B6B4495ED}"), new XAttribute("type", "slidenum"), new XElement(A + "rPr", new XAttribute("lang", "en-US")), new XElement(A + "t", "1")); if (paragraph.Element(A + "endParaRPr") is { } end) end.AddBeforeSelf(field); else paragraph.Add(field); });
        await using var session = await new DocumentEngine().OpenAsync(path); var before = await session.BytesAsync(); var paragraphs = EditableSnapshot(before, "2");
        paragraphs[0]!["list"] = "number"; paragraphs[0]!["listLevel"] = 1; paragraphs[0]!["alignment"] = "ctr"; paragraphs[0]!["runs"]![0]!["text"] = "First\nSecond";
        await session.ExecuteAsync("set_rich_text", new() { ["slideId"] = "256", ["shapeId"] = "2", ["paragraphs"] = paragraphs });
        var bytes = await session.BytesAsync(); var paragraph = TextBody(Xml(bytes, "ppt/slides/slide1.xml"), "2").Element(A + "p")!;
        Assert.NotNull(paragraph.Element(A + "pPr")!.Element(A + "buAutoNum")); Assert.Single(paragraph.Elements(A + "br")); Assert.Single(paragraph.Elements(A + "fld")); AssertValid(bytes);
        var invalid = EditableSnapshot(bytes, "2"); invalid[0]!["runs"]!.AsArray().RemoveAt(invalid[0]!["runs"]!.AsArray().Count - 1);
        var error = await Assert.ThrowsAsync<DocumentOperationException>(() => session.ExecuteAsync("set_rich_text", new() { ["slideId"] = "256", ["shapeId"] = "2", ["paragraphs"] = invalid }));
        Assert.Equal("LIVE_FIELD", error.Code); Assert.Equal(bytes, await session.BytesAsync());
    }

    [Fact]
    public async Task GroupBatchMoveUngroupAndDeleteAreRealOfficeObjectsAndAtomicHistoryEntries()
    {
        await using var session = await new DocumentEngine().CreateAsync(Path.Combine(folder, "groups.pptx"), "slides", "Title", "Body");
        var original = Shapes(await session.ReadAsync()).Where(s => s["editable"]!.GetValue<bool>()).ToDictionary(s => s["id"]!.ToString(), s => s.DeepClone().AsObject());
        await session.ExecuteAsync("group_shapes", new() { ["slideId"] = "256", ["shapeIds"] = new JsonArray("2", "3") });
        var grouped = await session.BytesAsync(); var group = Slide(await session.ReadAsync())["groups"]!.AsArray().OfType<JsonObject>().Single(); var id = group["id"]!.ToString();
        Assert.All(Shapes(await session.ReadAsync()).Where(s => s["id"]!.ToString() is "2" or "3"), s => Assert.False(s["editable"]!.GetValue<bool>()));
        Assert.Single(Xml(grouped, "ppt/slides/slide1.xml").Descendants(P + "grpSp")); AssertValid(grouped);
        await session.ExecuteAsync("transform_shapes", new() { ["slideId"] = "256", ["shapes"] = new JsonArray(new JsonObject { ["shapeId"] = id, ["x"] = group["x"]!.GetValue<double>() + 2, ["y"] = group["y"]!.GetValue<double>() + 1 }) });
        await session.ExecuteAsync("ungroup_shape", new() { ["slideId"] = "256", ["shapeId"] = id });
        Assert.Empty(Slide(await session.ReadAsync())["groups"]!.AsArray());
        foreach (var shape in Shapes(await session.ReadAsync()).Where(s => original.ContainsKey(s["id"]!.ToString()))) { var prior = original[shape["id"]!.ToString()]; Assert.Equal(prior["x"]!.GetValue<double>() + 2, shape["x"]!.GetValue<double>(), 5); Assert.Equal(prior["y"]!.GetValue<double>() + 1, shape["y"]!.GetValue<double>(), 5); Assert.Equal(prior["text"]!.ToString(), shape["text"]!.ToString()); }
        var beforeDelete = await session.BytesAsync(); await session.ExecuteAsync("delete_shapes", new() { ["slideId"] = "256", ["shapeIds"] = new JsonArray("2", "3") });
        Assert.DoesNotContain(Shapes(await session.ReadAsync()), s => s["editable"]!.GetValue<bool>()); await session.UndoAsync(); Assert.Equal(beforeDelete, await session.BytesAsync()); AssertValid(beforeDelete);
        await Assert.ThrowsAsync<ArgumentException>(() => session.ExecuteAsync("transform_shapes", new() { ["slideId"] = "256", ["shapes"] = new JsonArray(new JsonObject { ["shapeId"] = "2", ["x"] = 9 }, new JsonObject { ["shapeId"] = "3", ["width"] = -1 }) })); Assert.Equal(beforeDelete, await session.BytesAsync());
    }

    [Fact]
    public async Task SelectedObjectClipboardCopiesOnlyChosenObjectsAndTheirImagesAcrossDocuments()
    {
        var png = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVQIHWP4z8DwHwAFgAI/ScLbtAAAAABJRU5ErkJggg==");
        await using var source = await new DocumentEngine().CreateAsync(Path.Combine(folder, "source.pptx"), "slides", "Selected title", "Private unselected body");
        await source.ExecuteAsync("insert_image", new() { ["slideId"] = "256", ["base64"] = Convert.ToBase64String(png), ["x"] = 2, ["y"] = 2 });
        var image = Shapes(await source.ReadAsync()).Single(s => s["kind"]!.ToString() == "image");
        var payload = PresentationShapeClipboard.Copy(await source.BytesAsync(), "256", new[] { "2", image["id"]!.ToString() }); Assert.DoesNotContain("Private unselected body", payload, StringComparison.Ordinal);
        var clipboard = JsonNode.Parse(payload)!.AsObject(); Assert.Single(clipboard["parts"]!.AsArray());
        await using var destination = await new DocumentEngine().CreateAsync(Path.Combine(folder, "destination.pptx"), "slides", "Destination", "Existing body"); var before = await destination.BytesAsync();
        await destination.ExecuteAsync("paste_shapes", new() { ["slideId"] = "256", ["payload"] = payload });
        var copied = Shapes(await destination.ReadAsync()); Assert.Contains(copied, s => s["text"]?.ToString() == "Selected title"); Assert.DoesNotContain(copied, s => s["text"]?.ToString() == "Private unselected body");
        var pastedImage = copied.Single(s => s["kind"]!.ToString() == "image"); Assert.Equal(png, Part(await destination.BytesAsync(), pastedImage["imagePart"]!.ToString())); Assert.Equal(copied.Length, copied.Select(s => s["id"]!.ToString()).Distinct().Count());
        AssertValid(await destination.BytesAsync()); await destination.UndoAsync(); Assert.Equal(before, await destination.BytesAsync());
        clipboard["parts"] = new JsonArray(); await Assert.ThrowsAsync<ArgumentException>(() => destination.ExecuteAsync("paste_shapes", new() { ["slideId"] = "256", ["payload"] = clipboard.ToJsonString() })); Assert.Equal(before, await destination.BytesAsync());
    }

    [Fact]
    public async Task TableCellRichTextHyperlinkAndMergedStructureEditsPreserveOtherCellsAndValidate()
    {
        await using var session = await new DocumentEngine().CreateAsync(Path.Combine(folder, "table.pptx"), "slides", "Table", "");
        await session.ExecuteAsync("insert_table", new() { ["slideId"] = "256", ["rows"] = new JsonArray(new JsonArray("Alpha", "Bravo", "Charlie"), new JsonArray("Delta", "Echo", "Foxtrot"), new JsonArray("Golf", "Hotel", "India")), ["width"] = 6, ["height"] = 3 });
        var tableId = Shapes(await session.ReadAsync()).Single(s => s["kind"]!.ToString() == "table")["id"]!.ToString(); var before = await session.BytesAsync();
        var paragraphs = AddBaselines(PresentationRichText.ReadTableCell(before, "256", tableId, 0, 0)); paragraphs[0]!["runs"]![0]!["text"] = "Rich cell"; paragraphs[0]!["runs"]![0]!["bold"] = true; paragraphs[0]!["runs"]![0]!["hyperlink"] = "https://example.org/table-cell"; paragraphs[0]!["runs"]![0]!["highlight"] = "#FFF100";
        await session.ExecuteAsync("set_table_rich_text", new() { ["slideId"] = "256", ["shapeId"] = tableId, ["row"] = 0, ["column"] = 0, ["paragraphs"] = paragraphs });
        var rich = await session.BytesAsync(); AssertValid(rich); var table = Xml(rich, "ppt/slides/slide1.xml").Descendants(A + "tbl").Single();
        Assert.Equal("Rich cell", table.Elements(A + "tr").First().Elements(A + "tc").First().Descendants(A + "t").Single().Value);
        Assert.True(XNode.DeepEquals(Xml(before, "ppt/slides/slide1.xml").Descendants(A + "tbl").Single().Elements(A + "tr").ElementAt(1).Elements(A + "tc").ElementAt(1), table.Elements(A + "tr").ElementAt(1).Elements(A + "tc").ElementAt(1)));
        var reread = PresentationRichText.ReadTableCell(rich, "256", tableId, 0, 0); Assert.Equal("https://example.org/table-cell", reread[0]!["runs"]![0]!["hyperlink"]!.ToString()); Assert.Equal("#FFF100", reread[0]!["runs"]![0]!["highlight"]!.ToString());
        await session.ExecuteAsync("edit_table", new() { ["slideId"] = "256", ["shapeId"] = tableId, ["row"] = 0, ["column"] = 0, ["action"] = "merge", ["rowEnd"] = 1, ["columnEnd"] = 1 });
        AssertValid(await session.BytesAsync());
        await session.ExecuteAsync("edit_table", new() { ["slideId"] = "256", ["shapeId"] = tableId, ["row"] = 0, ["column"] = 0, ["action"] = "insert_row_after" });
        var inserted = Xml(await session.BytesAsync(), "ppt/slides/slide1.xml").Descendants(A + "tbl").Single(); Assert.Equal(4, inserted.Elements(A + "tr").Count()); Assert.Equal("3", inserted.Elements(A + "tr").First().Elements(A + "tc").First().Attribute("rowSpan")!.Value); AssertValid(await session.BytesAsync());
        await session.ExecuteAsync("edit_table", new() { ["slideId"] = "256", ["shapeId"] = tableId, ["row"] = 0, ["column"] = 0, ["action"] = "delete_row" });
        var moved = Xml(await session.BytesAsync(), "ppt/slides/slide1.xml").Descendants(A + "tbl").Single(); Assert.Contains("Rich cell", string.Concat(moved.Elements(A + "tr").First().Elements(A + "tc").First().Descendants(A + "t").Select(t => t.Value)), StringComparison.Ordinal); AssertValid(await session.BytesAsync());
        await session.ExecuteAsync("edit_table", new() { ["slideId"] = "256", ["shapeId"] = tableId, ["row"] = 0, ["column"] = 0, ["action"] = "split" });
        var split = await session.BytesAsync(); Assert.Empty(Xml(split, "ppt/slides/slide1.xml").Descendants(A + "tc").Attributes("rowSpan")); AssertValid(split);
        await session.ExecuteAsync("edit_table", new() { ["slideId"] = "256", ["shapeId"] = tableId, ["row"] = 0, ["column"] = 0, ["action"] = "insert_column_after" }); Assert.Equal(4, Xml(await session.BytesAsync(), "ppt/slides/slide1.xml").Descendants(A + "gridCol").Count()); AssertValid(await session.BytesAsync());
        await session.UndoAsync(); Assert.Equal(split, await session.BytesAsync()); await session.SaveAsync(); await using var reopened = await new DocumentEngine().OpenAsync(session.Path); AssertValid(await reopened.BytesAsync());
    }

    [Fact]
    public async Task UniformGroupScaleIsMaterializedIntoTextSizesWhenUngrouped()
    {
        await using var session = await new DocumentEngine().CreateAsync(Path.Combine(folder, "scale.pptx"), "slides", "Scaled title", "Scaled body");
        await session.ExecuteAsync("group_shapes", new() { ["slideId"] = "256", ["shapeIds"] = new JsonArray("2", "3") });
        var group = Slide(await session.ReadAsync())["groups"]![0]!.AsObject(); var id = group["id"]!.ToString();
        await session.ExecuteAsync("transform_shapes", new() { ["slideId"] = "256", ["shapes"] = new JsonArray(new JsonObject { ["shapeId"] = id, ["width"] = group["width"]!.GetValue<double>() * 1.5, ["height"] = group["height"]!.GetValue<double>() * 1.5, ["rotation"] = 30 }) });
        await session.ExecuteAsync("ungroup_shape", new() { ["slideId"] = "256", ["shapeId"] = id });
        var bytes = await session.BytesAsync(); var title = PresentationRichText.Read(bytes, "256", "2"); var body = PresentationRichText.Read(bytes, "256", "3");
        Assert.Equal(48, title[0]!["runs"]![0]!["fontSize"]!.GetValue<double>(), 4); Assert.Equal(30, body[0]!["runs"]![0]!["fontSize"]!.GetValue<double>(), 4); AssertValid(bytes);
        await session.UndoAsync(); var before = await session.BytesAsync();
        await session.ExecuteAsync("transform_shapes", new() { ["slideId"] = "256", ["shapes"] = new JsonArray(new JsonObject { ["shapeId"] = id, ["height"] = group["height"]!.GetValue<double>() * 1.3 }) });
        var stretched = await session.BytesAsync(); var error = await Assert.ThrowsAsync<DocumentOperationException>(() => session.ExecuteAsync("ungroup_shape", new() { ["slideId"] = "256", ["shapeId"] = id })); Assert.Equal("GROUP_TEXT_STRETCH", error.Code); Assert.Equal(stretched, await session.BytesAsync());
        await session.UndoAsync(); Assert.Equal(before, await session.BytesAsync());
    }

    [Fact]
    public async Task ThumbnailSelectionOperationsMoveDuplicateAndDeleteAllSelectedSlidesInOneUndoStep()
    {
        await using var session = await new DocumentEngine().CreateAsync(Path.Combine(folder, "selection.pptx"), "slides", "First", "");
        foreach (var title in new[] { "Second", "Third", "Fourth" }) await session.ExecuteAsync("add_slide", new() { ["title"] = title, ["text"] = "" });
        string[] Order(JsonObject snapshot) => snapshot["structure"]!["slides"]!.AsArray().OfType<JsonObject>().Select(s => s["id"]!.ToString()).ToArray();
        var ids = Order(await session.ReadAsync()); var before = await session.BytesAsync();
        await session.ExecuteAsync("move_slides", new() { ["slideIds"] = new JsonArray(ids[0], ids[2]), ["index"] = 2 }); Assert.Equal(new[] { ids[1], ids[3], ids[0], ids[2] }, Order(await session.ReadAsync()));
        await session.UndoAsync(); Assert.Equal(before, await session.BytesAsync());
        await session.ExecuteAsync("duplicate_slides", new() { ["slideIds"] = new JsonArray(ids[0], ids[2]) }); Assert.Equal(6, Order(await session.ReadAsync()).Length); AssertValid(await session.BytesAsync());
        await session.UndoAsync(); Assert.Equal(before, await session.BytesAsync());
        await session.ExecuteAsync("delete_slides", new() { ["slideIds"] = new JsonArray(ids[0], ids[2]) }); Assert.Equal(new[] { ids[1], ids[3] }, Order(await session.ReadAsync())); AssertValid(await session.BytesAsync());
        await session.UndoAsync(); Assert.Equal(before, await session.BytesAsync());
        await Assert.ThrowsAsync<ArgumentException>(() => session.ExecuteAsync("delete_slides", new() { ["slideIds"] = new JsonArray(ids.Select(id => (JsonNode?)JsonValue.Create(id)).ToArray()) })); Assert.Equal(before, await session.BytesAsync());
    }

    private static JsonArray EditableSnapshot(byte[] bytes, string shape) => AddBaselines(PresentationRichText.Read(bytes, "256", shape));
    private static JsonArray AddBaselines(JsonArray result)
    {
        foreach (var paragraph in result.OfType<JsonObject>()) { var baseline = paragraph.DeepClone(); paragraph["base"] = baseline; foreach (var run in paragraph["runs"]!.AsArray().OfType<JsonObject>()) run["base"] = run.DeepClone(); }
        return result;
    }
    private static JsonObject Slide(JsonObject snapshot) => snapshot["structure"]!["slides"]![0]!.AsObject();
    private static JsonObject[] Shapes(JsonObject snapshot) => Slide(snapshot)["shapes"]!.AsArray().OfType<JsonObject>().ToArray();
    private static XElement TextBody(XDocument xml, string id) => xml.Descendants(P + "sp").Single(shape => shape.Element(P + "nvSpPr")!.Element(P + "cNvPr")!.Attribute("id")!.Value == id).Element(P + "txBody")!;
    private static byte[] Part(byte[] bytes, string part) { using var archive = new ZipArchive(new MemoryStream(bytes, false)); using var input = archive.GetEntry(part)!.Open(); using var output = new MemoryStream(); input.CopyTo(output); return output.ToArray(); }
    private static XDocument Xml(byte[] bytes, string part) { using var stream = new MemoryStream(Part(bytes, part), false); return XDocument.Load(stream); }
    private static void Rewrite(string path, string part, Action<XDocument> edit)
    {
        using var archive = ZipFile.Open(path, ZipArchiveMode.Update); var entry = archive.GetEntry(part)!; XDocument xml; using (var input = entry.Open()) xml = XDocument.Load(input); edit(xml); entry.Delete(); using var output = archive.CreateEntry(part).Open(); xml.Save(output);
    }
    private static void AssertValid(byte[] bytes)
    {
        using var document = PresentationDocument.Open(new MemoryStream(bytes, false), false); var errors = new OpenXmlValidator(DocumentFormat.OpenXml.FileFormatVersions.Microsoft365).Validate(document).Select(error => error.Description + " " + error.Path?.XPath).Take(16).ToArray(); Assert.True(errors.Length == 0, string.Join('\n', errors));
    }
}
