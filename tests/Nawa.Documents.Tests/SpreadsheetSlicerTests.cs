using System.IO.Compression;
using System.Text.Json.Nodes;
using System.Xml.Linq;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Validation;

namespace Nawa.Documents.Tests;

public sealed class SpreadsheetSlicerTests : IDisposable
{
    private readonly string folder = Path.Combine(Path.GetTempPath(), "nawa-slicers-" + Guid.NewGuid().ToString("N"));
    private static readonly XNamespace S = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
    private static readonly XNamespace X14 = "http://schemas.microsoft.com/office/spreadsheetml/2009/9/main";
    public SpreadsheetSlicerTests() => Directory.CreateDirectory(folder);
    public void Dispose() => Directory.Delete(folder, true);
    private static JsonObject Args(string text) => JsonNode.Parse(text)!.AsObject();
    private static JsonObject Sheet(JsonObject state) => state["structure"]!["sheets"]![0]!.AsObject();
    private static string? Value(JsonObject sheet, string address) => sheet["cells"]!.AsArray().OfType<JsonObject>().FirstOrDefault(c => c["address"]!.ToString() == address)?["value"]?.ToString();
    private static JsonObject Slicer(JsonObject sheet, string field) => Assert.Single(sheet["slicers"]!.AsArray().OfType<JsonObject>(), s => s["field"]!.ToString() == field);
    private static Dictionary<string, XDocument> Parts(byte[] bytes)
    {
        using var stream = new MemoryStream(bytes); using var zip = new ZipArchive(stream, ZipArchiveMode.Read); var result = new Dictionary<string, XDocument>();
        foreach (var entry in zip.Entries.Where(e => e.FullName.EndsWith(".xml", StringComparison.Ordinal))) { using var input = entry.Open(); result.Add(entry.FullName, XDocument.Load(input)); }
        return result;
    }
    private static async Task Validate(DocumentSession session)
    {
        using var memory = new MemoryStream(await session.BytesAsync()); using var workbook = SpreadsheetDocument.Open(memory, false);
        var errors = new OpenXmlValidator(FileFormatVersions.Office2021).Validate(workbook).Take(15).Select(e => e.Description + " at " + e.Path?.XPath).ToArray(); Assert.True(errors.Length == 0, string.Join('\n', errors));
    }

    [Fact]
    public async Task NativeSlicerIntersectionsPreserveFullPivotCacheAndStandardBindings()
    {
        await using var session = await new DocumentEngine().CreateAsync(Path.Combine(folder, "slicers.xlsx"), "sheets");
        await session.ExecuteAsync("import_delimited", Args("""{"sheetId":"1","content":"Region,Quarter,Sales\nNorth,Q1,10\nSouth,Q1,20\nNorth,Q2,30\nSouth,Q2,40"}"""));
        await session.ExecuteAsync("create_pivot", Args("""{"sheetId":"1","range":"A1:C5","address":"E1","name":"SalesPivot","rowFields":["Region"],"columnFields":["Quarter"],"values":[{"field":"Sales","aggregate":"sum"}],"grandTotals":false}"""));
        var pivotId = Assert.Single(Sheet(await session.ReadAsync())["pivots"]!.AsArray())!["id"]!.ToString();
        var initialParts = Parts(await session.BytesAsync()); var initialCache = Assert.Single(initialParts, p => p.Value.Root?.Name == S + "pivotCacheDefinition"); var cachePart = initialCache.Key; var cacheId = initialParts[pivotId].Root!.Attribute("cacheId")!.Value;
        await session.ExecuteAsync("create_slicer", new() { ["sheetId"] = "1", ["pivotId"] = pivotId, ["field"] = "Region", ["address"] = "J2", ["caption"] = "日本語 / المنطقة" });
        var region = Slicer(Sheet(await session.ReadAsync()), "Region"); Assert.True(region["editable"]!.GetValue<bool>()); var regionId = region["id"]!.ToString();
        await session.ExecuteAsync("set_slicer_selection", new() { ["sheetId"] = "1", ["slicerId"] = regionId, ["selectedValues"] = new JsonArray("North") });
        var filtered = Sheet(await session.ReadAsync()); Assert.Equal("North", Value(filtered, "E2")); Assert.Equal("10", Value(filtered, "F2")); Assert.Equal("30", Value(filtered, "G2")); Assert.Null(Value(filtered, "E3"));
        await session.ExecuteAsync("create_slicer", new() { ["sheetId"] = "1", ["pivotId"] = pivotId, ["field"] = "Quarter", ["address"] = "M2" });
        var quarterId = Slicer(Sheet(await session.ReadAsync()), "Quarter")["id"]!.ToString();
        await session.ExecuteAsync("set_slicer_selection", new() { ["sheetId"] = "1", ["slicerId"] = quarterId, ["selectedValues"] = new JsonArray("Q2") });
        filtered = Sheet(await session.ReadAsync()); Assert.Equal("30", Value(filtered, "F2")); Assert.Null(Value(filtered, "G2"));
        await session.ExecuteAsync("set_cell", Args("""{"sheetId":"1","address":"C4","value":35}"""));
        await session.ExecuteAsync("refresh_pivot", new() { ["sheetId"] = "1", ["pivotId"] = pivotId });
        filtered = Sheet(await session.ReadAsync()); Assert.Equal("35", Value(filtered, "F2"));
        var parts = Parts(await session.BytesAsync()); var cache = parts[cachePart]; Assert.Equal(cacheId, parts[pivotId].Root!.Attribute("cacheId")!.Value);
        var records = Assert.Single(parts.Values, p => p.Root?.Name == S + "pivotCacheRecords"); Assert.Equal(4, records.Root!.Elements(S + "r").Count());
        var nativeCacheId = Assert.Single(cache.Descendants(X14 + "pivotCacheDefinition")).Attribute("pivotCacheId")!.Value;
        var controls = parts.Values.Where(p => p.Root?.Name == X14 + "slicerCacheDefinition").ToArray(); Assert.Equal(2, controls.Length);
        foreach (var control in controls)
        {
            Assert.Equal(nativeCacheId, control.Root!.Element(X14 + "data")!.Element(X14 + "tabular")!.Attribute("pivotCacheId")!.Value);
            Assert.Equal("1", Assert.Single(control.Root.Element(X14 + "pivotTables")!.Elements()).Attribute("tabId")!.Value);
            var sentinel = Assert.Single(parts["xl/workbook.xml"].Descendants(S + "definedName"), n => n.Attribute("name")?.Value == control.Root.Attribute("name")?.Value); Assert.Equal("#N/A", sentinel.Value); Assert.Null(sentinel.Attribute("hidden"));
        }
        Assert.Contains(cache.Descendants(S + "ext"), e => e.Attribute("uri")?.Value == "{725AE2AE-9491-48be-B2B4-4EB974FC3084}");
        await Validate(session);
        var revision = (await session.ReadAsync())["revision"]!.GetValue<long>(); var before = await session.BytesAsync();
        var invalid = await Assert.ThrowsAsync<DocumentOperationException>(() => session.ExecuteAsync("set_slicer_selection", new() { ["sheetId"] = "1", ["slicerId"] = regionId, ["selectedValues"] = new JsonArray("Unavailable") })); Assert.Equal("SLICER_STALE", invalid.Code); Assert.Equal(revision, (await session.ReadAsync())["revision"]!.GetValue<long>()); Assert.Equal(before, await session.BytesAsync());
        await session.ExecuteAsync("delete_slicer", new() { ["sheetId"] = "1", ["slicerId"] = quarterId }); filtered = Sheet(await session.ReadAsync()); Assert.Equal("10", Value(filtered, "F2")); Assert.Equal("35", Value(filtered, "G2"));
        var guarded = await Assert.ThrowsAsync<DocumentOperationException>(() => session.ExecuteAsync("delete_pivot", new() { ["sheetId"] = "1", ["pivotId"] = pivotId })); Assert.Equal("PIVOT_SLICER", guarded.Code);
        await session.ExecuteAsync("delete_slicer", new() { ["sheetId"] = "1", ["slicerId"] = regionId }); filtered = Sheet(await session.ReadAsync()); Assert.Empty(filtered["slicers"]!.AsArray()); Assert.Equal("South", Value(filtered, "E3"));
        await session.ExecuteAsync("delete_pivot", new() { ["sheetId"] = "1", ["pivotId"] = pivotId }); Assert.Empty(Sheet(await session.ReadAsync())["pivots"]!.AsArray()); await Validate(session);
    }
}
