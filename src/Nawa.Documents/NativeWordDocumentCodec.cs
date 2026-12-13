using System.Runtime.CompilerServices;
using System.Globalization;
using System.Xml.Linq;
using ProEdit.Documents;
using ProEdit.OpenXml;

namespace Nawa.Documents;

/// <summary>
/// Bridges Word's whole-paragraph revision markup to native block revisions.
/// The parity cases were reviewed against GenOffice f444c55, revisions 1c86c17
/// and ca749c8 (Apache-2.0). This adapter uses bounded XML APIs, not a JS engine.
/// </summary>
public static class NativeWordDocumentCodec
{
    private static readonly XNamespace W = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";
    private static readonly XNamespace M = "http://schemas.openxmlformats.org/officeDocument/2006/math";
    private static readonly XNamespace Wp = "http://schemas.openxmlformats.org/drawingml/2006/wordprocessingDrawing";
    private static readonly XNamespace Wps = "http://schemas.microsoft.com/office/word/2010/wordprocessingShape";
    private static readonly XNamespace A = "http://schemas.openxmlformats.org/drawingml/2006/main";
    private sealed record OriginalRevision(XAttribute[] WrapperAttributes, XAttribute[] MarkAttributes);
    private sealed record SourceMetadata(Dictionary<string, OriginalRevision> Revisions, Dictionary<string, XElement> ContentControls);
    private static readonly ConditionalWeakTable<Document, SourceMetadata> Originals = new();

    public static Document Load(byte[] bytes)
    {
        var package = new ArchivePackage(bytes); var originals = new Dictionary<string, OriginalRevision>(StringComparer.Ordinal); var changed = false;
        var controls = new Dictionary<string, XElement>(StringComparer.Ordinal); var temporary = new Dictionary<string, RevisionInfo>(StringComparer.Ordinal);
        var watermarks = new Dictionary<string, List<NativeWordAuthoring.Watermark>>(StringComparer.Ordinal);
        var markerPrefix = "nawa-import-revision-" + Guid.NewGuid().ToString("N") + "-";
        var occupiedIds = new HashSet<int>();
        foreach (var path in WordTextParts(package)) foreach (var properties in package.Xml(path).Descendants(W + "sdtPr"))
        {
            var id = (string?)properties.Element(W + "id")?.Attribute(W + "val");
            if (id is not null) { controls.TryAdd(id, new XElement(properties)); if (int.TryParse(id, NumberStyles.Integer, CultureInfo.InvariantCulture, out var number)) occupiedIds.Add(number); }
        }
        var nextId = int.MinValue;
        foreach (var path in WordTextParts(package))
        {
            var xml = package.Xml(path); var modified = false;
            // ProEdit 0.1.0 treats header WPS drawings as passthrough XML and
            // includes their coordinate/text content in the parent paragraph.
            // Import our explicit watermark model directly instead, preserving
            // centered anchoring and avoiding duplicated visible header text.
            foreach (var drawing in xml.Descendants(W + "drawing").Where(element => element.Descendants(Wp + "docPr").Any(properties => (string?)properties.Attribute("name") == NativeWordAuthoring.WatermarkName)).ToArray())
            {
                if (drawing.Descendants(Wps + "txbx").FirstOrDefault() is not { } box) continue;
                var text = string.Concat(box.Descendants(W + "t").Select(element => element.Value));
                var fontSize = ((float?)box.Descendants(W + "sz").FirstOrDefault()?.Attribute(W + "val") ?? 96) / 2;
                var font = (string?)box.Descendants(W + "rFonts").FirstOrDefault()?.Attribute(W + "ascii") ?? "Arial";
                var color = "#" + ((string?)box.Descendants(W + "color").FirstOrDefault()?.Attribute(W + "val") ?? "C7CBD1");
                var rotation = ((float?)drawing.Descendants(A + "xfrm").FirstOrDefault()?.Attribute("rot") ?? 0) / 60000;
                var extent = drawing.Descendants(Wp + "extent").FirstOrDefault();
                var width = ((float?)extent?.Attribute("cx") ?? 5905500) / 9525; var height = ((float?)extent?.Attribute("cy") ?? 1371600) / 9525;
                if (text.Length > 200 || !float.IsFinite(fontSize) || fontSize is < 8 or > 120 || !float.IsFinite(width + height + rotation) || width is <= 0 or > 10000 || height is <= 0 or > 10000) throw new InvalidDataException("A Nawa watermark exceeds the native limits.");
                if (!watermarks.TryGetValue(path, out var list)) watermarks.Add(path, list = []);
                list.Add(new(text, fontSize, font, OfficeThemePresets.Color(color), rotation, width, height));
                var run = drawing.Parent; var paragraph = drawing.Ancestors(W + "p").FirstOrDefault(); drawing.Remove(); if (run?.Name == W + "r" && !run.Elements().Any(element => element.Name != W + "rPr")) run.Remove();
                if (paragraph is not null && paragraph.Elements().All(element => element.Name == W + "pPr" || element.Name == W + "r" && element.Elements().All(child => child.Name == W + "rPr" || child.Name == W + "t" && string.IsNullOrEmpty(child.Value)))) paragraph.Remove();
                modified = true;
            }
            foreach (var paragraph in xml.Descendants(W + "p").ToArray())
            {
                var properties = paragraph.Element(W + "pPr");
                if (properties?.Element(W + "sectPr") is not null) continue;
                var markers = properties?.Element(W + "rPr")?.Elements().Where(element => element.Name == W + "ins" || element.Name == W + "del").ToArray() ?? [];
                if (markers.Length != 1) continue;
                var kind = markers[0].Name.LocalName;
                var body = paragraph.Elements().Where(element => element.Name != W + "pPr").ToArray();
                var wrappers = body.Where(element => element.Name == W + kind).ToArray();
                if (wrappers.Length == 0 || body.Except(wrappers).Any(HasVisibleContent)) continue;
                if (body.Any(element => element.Name == W + (kind == "ins" ? "del" : "ins"))) continue;
                var wrapper = wrappers[0];
                originals.TryAdd(Key(wrapper), new(wrapper.Attributes().Select(attribute => new XAttribute(attribute)).ToArray(), markers[0].Attributes().Select(attribute => new XAttribute(attribute)).ToArray()));
                var copy = new XElement(paragraph); var markProperties = copy.Element(W + "pPr")?.Element(W + "rPr");
                markProperties?.Elements(W + kind).Remove(); if (markProperties is not null && !markProperties.HasElements && !markProperties.HasAttributes) markProperties.Remove();
                foreach (var runWrapper in copy.Elements(W + kind).ToArray()) runWrapper.ReplaceWith(runWrapper.Nodes().ToArray());
                if (kind == "del") RenameDeletedText(copy, false);
                // The OpenXML SDK treats w:del at block level as a leaf element.
                // A temporary SDT safely carries the real paragraph through parsing;
                // the marker is converted to native revisions immediately afterward.
                while (occupiedIds.Contains(nextId)) nextId++;
                var temporaryId = nextId++; occupiedIds.Add(temporaryId); var tag = markerPrefix + temporaryId.ToString(CultureInfo.InvariantCulture);
                temporary.Add(tag, new RevisionInfo { Kind = kind == "ins" ? RevisionKind.Insert : RevisionKind.Delete,
                    Id = int.TryParse((string?)wrapper.Attribute(W + "id"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var revisionId) ? revisionId : null,
                    Author = (string?)wrapper.Attribute(W + "author"),
                    Date = DateTimeOffset.TryParse((string?)wrapper.Attribute(W + "date"), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var date) ? date : null });
                paragraph.ReplaceWith(new XElement(W + "sdt", new XElement(W + "sdtPr", new XElement(W + "id", new XAttribute(W + "val", temporaryId)),
                    new XElement(W + "tag", new XAttribute(W + "val", tag))), new XElement(W + "sdtContent", copy)));
                modified = true;
            }
            if (modified) { package.SetXml(path, xml); changed = true; }
        }
        using var stream = new MemoryStream(changed ? package.Build() : bytes, false);
        var document = new DocxImporter().Load(stream);
        NativeWordZoteroMetadata.Load(document, package);
        NativeWordInk.RestoreAnchors(document);
        if (watermarks.Count > 0) RestoreWatermarks(package, document, watermarks);
        foreach (var blocks in StoryBlocks(document)) RestoreNativeRevisions(blocks, temporary, document.Revisions);
        Originals.Add(document, new(originals, controls)); return document;
    }

    public static byte[] Save(Document document)
    {
        ArgumentNullException.ThrowIfNull(document); using var stream = new MemoryStream(); new DocxExporter().Save(NativeWordInk.PrepareExport(document), stream);
        var bytes = stream.ToArray(); var package = new ArchivePackage(bytes); var changed = false; Originals.TryGetValue(document, out var originals);
        uint drawingId = 1;
        foreach (var path in WordTextParts(package))
        {
            var xml = package.Xml(path); var modified = false;
            foreach (var wrapper in xml.Descendants().Where(element => element.Name == W + "ins" || element.Name == W + "del").ToArray())
            {
                var paragraphs = wrapper.Elements().ToArray();
                if (paragraphs.Length == 0 || paragraphs.Any(element => element.Name != W + "p")) continue;
                OriginalRevision? original = null; originals?.Revisions.TryGetValue(Key(wrapper), out original);
                var attributes = original?.WrapperAttributes ?? wrapper.Attributes().ToArray();
                var markerAttributes = original?.MarkAttributes ?? attributes;
                var replacement = new List<XElement>();
                foreach (var paragraph in paragraphs)
                {
                    var copy = new XElement(paragraph); var properties = copy.Element(W + "pPr");
                    if (properties is null) { properties = new XElement(W + "pPr"); copy.AddFirst(properties); }
                    var markProperties = properties.Element(W + "rPr");
                    if (markProperties is null) { markProperties = new XElement(W + "rPr"); var section = properties.Element(W + "sectPr"); if (section is null) properties.Add(markProperties); else section.AddBeforeSelf(markProperties); }
                    markProperties.Elements(wrapper.Name).Remove(); markProperties.Add(new XElement(wrapper.Name, markerAttributes.Select(attribute => new XAttribute(attribute))));
                    var contents = copy.Nodes().Where(node => !ReferenceEquals(node, properties)).ToArray();
                    foreach (var node in contents) node.Remove();
                    var runWrapper = new XElement(wrapper.Name, attributes.Select(attribute => new XAttribute(attribute)), contents);
                    if (wrapper.Name == W + "del") RenameDeletedText(runWrapper, true);
                    copy.Add(runWrapper); replacement.Add(copy);
                }
                wrapper.ReplaceWith(replacement); modified = true;
            }
            if (originals is not null) foreach (var properties in xml.Descendants(W + "sdtPr"))
            {
                var id = (string?)properties.Element(W + "id")?.Attribute(W + "val");
                if (id is null || !originals.ContentControls.TryGetValue(id, out var source)) continue;
                // Preserve unsupported SDT type/extension metadata, including TOC
                // docPartObj. Native changes to supported properties still win.
                modified |= PreserveControlMetadata(properties, source);
            }
            // Solid Word shading still needs its explicit clear pattern value.
            foreach (var shading in xml.Descendants(W + "shd").Where(element => element.Attribute(W + "val") is null))
            { shading.SetAttributeValue(W + "val", "clear"); modified = true; }
            foreach (var paragraph in xml.Descendants(W + "p"))
                if (paragraph.Element(W + "pPr") is { } properties && !ReferenceEquals(paragraph.Elements().FirstOrDefault(), properties))
                { properties.Remove(); paragraph.AddFirst(properties); modified = true; }
            // OMML requires a degree element even for a square root. An empty
            // hidden degree preserves the native square-root model and is valid
            // Word markup, unlike exporting only the radicand.
            foreach (var radical in xml.Descendants(M + "rad"))
            {
                if (radical.Element(M + "deg") is null)
                {
                    var properties = radical.Element(M + "radPr"); if (properties is null) { properties = new XElement(M + "radPr"); radical.AddFirst(properties); }
                    if (properties.Element(M + "degHide") is null) properties.Add(new XElement(M + "degHide", new XAttribute(M + "val", 1)));
                    properties.AddAfterSelf(new XElement(M + "deg")); modified = true;
                }
            }
            foreach (var nary in xml.Descendants(M + "nary"))
            {
                var properties = nary.Element(M + "naryPr");
                if (properties?.Element(M + "chr")?.Attribute(M + "val") is { Value: "SUM" } symbol) { symbol.Value = "∑"; modified = true; }
                foreach (var (part, hidden) in new[] { ("sub", "subHide"), ("sup", "supHide") }) if (nary.Element(M + part) is null)
                {
                    if (properties is null) { properties = new XElement(M + "naryPr"); nary.AddFirst(properties); }
                    if (properties.Element(M + hidden) is null) properties.Add(new XElement(M + hidden, new XAttribute(M + "val", 1)));
                    var before = part == "sub" ? nary.Element(M + "sup") ?? nary.Element(M + "e") : nary.Element(M + "e");
                    if (before is null) nary.Add(new XElement(M + part)); else before.AddBeforeSelf(new XElement(M + part)); modified = true;
                }
            }
            // ProEdit 0.1.0 emits docPr id=1 for every drawing. Word requires
            // document-wide unique drawing IDs even inside revision wrappers.
            foreach (var properties in xml.Descendants(Wp + "docPr"))
            {
                var id = drawingId++.ToString(CultureInfo.InvariantCulture);
                if ((string?)properties.Attribute("id") != id) { properties.SetAttributeValue("id", id); modified = true; }
            }
            // The native exporter appends newly defined header references after
            // page properties. Section references must precede those properties.
            foreach (var section in xml.Descendants(W + "sectPr")) modified |= OrderChildren(section,
                "headerReference", "footerReference", "footnotePr", "endnotePr", "type", "pgSz", "pgMar", "paperSrc", "pgBorders", "lnNumType", "pgNumType", "cols", "formProt", "vAlign", "noEndnote", "titlePg", "textDirection", "bidi", "rtlGutter", "docGrid", "printerSettings", "sectPrChange");
            foreach (var anchor in xml.Descendants(Wp + "anchor").Where(element => element.Attribute("locked") is null))
            { anchor.SetAttributeValue("locked", 0); modified = true; }
            foreach (var shape in xml.Descendants(Wps + "wsp"))
                modified |= OrderChildren(shape, Wps, "cNvPr", "cNvSpPr", "cNvCnPr", "spPr", "style", "extLst", "txbx", "linkedTxbx", "bodyPr");
            if (modified) { package.SetXml(path, xml); changed = true; }
        }
        if (package.Contains("word/numbering.xml"))
        {
            var numbering = package.Xml("word/numbering.xml"); var modified = false;
            if (numbering.Root is { } root) modified |= OrderChildren(root, "numPicBullet", "abstractNum", "num", "numIdMacAtCleanup");
            foreach (var definition in numbering.Descendants(W + "abstractNum")) modified |= OrderChildren(definition, "nsid", "multiLevelType", "tmpl", "name", "styleLink", "numStyleLink", "lvl");
            foreach (var level in numbering.Descendants(W + "lvl")) modified |= OrderChildren(level, "start", "numFmt", "lvlRestart", "pStyle", "isLgl", "suff", "lvlText", "lvlPicBulletId", "legacy", "lvlJc", "pPr", "rPr");
            if (modified) { package.SetXml("word/numbering.xml", numbering); changed = true; }
        }
        changed |= NativeWordZoteroMetadata.Save(document, package);
        changed |= NativeWordInkPackage.CompleteExport(package);
        return changed ? package.Build() : bytes;
    }
    private static bool PreserveControlMetadata(XElement current, XElement source)
    {
        XNamespace w14 = "http://schemas.microsoft.com/office/word/2010/wordml";
        var known = new HashSet<XName> { W + "id", W + "tag", W + "alias", W + "lock", W + "placeholder", W + "showingPlcHdr", W + "dataBinding", W + "date", W + "dropDownList", W + "comboBox", w14 + "checkbox" };
        var types = new HashSet<XName> { W + "text", W + "richText", W + "picture", W + "docPartObj", W + "docPartList", W + "group", W + "citation", W + "equation", W + "bibliography", W + "date", W + "dropDownList", W + "comboBox", w14 + "checkbox" };
        var changed = false;
        foreach (var original in source.Elements())
        {
            var saved = current.Element(original.Name);
            if (saved is null)
            {
                // Removing a title/tag/lock or changing a supported control type is
                // an intentional edit, not missing extension data to resurrect.
                if (known.Contains(original.Name) || types.Contains(original.Name) && current.Elements().Any(element => types.Contains(element.Name))) continue;
                current.Add(new XElement(original)); changed = true; continue;
            }
            // Preserve formatting metadata that this model does not expose, while
            // keeping current checked/date/list values authoritative.
            HashSet<XName>? managedChildren = original.Name == w14 + "checkbox" ? new HashSet<XName> { w14 + "checked" }
                : original.Name == W + "date" ? [W + "dateFormat"]
                : original.Name == W + "dropDownList" || original.Name == W + "comboBox" ? [W + "listItem"] : null;
            if (managedChildren is null) continue;
            foreach (var child in original.Elements()) if (!managedChildren.Contains(child.Name) && saved.Element(child.Name) is null)
            { saved.Add(new XElement(child)); changed = true; }
        }
        return changed;
    }
    private static void RestoreWatermarks(ArchivePackage package, Document document, Dictionary<string, List<NativeWordAuthoring.Watermark>> watermarks)
    {
        var main = package.MainPart(); var sections = package.Xml(main).Descendants(W + "sectPr").ToArray(); var restored = new HashSet<HeaderFooter>();
        for (var index = 0; index < sections.Length; index++) foreach (var reference in sections[index].Elements(W + "headerReference"))
        {
            var id = (string?)reference.Attribute(ArchivePackage.RelationshipIds + "id"); if (id is null) continue;
            var part = package.RelatedPart(main, id); if (!watermarks.TryGetValue(part, out var models)) continue;
            var section = index < document.Sections.Count ? document.Sections[index] : null;
            var header = (string?)reference.Attribute(W + "type") switch { "first" => section?.FirstHeader ?? document.FirstHeader, "even" => section?.EvenHeader ?? document.EvenHeader, _ => section?.Header ?? document.Header };
            if (!restored.Add(header)) continue;
            foreach (var model in models) NativeWordAuthoring.AttachWatermark(header, model);
        }
    }
    private static bool OrderChildren(XElement parent, params string[] sequence)
        => OrderChildren(parent, W, sequence);
    private static bool OrderChildren(XElement parent, XNamespace ns, params string[] sequence)
    {
        var children = parent.Elements().ToArray();
        var ordered = children.OrderBy(element => { var index = element.Name.Namespace == ns ? Array.IndexOf(sequence, element.Name.LocalName) : -1; return index < 0 ? int.MaxValue : index; }).ToArray();
        if (children.SequenceEqual(ordered)) return false;
        foreach (var child in children) child.Remove(); parent.Add(ordered); return true;
    }
    private static IEnumerable<List<Block>> StoryBlocks(Document document)
    {
        yield return document.Blocks;
        foreach (var section in document.Sections)
        {
            yield return section.Header.Blocks; yield return section.Footer.Blocks; yield return section.FirstHeader.Blocks;
            yield return section.FirstFooter.Blocks; yield return section.EvenHeader.Blocks; yield return section.EvenFooter.Blocks;
        }
        foreach (var note in document.Footnotes.Values) yield return note.Blocks;
        foreach (var note in document.Endnotes.Values) yield return note.Blocks;
        foreach (var comment in document.Comments.Values) yield return comment.Blocks;
    }
    private static void RestoreNativeRevisions(List<Block> blocks, Dictionary<string, RevisionInfo> temporary, DocumentRevisions revisions)
    {
        var pending = new Dictionary<int, RevisionInfo>();
        for (var index = 0; index < blocks.Count; index++)
        {
            if (blocks[index] is ContentControlStartBlock start && start.Properties.Id is { } id && start.Properties.Tag is { } tag && temporary.TryGetValue(tag, out var info))
            { var revision = revisions.AddOrUpdate(info); pending.Add(id, revision); blocks[index] = new RevisionStartBlock(revision); }
            else if (blocks[index] is ContentControlEndBlock end && end.Id is { } endId && pending.Remove(endId, out var revision))
                blocks[index] = new RevisionEndBlock(revision.Kind, revision.Id);
            else if (blocks[index] is TableBlock table)
                foreach (var row in table.Rows) foreach (var cell in row.Cells) RestoreNativeRevisions(cell.Blocks, temporary, revisions);
        }
        if (pending.Count != 0) throw new InvalidDataException("A tracked paragraph could not be imported without losing its revision boundary.");
    }
    private static bool HasVisibleContent(XElement element) => element.DescendantsAndSelf().Any(node => node.Name.Namespace == W
        && node.Name.LocalName is "t" or "delText" or "instrText" or "delInstrText" or "drawing" or "pict" or "tab" or "br" or "sym" or "object");
    private static string Key(XElement element) => element.Name.LocalName + "|" + (string?)element.Attribute(W + "id") + "|" + (string?)element.Attribute(W + "author");
    private static void RenameDeletedText(XElement root, bool deleted)
    {
        foreach (var element in root.Descendants().Where(element => element.Name == W + (deleted ? "t" : "delText") || element.Name == W + (deleted ? "instrText" : "delInstrText")).ToArray())
            element.Name = W + (element.Name.LocalName is "t" or "delText" ? deleted ? "delText" : "t" : deleted ? "delInstrText" : "instrText");
    }
    private static IEnumerable<string> WordTextParts(ArchivePackage package) => package.Names.Where(path => path.StartsWith("word/", StringComparison.Ordinal)
        && path.EndsWith(".xml", StringComparison.Ordinal) && (path == "word/document.xml" || path.StartsWith("word/header", StringComparison.Ordinal)
            || path.StartsWith("word/footer", StringComparison.Ordinal) || path is "word/footnotes.xml" or "word/endnotes.xml" or "word/comments.xml")).ToArray();
}
