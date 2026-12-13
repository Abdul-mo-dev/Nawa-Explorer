using System.Globalization;
using System.Text.Json.Nodes;
using System.Xml.Linq;

namespace Nawa.Documents;

internal sealed partial class SpreadsheetDocumentFormat
{
    private static readonly XNamespace X14 = "http://schemas.microsoft.com/office/spreadsheetml/2009/9/main";
    private const string SlicerListExtension = "{A8765BA9-456A-4dab-B4F3-ACF838C121DE}";
    private const string SlicerCachesExtension = "{BBE1A952-AA13-448e-AADC-164F8A28A991}";
    private const string SlicerPivotExtension = "{725AE2AE-9491-48be-B2B4-4EB974FC3084}";
    private static IEnumerable<(string Part, XDocument Xml)> SlicerParts(ArchivePackage package, string owner, string suffix)
    {
        foreach (var relation in package.OptionalXml(ArchivePackage.RelationshipsPart(owner))?.Root?.Elements() ?? [])
        {
            if (relation.Attribute("Type")?.Value.EndsWith("/" + suffix, StringComparison.Ordinal) != true || relation.Attribute("TargetMode")?.Value == "External") continue;
            var part = package.RelatedPart(owner, relation.Attribute("Id")!.Value); yield return (part, package.Xml(part));
        }
    }
    private static IEnumerable<(string Part, XDocument Xml)> WorkbookSlicerCaches(ArchivePackage package, string main) => SlicerParts(package, main, "slicerCache");
    private static (string Part, XDocument Xml, XElement Sheet)? SlicerPivot(ArchivePackage package, string main, XDocument workbook, XDocument cache)
    {
        var bindings = cache.Root?.Element(X14 + "pivotTables")?.Elements(X14 + "pivotTable").ToArray() ?? []; if (bindings.Length != 1) return null;
        var entry = Sheets(workbook).FirstOrDefault(s => s.Attribute("sheetId")?.Value == bindings[0].Attribute("tabId")?.Value); if (entry is null) return null;
        var pivot = PivotParts(package, SheetPart(package, main, entry)).FirstOrDefault(p => p.Xml.Root?.Attribute("name")?.Value == bindings[0].Attribute("name")?.Value); return pivot.Xml is null ? null : (pivot.Part, pivot.Xml, entry);
    }
    private static (string Part, XDocument Xml) PivotCache(ArchivePackage package, string main, XDocument workbook, XDocument pivot)
    {
        var id = pivot.Root!.Attribute("cacheId")?.Value; var definition = workbook.Root!.Element(Sn + "pivotCaches")?.Elements(Sn + "pivotCache").FirstOrDefault(c => c.Attribute("cacheId")?.Value == id) ?? throw new InvalidDataException("The pivot cache is missing.");
        var part = package.RelatedPart(main, definition.Attribute(R + "id")?.Value ?? ""); return (part, package.Xml(part));
    }
    private static JsonNode? SlicerValue(XElement member) => member.Name.LocalName switch
    {
        "m" => null, "b" => JsonValue.Create(member.Attribute("v")?.Value is "1" or "true"),
        "n" when double.TryParse(member.Attribute("v")?.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) && double.IsFinite(number) => JsonValue.Create(number),
        _ => JsonValue.Create(member.Attribute("v")?.Value ?? "")
    };
    private static string SlicerValueKey(JsonNode? value)
    {
        if (value is null) return "blank"; if (value is JsonValue scalar) { if (scalar.TryGetValue<string>(out var text)) return "s:" + text; if (scalar.TryGetValue<bool>(out var flag)) return "b:" + flag; }
        return double.TryParse(value.ToString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var number) ? "n:" + number.ToString("R", CultureInfo.InvariantCulture) : "s:" + value;
    }
    private static JsonNode?[] SlicerMembers(XDocument cache, string field)
    {
        var definition = cache.Root?.Element(Sn + "cacheFields")?.Elements(Sn + "cacheField").FirstOrDefault(f => string.Equals(f.Attribute("name")?.Value, field, StringComparison.OrdinalIgnoreCase)) ?? throw new ArgumentException("The slicer field is not present in the pivot cache.");
        var members = definition.Element(Sn + "sharedItems")?.Elements().Select(SlicerValue).ToArray() ?? [];
        if (members.Length is < 1 or > 10000) throw new DocumentOperationException("SLICER_LIMIT", "A slicer requires 1–10,000 cached members."); return members;
    }
    private static JsonArray ReadSlicers(ArchivePackage package, string main, XDocument workbook, string worksheet)
    {
        var result = new JsonArray(); var caches = WorkbookSlicerCaches(package, main).ToArray(); var frames = SpreadsheetDrawingGeometry.SlicerFrames(package, worksheet);
        foreach (var (part, xml) in SlicerParts(package, worksheet, "slicer")) foreach (var slicer in xml.Root?.Elements(X14 + "slicer") ?? [])
        {
            if (result.Count >= 100) throw new DocumentOperationException("SLICER_LIMIT", "A worksheet exceeds the 100-control slicer budget.");
            var name = slicer.Attribute("name")?.Value ?? ""; var cache = caches.FirstOrDefault(c => c.Xml.Root?.Attribute("name")?.Value == slicer.Attribute("cache")?.Value); var field = cache.Xml?.Root?.Attribute("sourceName")?.Value ?? "";
            var item = new JsonObject { ["id"] = part + "#" + name, ["name"] = name, ["caption"] = slicer.Attribute("caption")?.Value ?? field, ["field"] = field, ["editable"] = false, ["items"] = new JsonArray() };
            try
            {
                if (cache.Xml is null || SlicerPivot(package, main, workbook, cache.Xml) is not { } pivot || cache.Xml.Root?.Element(X14 + "data")?.Element(X14 + "tabular") is not { } tabular) throw new DocumentOperationException("SLICER_BINDING", "This slicer uses a table, OLAP, missing or multiple-pivot binding. Its original control and filtering state are preserved.");
                var metadata = pivot.Xml.Descendants(Nawa + "pivot").FirstOrDefault(); var configuration = metadata is null ? null : JsonNode.Parse(metadata.Value) as JsonObject;
                var definition = PivotCache(package, main, workbook, pivot.Xml); var members = SlicerMembers(definition.Xml, field); var selected = tabular.Element(X14 + "items")?.Elements(X14 + "i").Where(i => IsTrue(i.Attribute("s"))).Select(i => (int?)i.Attribute("x") ?? -1).ToHashSet() ?? [];
                item["pivotId"] = pivot.Part; item["pivotSheetId"] = pivot.Sheet.Attribute("sheetId")?.Value; item["items"] = new JsonArray(members.Select((value, index) => (JsonNode)new JsonObject { ["index"] = index, ["value"] = value?.DeepClone(), ["label"] = value?.ToString() ?? "(blank)", ["selected"] = selected.Contains(index) }).ToArray());
                item["editable"] = configuration is not null && ((configuration["rowFields"] as JsonArray ?? []).Concat(configuration["columnFields"] as JsonArray ?? [])).Any(n => string.Equals(n?.ToString(), field, StringComparison.OrdinalIgnoreCase));
                if (item["editable"]?.ToString() != "true") item["warning"] = "This imported pivot layout is preserved. Native slicer changes require a pivot created by Nawa with this field on a row or column axis.";
            }
            catch (Exception error) when (error is DocumentOperationException or InvalidDataException or ArgumentException) { item["warning"] = error.Message; }
            if (frames.TryGetValue(name, out var frame)) foreach (var (key, value) in frame) item[key] = value?.DeepClone();
            result.Add(item);
        }
        return result;
    }
    private static void ApplyPivotMemberSelection(XDocument pivot, XDocument cache, string[] headers, JsonObject filters)
    {
        var fields = pivot.Root!.Element(Sn + "pivotFields")?.Elements(Sn + "pivotField").ToArray() ?? [];
        foreach (var (field, selected) in filters)
        {
            var index = Array.FindIndex(headers, h => string.Equals(h, field, StringComparison.OrdinalIgnoreCase)); if (index < 0 || index >= fields.Length) throw new InvalidDataException("The filtered pivot field is missing.");
            var members = SlicerMembers(cache, field); var keys = ((JsonArray)selected!).Select(SlicerValueKey).ToHashSet(StringComparer.Ordinal);
            if (keys.Any(key => !members.Any(m => SlicerValueKey(m) == key))) throw new DocumentOperationException("SLICER_STALE", "The slicer selection contains a member no longer present in the source. Clear or update that selection before refreshing.");
            fields[index].SetAttributeValue("showAll", "0"); fields[index].SetAttributeValue("multipleItemSelectionAllowed", "1");
            foreach (var item in fields[index].Element(Sn + "items")?.Elements(Sn + "item") ?? []) if ((int?)item.Attribute("x") is { } member && member >= 0 && member < members.Length) item.SetAttributeValue("h", keys.Contains(SlicerValueKey(members[member])) ? null : "1");
        }
    }
    private static int? ApplySlicerOperation(ArchivePackage package, string main, XDocument workbook, XElement entry, XDocument worksheet, string part, string operation, JsonObject args)
    {
        if (operation is not ("create_slicer" or "set_slicer_selection" or "delete_slicer")) return null;
        if (operation == "create_slicer")
        {
            if (ReadSlicers(package, main, workbook, part).Count >= 100) throw new DocumentOperationException("SLICER_LIMIT", "A worksheet can contain up to 100 slicer controls.");
            var pivotId = args.Required("pivotId", 1024); var pivots = Sheets(workbook).SelectMany(s => PivotParts(package, SheetPart(package, main, s)).Select(p => (p.Part, p.Xml, Sheet: s))).ToArray(); var pivot = pivots.FirstOrDefault(p => p.Part == pivotId); if (pivot.Xml is null) throw new ArgumentException("Choose an existing pivot table.");
            var config = JsonNode.Parse(pivot.Xml.Descendants(Nawa + "pivot").FirstOrDefault()?.Value ?? "null") as JsonObject ?? throw new DocumentOperationException("SLICER_LAYOUT", "Create a native pivot before adding an editable slicer.");
            var requested = args.Required("field", 32767); var field = ((config["rowFields"] as JsonArray ?? []).Concat(config["columnFields"] as JsonArray ?? [])).Select(n => n?.ToString() ?? "").FirstOrDefault(n => string.Equals(n, requested, StringComparison.OrdinalIgnoreCase)) ?? throw new ArgumentException("Choose an existing pivot row or column field.");
            if (WorkbookSlicerCaches(package, main).Any(c => c.Xml.Root?.Attribute("sourceName")?.Value == field && c.Xml.Descendants(X14 + "pivotTable").Any(p => p.Attribute("name")?.Value == pivot.Xml.Root!.Attribute("name")?.Value))) throw new ArgumentException("A slicer already controls this pivot field.");
            var cache = PivotCache(package, main, workbook, pivot.Xml); var members = SlicerMembers(cache.Xml, field); var selected = args["selectedValues"] as JsonArray ?? new JsonArray(members.Select(m => m?.DeepClone()).ToArray()); ValidateSlicerSelection(selected, members);
            var token = Guid.NewGuid().ToString("N"); var prefix = main[..(main.LastIndexOf('/') + 1)]; var cacheName = "NawaSlicer_" + token; var controlName = "NawaSlicerControl_" + token; var controlPart = prefix + "slicers/nawa-" + token + ".xml"; var slicerCachePart = prefix + "slicerCaches/nawa-" + token + ".xml";
            var id = EnsureSlicerCacheId(package, main, workbook, cache.Part, cache.Xml); var slicerCache = new XDocument(new XElement(X14 + "slicerCacheDefinition", new XAttribute("name", cacheName), new XAttribute("sourceName", field), new XElement(X14 + "pivotTables", new XElement(X14 + "pivotTable", new XAttribute("tabId", pivot.Sheet.Attribute("sheetId")!.Value), new XAttribute("name", pivot.Xml.Root!.Attribute("name")!.Value))), new XElement(X14 + "data", new XElement(X14 + "tabular", new XAttribute("pivotCacheId", id), new XAttribute("crossFilter", "showItemsWithDataAtTop")))));
            SetSlicerMembers(slicerCache, members, selected); package.SetXml(slicerCachePart, slicerCache);
            var caption = args.Text("caption", field); if (caption.Length is < 1 or > 255) throw new ArgumentException("Slicer captions contain 1–255 characters.");
            package.SetXml(controlPart, new XDocument(new XElement(X14 + "slicers", new XElement(X14 + "slicer", new XAttribute("name", controlName), new XAttribute("cache", cacheName), new XAttribute("caption", caption), new XAttribute("rowHeight", 241300)))));
            package.AddContentType(controlPart, "application/vnd.ms-excel.slicer+xml"); package.AddContentType(slicerCachePart, "application/vnd.ms-excel.slicerCache+xml");
            var controlRid = "rNawaSlicer" + token; var cacheRid = "rNawaSlicerCache" + token;
            package.AddRelationship(part, controlRid, "http://schemas.microsoft.com/office/2007/relationships/slicer", "/" + controlPart); package.AddRelationship(main, cacheRid, "http://schemas.microsoft.com/office/2007/relationships/slicerCache", "/" + slicerCachePart);
            AddSlicerExtension(worksheet, SlicerListExtension, "slicerList", "slicer", controlRid); AddSlicerExtension(workbook, SlicerCachesExtension, "slicerCaches", "slicerCache", cacheRid);
            var names = workbook.Root!.Element(Sn + "definedNames"); if (names is null) { names = new XElement(Sn + "definedNames"); var next = workbook.Root.Elements().FirstOrDefault(e => e.Name.LocalName is "calcPr" or "oleSize" or "customWorkbookViews" or "pivotCaches" or "smartTagPr" or "smartTagTypes" or "webPublishing" or "fileRecoveryPr" or "webPublishObjects" or "extLst"); if (next is null) workbook.Root.Add(names); else next.AddBeforeSelf(names); }
            names.Add(new XElement(Sn + "definedName", new XAttribute("name", cacheName), "#N/A")); CreateSlicerFrame(package, main, part, worksheet, controlName, args.Text("address", "J2")); package.SetXml(part, worksheet);
            ApplyNativeSlicerFilter(package, main, workbook, pivot.Part, pivot.Xml, field, selected); return 1;
        }
        var identity = args.Required("slicerId", 2048); var separator = identity.LastIndexOf('#'); if (separator < 0) throw new ArgumentException("Choose a slicer ID returned by documents.read."); var owner = identity[..separator]; var name = identity[(separator + 1)..];
        var control = SlicerParts(package, part, "slicer").FirstOrDefault(p => p.Part == owner); var slicer = control.Xml?.Root?.Elements(X14 + "slicer").SingleOrDefault(s => s.Attribute("name")?.Value == name) ?? throw new ArgumentException("The slicer is not on this worksheet.");
        var source = WorkbookSlicerCaches(package, main).FirstOrDefault(c => c.Xml.Root?.Attribute("name")?.Value == slicer.Attribute("cache")?.Value); if (source.Xml is null) throw new InvalidDataException("The slicer cache is missing.");
        var fieldName = source.Xml.Root!.Attribute("sourceName")?.Value ?? ""; var bound = SlicerPivot(package, main, workbook, source.Xml);
        if (operation == "set_slicer_selection")
        {
            if (bound is null || source.Xml.Root.Element(X14 + "data")?.Element(X14 + "tabular") is null) throw new DocumentOperationException("SLICER_BINDING", "This slicer's imported binding is preserved but cannot be filtered by the native pivot engine.");
            var members = SlicerMembers(PivotCache(package, main, workbook, bound.Value.Xml).Xml, fieldName); var selected = args["selectedValues"] as JsonArray ?? throw new ArgumentException("Supply selectedValues, including null for a blank member."); ValidateSlicerSelection(selected, members);
            ApplyNativeSlicerFilter(package, main, workbook, bound.Value.Part, bound.Value.Xml, fieldName, selected); return 1;
        }
        slicer.Remove(); RemoveSlicerFrame(package, part, worksheet, name);
        if (control.Xml!.Root!.Elements(X14 + "slicer").Any()) package.SetXml(owner, control.Xml); else RemoveSlicerPart(package, part, worksheet, owner);
        package.SetXml(part, worksheet);
        var cacheNameToRemove = source.Xml.Root.Attribute("name")!.Value; var stillUsed = Sheets(workbook).SelectMany(s => SlicerParts(package, SheetPart(package, main, s), "slicer")).Any(p => p.Xml.Descendants(X14 + "slicer").Any(s => s.Attribute("cache")?.Value == cacheNameToRemove));
        if (!stillUsed)
        {
            RemoveSlicerPart(package, main, workbook, source.Part); workbook.Descendants(Sn + "definedName").Where(n => n.Attribute("name")?.Value == cacheNameToRemove && n.Value == "#N/A").Remove();
            if (bound is { } pivot && pivot.Xml.Descendants(Nawa + "pivot").Any()) ApplyNativeSlicerFilter(package, main, workbook, pivot.Part, pivot.Xml, fieldName, null);
        }
        return 1;
    }
    private static void ValidateSlicerSelection(JsonArray selected, JsonNode?[] members)
    {
        if (selected.Count is < 1 or > 10000) throw new ArgumentException("Select at least one slicer member; select all members to clear its filter."); var keys = members.Select(SlicerValueKey).ToHashSet(StringComparer.Ordinal);
        if (selected.Any(v => !keys.Contains(SlicerValueKey(v))) || selected.Select(SlicerValueKey).Distinct(StringComparer.Ordinal).Count() != selected.Count) throw new DocumentOperationException("SLICER_STALE", "The selection contains duplicate or unavailable cached members. Refresh the slicer and review the selection.");
    }
    private static void ApplyNativeSlicerFilter(ArchivePackage package, string main, XDocument workbook, string pivotPart, XDocument pivot, string field, JsonArray? selected)
    {
        var metadata = pivot.Descendants(Nawa + "pivot").FirstOrDefault() ?? throw new DocumentOperationException("SLICER_LAYOUT", "Native filtering requires a pivot created by Nawa. The imported layout is preserved."); var config = JsonNode.Parse(metadata.Value)!.AsObject();
        if (!((config["rowFields"] as JsonArray ?? []).Concat(config["columnFields"] as JsonArray ?? [])).Any(n => string.Equals(n?.ToString(), field, StringComparison.OrdinalIgnoreCase))) throw new DocumentOperationException("SLICER_FIELD", "The slicer field must be a pivot row or column field.");
        var filters = config["slicerFilters"] as JsonObject ?? new(); if (config["slicerFilters"] is null) config["slicerFilters"] = filters;
        if (selected is null) filters.Remove(field); else
        {
            var members = SlicerMembers(PivotCache(package, main, workbook, pivot).Xml, field); ValidateSlicerSelection(selected, members);
            if (members.Select(SlicerValueKey).Distinct(StringComparer.Ordinal).Count() == selected.Count) filters.Remove(field); else filters[field] = selected.DeepClone();
        }
        var source = Sheets(workbook).FirstOrDefault(s => s.Attribute("sheetId")?.Value == config.Text("sheetId")) ?? throw new InvalidDataException("The pivot source worksheet is missing."); CreatePivot(package, main, workbook, source, config, pivotPart);
    }
    private static void RefreshNativeSlicers(ArchivePackage package, string main, XDocument workbook, string worksheet, string pivotPart)
    {
        var pivot = package.Xml(pivotPart); var config = JsonNode.Parse(pivot.Descendants(Nawa + "pivot").Single().Value)!.AsObject(); var cache = PivotCache(package, main, workbook, pivot);
        foreach (var (part, slicer) in WorkbookSlicerCaches(package, main).Where(c => c.Xml.Descendants(X14 + "pivotTable").Any(p => p.Attribute("name")?.Value == pivot.Root!.Attribute("name")?.Value)))
        {
            if (slicer.Root?.Element(X14 + "data")?.Element(X14 + "tabular") is not { } tabular) continue; var field = slicer.Root.Attribute("sourceName")?.Value ?? ""; var members = SlicerMembers(cache.Xml, field);
            var selected = config["slicerFilters"]?[field] as JsonArray ?? new JsonArray(members.Select(m => m?.DeepClone()).ToArray()); ValidateSlicerSelection(selected, members); SetSlicerMembers(slicer, members, selected);
            tabular.SetAttributeValue("pivotCacheId", EnsureSlicerCacheId(package, main, workbook, cache.Part, cache.Xml)); package.SetXml(part, slicer);
        }
    }
    private static void SetSlicerMembers(XDocument slicer, JsonNode?[] members, JsonArray selected)
    {
        var tabular = slicer.Root!.Element(X14 + "data")!.Element(X14 + "tabular")!; var keys = selected.Select(SlicerValueKey).ToHashSet(StringComparer.Ordinal); var items = new XElement(X14 + "items", new XAttribute("count", members.Length), members.Select((m, i) => new XElement(X14 + "i", new XAttribute("x", i), keys.Contains(SlicerValueKey(m)) ? new XAttribute("s", "1") : null)));
        if (tabular.Element(X14 + "items") is { } existing) existing.ReplaceWith(items); else tabular.AddFirst(items);
    }
    private static uint EnsureSlicerCacheId(ArchivePackage package, string main, XDocument workbook, string part, XDocument cache)
    {
        if ((uint?)cache.Descendants(X14 + "pivotCacheDefinition").FirstOrDefault()?.Attribute("pivotCacheId") is uint existing && existing > 0) return existing;
        var ids = workbook.Descendants(Sn + "pivotCache").Select(c => package.Xml(package.RelatedPart(main, c.Attribute(R + "id")!.Value))).SelectMany(c => c.Descendants(X14 + "pivotCacheDefinition")).Select(e => (uint?)e.Attribute("pivotCacheId") ?? 0); var maximum = ids.DefaultIfEmpty().Max(); if (maximum == uint.MaxValue) throw new InvalidDataException("Slicer cache identifiers are exhausted."); var id = maximum + 1;
        var ext = cache.Root!.Element(Sn + "extLst"); if (ext is null) { ext = new XElement(Sn + "extLst"); cache.Root.Add(ext); } var value = ext.Elements(Sn + "ext").FirstOrDefault(e => e.Attribute("uri")?.Value == SlicerPivotExtension); if (value is null) { value = new XElement(Sn + "ext", new XAttribute("uri", SlicerPivotExtension)); ext.Add(value); }
        var definition = value.Element(X14 + "pivotCacheDefinition"); if (definition is null) { definition = new XElement(X14 + "pivotCacheDefinition"); value.Add(definition); } definition.SetAttributeValue("pivotCacheId", id); package.SetXml(part, cache); return id;
    }
    private static void AddSlicerExtension(XDocument xml, string uri, string container, string child, string id)
    {
        var extensions = xml.Root!.Element(Sn + "extLst"); if (extensions is null) { extensions = new XElement(Sn + "extLst"); xml.Root.Add(extensions); } var extension = extensions.Elements(Sn + "ext").FirstOrDefault(e => e.Attribute("uri")?.Value == uri); if (extension is null) { extension = new XElement(Sn + "ext", new XAttribute("uri", uri)); extensions.Add(extension); }
        var list = extension.Element(X14 + container); if (list is null) { list = new XElement(X14 + container); extension.Add(list); } list.Add(new XElement(X14 + child, new XAttribute(R + "id", id)));
    }
    private static void CreateSlicerFrame(ArchivePackage package, string main, string worksheet, XDocument xml, string name, string address)
    {
        var d = SpreadsheetImages.D; var a = SpreadsheetImages.A; var mc = (XNamespace)"http://schemas.openxmlformats.org/markup-compatibility/2006"; var sle = (XNamespace)"http://schemas.microsoft.com/office/drawing/2010/slicer";
        var part = EnsureImageDrawing(package, main, worksheet, xml); var drawing = package.Xml(part); var id = drawing.Descendants(d + "cNvPr").Select(e => (uint?)e.Attribute("id") ?? 0).DefaultIfEmpty().Max(); if (id > uint.MaxValue - 2) throw new InvalidDataException("The drawing identifiers are exhausted."); var at = ParseAddress(address.ToUpperInvariant());
        var frame = new XElement(d + "graphicFrame", new XAttribute("macro", ""), new XElement(d + "nvGraphicFramePr", new XElement(d + "cNvPr", new XAttribute("id", id + 1), new XAttribute("name", name)), new XElement(d + "cNvGraphicFramePr")), new XElement(d + "xfrm", new XElement(a + "off", new XAttribute("x", 0), new XAttribute("y", 0)), new XElement(a + "ext", new XAttribute("cx", 0), new XAttribute("cy", 0))), new XElement(a + "graphic", new XElement(a + "graphicData", new XAttribute("uri", sle.NamespaceName), new XElement(sle + "slicer", new XAttribute("name", name)))));
        var fallback = new XElement(d + "sp", new XAttribute("macro", ""), new XAttribute("textlink", ""), new XElement(d + "nvSpPr", new XElement(d + "cNvPr", new XAttribute("id", id + 2), new XAttribute("name", name + " Fallback")), new XElement(d + "cNvSpPr")), new XElement(d + "spPr", new XElement(a + "prstGeom", new XAttribute("prst", "rect"), new XElement(a + "avLst")), new XElement(a + "noFill"), new XElement(a + "ln", new XElement(a + "noFill"))));
        var alternative = new XElement(mc + "AlternateContent", new XAttribute(XNamespace.Xmlns + "mc", mc), new XElement(mc + "Choice", new XAttribute(XNamespace.Xmlns + "sle", sle), new XAttribute("Requires", "sle"), frame), new XElement(mc + "Fallback", fallback));
        drawing.Root!.Add(ImageAnchor(at.Column, (int)at.Row, 0, 0, 220, 300, alternative)); package.SetXml(part, drawing);
    }
    private static void RemoveSlicerFrame(ArchivePackage package, string worksheet, XDocument xml, string name)
    {
        var sle = (XNamespace)"http://schemas.microsoft.com/office/drawing/2010/slicer";
        foreach (var reference in xml.Root!.Elements(Sn + "drawing"))
        {
            var part = package.RelatedPart(worksheet, reference.Attribute(R + "id")?.Value ?? ""); var drawing = package.Xml(part);
            foreach (var anchor in drawing.Root!.Elements().Where(a => a.Descendants(sle + "slicer").Any(s => s.Attribute("name")?.Value == name)).ToArray())
            { if (anchor.Descendants(sle + "slicer").Any(s => s.Attribute("name")?.Value != name) || anchor.Descendants(SpreadsheetImages.D + "grpSp").Any()) throw new DocumentOperationException("SLICER_GROUP", "The control shares a grouped drawing anchor. Separate it before deletion."); anchor.Remove(); }
            package.SetXml(part, drawing);
        }
    }
    private static void RemoveSlicerPart(ArchivePackage package, string owner, XDocument xml, string part)
    {
        var path = ArchivePackage.RelationshipsPart(owner); var relationships = package.Xml(path); var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var relation in relationships.Root!.Elements().Where(r => r.Attribute("TargetMode")?.Value != "External" && ArchivePackage.ResolvePart(owner, r.Attribute("Target")?.Value ?? "") == part).ToArray()) { ids.Add(relation.Attribute("Id")!.Value); relation.Remove(); }
        package.SetXml(path, relationships);
        foreach (var reference in xml.Descendants().Where(e => e.Name.Namespace == X14 && e.Attribute(R + "id") is { } id && ids.Contains(id.Value)).ToArray()) reference.Remove();
        foreach (var empty in xml.Descendants().Where(e => e.Name.Namespace == X14 && (e.Name.LocalName is "slicerList" or "slicerCaches") && !e.HasElements).ToArray()) empty.Remove();
        foreach (var empty in xml.Root!.Element(Sn + "extLst")?.Elements().Where(e => !e.HasElements).ToArray() ?? []) empty.Remove(); if (xml.Root.Element(Sn + "extLst") is { HasElements: false } extensions) extensions.Remove();
        package.Remove(part); package.Remove(ArchivePackage.RelationshipsPart(part)); var types = package.Xml("[Content_Types].xml"); types.Root!.Elements().Where(e => e.Attribute("PartName")?.Value == "/" + part).Remove(); package.SetXml("[Content_Types].xml", types);
    }
}
