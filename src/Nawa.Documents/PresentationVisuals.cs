using System.Globalization;
using System.Text.Json.Nodes;
using System.Xml.Linq;

namespace Nawa.Documents;

internal sealed partial class PresentationDocumentFormat
{
    private static readonly XNamespace C = "http://schemas.openxmlformats.org/drawingml/2006/chart";
    private static double Inches(XElement? element, string attribute, double fallback = 0) => double.TryParse((string?)element?.Attribute(attribute), CultureInfo.InvariantCulture, out var value) ? value / 914400d : fallback;
    private static string? RelatedType(ArchivePackage package, string owner, string suffix)
    {
        var relation = package.OptionalXml(ArchivePackage.RelationshipsPart(owner))?.Root?.Elements().FirstOrDefault(e => ((string?)e.Attribute("Type"))?.EndsWith("/" + suffix, StringComparison.Ordinal) == true && (string?)e.Attribute("TargetMode") != "External");
        return relation is null ? null : ArchivePackage.ResolvePart(owner, (string?)relation.Attribute("Target") ?? "");
    }
    private static string ShapeId(XElement shape) => (string?)(shape.Name == Compatibility + "AlternateContent" ? shape.Element(Compatibility + "Fallback")?.Elements().FirstOrDefault() ?? shape.Element(Compatibility + "Choice")?.Elements().FirstOrDefault() : shape)?.Elements().FirstOrDefault(e => e.Name.LocalName.StartsWith("nv", StringComparison.Ordinal))?.Element(Pn + "cNvPr")?.Attribute("id") ?? "";
    private static string ShapeColor(XElement? parent, string fallback, Dictionary<string, string> theme)
    {
        var color = parent?.Element(A + "solidFill")?.Elements().FirstOrDefault();
        if (color is null) return fallback;
        var value = (string?)color.Attribute("val") ?? "";
        return color.Name == A + "srgbClr" ? "#" + value : theme.GetValueOrDefault(value, fallback);
    }
    private static JsonObject ReadVisualSlide(ArchivePackage package, string part, XDocument xml) => PresentationScene.Read(package, part, xml);
    private static bool ApplyVisualOperation(ArchivePackage package, string main, XDocument presentation, string operation, JsonObject args)
    {
        if (operation == "set_theme") { ApplyThemePreset(package, main, presentation, args); return true; }
        if (operation is "insert_ink" or "erase_ink")
        {
            var inkSlide = Slides(presentation).FirstOrDefault(slide => (string?)slide.Attribute("id") == args.Required("slideId", 32)) ?? throw new ArgumentException("Choose a slide ID returned by documents.read.");
            var inkPart = package.RelatedPart(main, (string?)inkSlide.Attribute(R + "id") ?? ""); var inkXml = package.Xml(inkPart);
            var inkTree = inkXml.Root?.Element(Pn + "cSld")?.Element(Pn + "spTree") ?? throw new InvalidDataException("The slide shape tree is missing.");
            ApplyInkOperation(inkTree, operation, args); package.SetXml(inkPart, inkXml); return true;
        }
        if (operation is not ("insert_text_box" or "insert_shape" or "insert_image" or "insert_table" or "insert_chart" or "update_chart" or "set_table_cell" or "set_shape_bounds" or "format_shape" or "delete_shape" or "duplicate_shape" or "order_shape" or "delete_slide" or "duplicate_slide" or "set_background" or "clear_slide_background" or "set_master_background" or "set_master_text_style" or "insert_master_text" or "edit_master_shape" or "set_slide_notes" or "set_transition" or "set_shape_animation" or "clear_shape_animations" or "set_picture_crop" or "set_slide_layout" or "insert_media" or "insert_model3d" or "set_model_view" or "set_narration" or "remove_narration" or "set_slide_size")) return false;
        if (operation == "set_slide_size")
        {
            var width = args.Number("width", 13.3333); var height = args.Number("height", 7.5); if (width is < 1 or > 56 || height is < 1 or > 56) throw new ArgumentException("Slide dimensions must be 1–56 inches.");
            var size = presentation.Root!.Element(Pn + "sldSz")!; size.SetAttributeValue("cx", (long)Math.Round(width * 914400)); size.SetAttributeValue("cy", (long)Math.Round(height * 914400)); package.SetXml(main, presentation); return true;
        }
        var selected = Slides(presentation).FirstOrDefault(s => (string?)s.Attribute("id") == args.Required("slideId", 32)) ?? throw new ArgumentException("Choose a slide ID returned by documents.read.");
        var part = package.RelatedPart(main, (string?)selected.Attribute(R + "id") ?? ""); var xml = package.Xml(part); var tree = xml.Root?.Element(Pn + "cSld")?.Element(Pn + "spTree") ?? throw new InvalidDataException("The slide shape tree is missing.");
        if (ApplyDesignOperation(package, part, xml, operation, args)) return true;
        if (ApplyNarration(package, main, presentation, part, xml, tree, operation, args)) { package.SetXml(part, xml); return true; }
        if (ApplyModelEdit(package, part, tree, operation, args)) { package.SetXml(part, xml); return true; }
        if (ApplyMediaOrLayout(package, part, xml, tree, operation, args)) { package.SetXml(part, xml); return true; }
        if (ApplyAnimationEdit(xml, tree, operation, args)) { package.SetXml(part, xml); return true; }
        uint NextId() => tree.Descendants(Pn + "cNvPr").Select(e => uint.TryParse((string?)e.Attribute("id"), out var n) ? n : 0U).DefaultIfEmpty(0U).Max() + 1;
        XElement Shape() => EffectiveShape(tree.Elements().FirstOrDefault(e => ShapeId(e) == args.Required("shapeId", 32)) ?? throw new ArgumentException("Choose an editable shape on this slide."));
        long Unit(string key, double fallback, bool dimension = false)
        {
            var value = args.Number(key, fallback); if (dimension ? value is <= 0 or > 100 : value is < -100 or > 100) throw new ArgumentException("Shape dimensions are outside the supported 100-inch canvas range."); return (long)Math.Round(value * 914400);
        }
        XElement Transform(string ns = "a") => new((ns == "p" ? Pn : A) + "xfrm", new XElement(A + "off", new XAttribute("x", Unit("x", 1)), new XAttribute("y", Unit("y", 1))), new XElement(A + "ext", new XAttribute("cx", Unit("width", 4, true)), new XAttribute("cy", Unit("height", 1, true))));
        if (operation is "insert_text_box" or "insert_shape")
        {
            var id = NextId(); var shape = TextShape(id, args.Text("name", "Shape " + id), args.Text("text"), Unit("x", 1), Unit("y", 1), Unit("width", 4, true), Unit("height", 1, true), (int)(args.Number("fontSize", 24) * 100));
            var geometry = args.Text("geometry", "rect"); if (!DrawingMlGeometry.PresetNames.Contains(geometry, StringComparer.Ordinal)) throw new ArgumentException("Choose a supported shape geometry.");
            shape.Element(Pn + "spPr")!.Element(A + "prstGeom")!.SetAttributeValue("prst", geometry); StyleShape(shape, args); tree.Add(shape);
        }
        else if (operation == "insert_image")
        {
            var data = Convert.FromBase64String(args.Required("base64", 24 * 1024 * 1024)); if (data.Length > 16 * 1024 * 1024) throw new ArgumentException("The image must be smaller than 16 MB.");
            var info = new ImageDocumentFormat().Read(data); var extension = info.Structure["format"]?.GetValue<string>()?.ToLowerInvariant() ?? args.Text("extension", "png");
            extension = extension switch { "jpeg" => "jpg", "tiff" => "tif", _ => extension }; if (extension is not ("png" or "jpg" or "gif" or "bmp" or "tif" or "webp")) throw new ArgumentException("Choose a supported raster image.");
            var imagePart = "ppt/media/nawa-" + Guid.NewGuid().ToString("N") + "." + extension; package.SetBytes(imagePart, data); package.AddContentType(imagePart, extension == "jpg" ? "image/jpeg" : extension == "tif" ? "image/tiff" : "image/" + extension);
            var relationship = "rNawa" + Guid.NewGuid().ToString("N"); package.AddRelationship(part, relationship, R.NamespaceName + "/image", "/" + imagePart); var id = NextId();
            tree.Add(new XElement(Pn + "pic", new XElement(Pn + "nvPicPr", new XElement(Pn + "cNvPr", new XAttribute("id", id), new XAttribute("name", args.Text("name", "Picture " + id))), new XElement(Pn + "cNvPicPr", new XElement(A + "picLocks", new XAttribute("noChangeAspect", "1"))), new XElement(Pn + "nvPr")), new XElement(Pn + "blipFill", new XElement(A + "blip", new XAttribute(R + "embed", relationship)), new XElement(A + "stretch", new XElement(A + "fillRect"))), new XElement(Pn + "spPr", Transform(), new XElement(A + "prstGeom", new XAttribute("prst", "rect"), new XElement(A + "avLst")))));
        }
        else if (operation == "insert_table")
        {
            if (args["rows"] is not JsonArray rows || rows.Count is < 1 or > 100 || rows[0] is not JsonArray first || first.Count is < 1 or > 30 || rows.Any(r => r is not JsonArray a || a.Count != first.Count)) throw new ArgumentException("Supply 1–100 equally sized table rows with 1–30 columns.");
            var id = NextId(); var width = Unit("width", 8, true); var height = Unit("height", 3, true);
            var table = new XElement(A + "tbl", new XElement(A + "tblPr", new XAttribute("firstRow", "1"), new XAttribute("bandRow", "1"), new XElement(A + "tableStyleId", "{5C22544A-7EE6-4342-B048-85BDC9FD1C3A}")), new XElement(A + "tblGrid", Enumerable.Range(0, first.Count).Select(_ => new XElement(A + "gridCol", new XAttribute("w", width / first.Count)))));
            foreach (var row in rows.OfType<JsonArray>()) table.Add(new XElement(A + "tr", new XAttribute("h", height / rows.Count), row.Select(value => new XElement(A + "tc", new XElement(A + "txBody", new XElement(A + "bodyPr"), new XElement(A + "lstStyle"), new XElement(A + "p", new XElement(A + "r", new XElement(A + "rPr", new XAttribute("sz", "1800")), new XElement(A + "t", value?.ToString() ?? "")))), new XElement(A + "tcPr")))));
            tree.Add(new XElement(Pn + "graphicFrame", new XElement(Pn + "nvGraphicFramePr", new XElement(Pn + "cNvPr", new XAttribute("id", id), new XAttribute("name", "Table " + id)), new XElement(Pn + "cNvGraphicFramePr"), new XElement(Pn + "nvPr")), Transform("p"), new XElement(A + "graphic", new XElement(A + "graphicData", new XAttribute("uri", A.NamespaceName + "/table"), table))));
        }
        else if (operation is "insert_chart" or "update_chart")
        {
            var chart = CreateChart(args); string chartPart;
            if (operation == "update_chart")
            {
                var reference = Shape().Descendants(C + "chart").FirstOrDefault() ?? throw new ArgumentException("Choose a chart shape.");
                chartPart = package.RelatedPart(part, (string?)reference.Attribute(R + "id") ?? "");
            }
            else
            {
                chartPart = "ppt/charts/nawa-" + Guid.NewGuid().ToString("N") + ".xml";
                var relationship = "rNawaChart" + Guid.NewGuid().ToString("N"); package.AddRelationship(part, relationship, R.NamespaceName + "/chart", "/" + chartPart);
                var id = NextId(); tree.Add(new XElement(Pn + "graphicFrame", new XElement(Pn + "nvGraphicFramePr", new XElement(Pn + "cNvPr", new XAttribute("id", id), new XAttribute("name", args.Text("title", "Chart " + id))), new XElement(Pn + "cNvGraphicFramePr"), new XElement(Pn + "nvPr")), Transform("p"), new XElement(A + "graphic", new XElement(A + "graphicData", new XAttribute("uri", C.NamespaceName), new XElement(C + "chart", new XAttribute(R + "id", relationship))))));
                package.AddContentType(chartPart, "application/vnd.openxmlformats-officedocument.drawingml.chart+xml");
            }
            package.SetXml(chartPart, chart);
        }
        else if (operation == "set_table_cell")
        {
            var table = Shape().Descendants(A + "tbl").FirstOrDefault() ?? throw new ArgumentException("Choose a table shape.");
            var cell = table.Elements(A + "tr").ElementAtOrDefault(args.Int("row", -1))?.Elements(A + "tc").ElementAtOrDefault(args.Int("column", -1)) ?? throw new ArgumentException("Choose a zero-based table cell.");
            var text = cell.Element(A + "txBody")!; text.Elements(A + "p").Remove(); text.Add(new XElement(A + "p", new XElement(A + "r", new XElement(A + "t", args.Required("text")))));
        }
        else if (operation == "set_shape_bounds")
        {
            var shape = Shape(); var properties = shape.Element(Pn + "spPr") ?? shape.Element(Pn + "grpSpPr"); var transform = properties?.Element(A + "xfrm") ?? shape.Element(Pn + "xfrm");
            var requested = Transform(shape.Name == Pn + "graphicFrame" ? "p" : "a"); var next = transform is null ? requested : new XElement(transform);
            if (transform is not null) { next.Element(A + "off")?.Remove(); next.Element(A + "ext")?.Remove(); next.AddFirst(requested.Elements().Select(e => new XElement(e))); }
            if (args.ContainsKey("rotation")) next.SetAttributeValue("rot", (long)Math.Round(args.Number("rotation") * 60000));
            if (transform is null) (properties ?? shape).AddFirst(next); else transform.ReplaceWith(next); SyncModelFrame(shape);
        }
        else if (operation == "format_shape") StyleShape(Shape(), args);
        else if (operation == "delete_shape")
        {
            var shape = ShapeContainer(Shape()); var ids = shape.DescendantsAndSelf(Pn + "cNvPr").Select(e => e.Attribute("id")?.Value ?? "").ToHashSet(StringComparer.Ordinal);
            foreach (var target in xml.Root!.Element(Pn + "timing")?.Descendants(Pn + "spTgt").Where(e => ids.Contains(e.Attribute("spid")?.Value ?? "")).ToArray() ?? [])
            { var behavior = target.Ancestors(Pn + "cBhvr").FirstOrDefault()?.Parent ?? target.Ancestors(Pn + "cMediaNode").FirstOrDefault()?.Parent; if (behavior is not null) behavior.Remove(); else target.Remove(); }
            foreach (var build in xml.Root.Element(Pn + "timing")?.Element(Pn + "bldLst")?.Elements().Where(e => ids.Contains(e.Attribute("spid")?.Value ?? "")).ToArray() ?? []) build.Remove();
            shape.Remove();
        }
        else if (operation == "duplicate_shape")
        {
            var clone = new XElement(ShapeContainer(Shape())); var nextId = NextId(); var ids = new Dictionary<string, uint>(StringComparer.Ordinal);
            foreach (var identity in clone.Descendants(Pn + "cNvPr")) { var old = identity.Attribute("id")?.Value ?? ""; if (!ids.TryGetValue(old, out var replacement)) ids[old] = replacement = nextId++; identity.SetAttributeValue("id", replacement); }
            var effective = EffectiveShape(clone); var transform = (effective.Element(Pn + "spPr") ?? effective.Element(Pn + "grpSpPr"))?.Element(A + "xfrm") ?? effective.Element(Pn + "xfrm");
            if (transform?.Element(A + "off") is { } offset) { offset.SetAttributeValue("x", ((long?)offset.Attribute("x") ?? 0) + 228600); offset.SetAttributeValue("y", ((long?)offset.Attribute("y") ?? 0) + 228600); } SyncModelFrame(effective); tree.Add(clone);
        }
        else if (operation == "order_shape") { var shape = ShapeContainer(Shape()); shape.Remove(); if (args.Text("direction", "front") == "back") tree.Element(Pn + "grpSpPr")!.AddAfterSelf(shape); else tree.Add(shape); }
        else if (operation == "delete_slide")
        {
            if (Slides(presentation).Count() <= 1) throw new ArgumentException("Keep at least one slide in the presentation."); selected.Remove(); package.SetXml(main, presentation); return true;
        }
        else if (operation == "duplicate_slide")
        {
            var copyPart = "ppt/slides/nawa-" + Guid.NewGuid().ToString("N") + ".xml"; package.SetXml(copyPart, xml);
            if (package.OptionalXml(ArchivePackage.RelationshipsPart(part)) is { } relationships)
            {
                foreach (var relation in relationships.Root!.Elements().ToArray())
                {
                    if ((string?)relation.Attribute("TargetMode") == "External") continue;
                    var target = ArchivePackage.ResolvePart(part, (string?)relation.Attribute("Target") ?? "");
                    var type = (string?)relation.Attribute("Type") ?? "";
                    if (type.EndsWith("/notesSlide", StringComparison.Ordinal) || type.EndsWith("/chart", StringComparison.Ordinal))
                    {
                        var clone = (type.EndsWith("/notesSlide", StringComparison.Ordinal) ? "ppt/notesSlides/" : "ppt/charts/") + "nawa-" + Guid.NewGuid().ToString("N") + ".xml";
                        package.SetBytes(clone, package.Bytes(target));
                        package.AddContentType(clone, type.EndsWith("/notesSlide", StringComparison.Ordinal) ? "application/vnd.openxmlformats-officedocument.presentationml.notesSlide+xml" : "application/vnd.openxmlformats-officedocument.drawingml.chart+xml");
                        if (package.OptionalXml(ArchivePackage.RelationshipsPart(target)) is { } nested)
                        {
                            foreach (var related in nested.Root!.Elements().Where(e => (string?)e.Attribute("TargetMode") != "External")) related.SetAttributeValue("Target", "/" + (((string?)related.Attribute("Type"))?.EndsWith("/slide", StringComparison.Ordinal) == true ? copyPart : ArchivePackage.ResolvePart(target, (string?)related.Attribute("Target") ?? "")));
                            package.SetXml(ArchivePackage.RelationshipsPart(clone), nested);
                        }
                        target = clone;
                    }
                    relation.SetAttributeValue("Target", "/" + target);
                }
                package.SetXml(ArchivePackage.RelationshipsPart(copyPart), relationships);
            }
            var rid = "rNawa" + Guid.NewGuid().ToString("N"); package.AddRelationship(main, rid, R.NamespaceName + "/slide", "/" + copyPart); package.AddContentType(copyPart, "application/vnd.openxmlformats-officedocument.presentationml.slide+xml");
            var id = Slides(presentation).Max(s => (uint)s.Attribute("id")!) + 1; selected.AddAfterSelf(new XElement(Pn + "sldId", new XAttribute("id", id), new XAttribute(R + "id", rid))); package.SetXml(main, presentation); return true;
        }
        else if (operation == "set_background")
        {
            var common = xml.Root!.Element(Pn + "cSld")!; common.Element(Pn + "bg")?.Remove(); common.AddFirst(new XElement(Pn + "bg", new XElement(Pn + "bgPr", Fill(args.Required("color", 32)), new XElement(A + "effectLst"))));
        }
        else if (operation == "set_slide_notes")
        {
            var notesPart = RelatedType(package, part, "notesSlide"); var notes = notesPart is null ? null : package.Xml(notesPart);
            if (notes is null)
            {
                notesPart = "ppt/notesSlides/nawa-" + Guid.NewGuid().ToString("N") + ".xml"; var shape = TextShape(2, "Notes", args.Text("text"), 0, 0, 6858000, 9144000, 1200); shape.Element(Pn + "nvSpPr")!.Element(Pn + "nvPr")!.Add(new XElement(Pn + "ph", new XAttribute("type", "body"), new XAttribute("idx", "1")));
                notes = new XDocument(new XElement(Pn + "notes", new XElement(Pn + "cSld", ShapeTree(shape)), new XElement(Pn + "clrMapOvr", new XElement(A + "masterClrMapping"))));
                package.AddRelationship(part, "rNawaNotes" + Guid.NewGuid().ToString("N"), R.NamespaceName + "/notesSlide", "/" + notesPart); package.AddRelationship(notesPart, "rIdSlide", R.NamespaceName + "/slide", "/" + part); package.AddContentType(notesPart, "application/vnd.openxmlformats-officedocument.presentationml.notesSlide+xml");
            }
            else
            {
                var body = notes.Descendants(Pn + "sp").FirstOrDefault(s => s.Descendants(Pn + "ph").Any(p => (string?)p.Attribute("type") == "body"))?.Element(Pn + "txBody") ?? throw new DocumentOperationException("UNSUPPORTED_CONTENT", "This notes layout has no editable body placeholder.");
                body.Elements(A + "p").Remove(); body.Add(new XElement(A + "p", new XElement(A + "r", new XElement(A + "t", args.Text("text")))));
            }
            package.SetXml(notesPart!, notes); return true;
        }
        else if (operation == "set_transition")
        {
            var name = args.Text("type", "none"); if (name is not ("none" or "fade" or "push" or "wipe" or "split")) throw new ArgumentException("Unsupported transition.");
            xml.Root!.Element(Pn + "transition")?.Remove();
            if (name != "none") { var transition = new XElement(Pn + "transition", new XAttribute("spd", args.Text("speed", "med")), new XElement(Pn + name)); var timing = xml.Root.Element(Pn + "timing"); if (timing is not null) timing.AddBeforeSelf(transition); else xml.Root.Add(transition); }
        }
        package.SetXml(part, xml); return true;
    }
    private static XElement Fill(string color)
    {
        if (color == "transparent") return new XElement(A + "noFill");
        color = color.TrimStart('#'); if (color.Length != 6 || color.Any(c => !Uri.IsHexDigit(c))) throw new ArgumentException("Use a six-digit RGB color such as #2563EB, or transparent.");
        return new XElement(A + "solidFill", new XElement(A + "srgbClr", new XAttribute("val", color.ToUpperInvariant())));
    }
    private static void StyleShape(XElement shape, JsonObject args)
    {
        var properties = shape.Element(Pn + "spPr");
        if (properties is not null && args.ContainsKey("fill")) { properties.Elements().Where(e => e.Name.LocalName is "noFill" or "solidFill" or "gradFill" or "blipFill" or "pattFill").Remove(); var geometry = properties.Elements().LastOrDefault(e => e.Name == A + "prstGeom" || e.Name == A + "custGeom"); if (geometry is null) properties.Add(Fill(args.Text("fill"))); else geometry.AddAfterSelf(Fill(args.Text("fill"))); }
        if (properties is not null && args.ContainsKey("stroke")) { var line = properties.Element(A + "ln"); if (line is null) { line = new XElement(A + "ln"); properties.Add(line); } line.ReplaceNodes(Fill(args.Text("stroke"))); line.SetAttributeValue("w", (long)Math.Round(args.Number("strokeWidth", 1) * 12700)); }
        foreach (var paragraph in shape.Element(Pn + "txBody")?.Elements(A + "p") ?? [])
        {
            if (args.ContainsKey("alignment")) { var value = args.Text("alignment"); if (value is not ("l" or "ctr" or "r" or "just")) throw new ArgumentException("Choose l, ctr, r or just alignment."); var style = paragraph.Element(A + "pPr"); if (style is null) { style = new XElement(A + "pPr"); paragraph.AddFirst(style); } style.SetAttributeValue("algn", value); }
            foreach (var run in paragraph.Elements(A + "r"))
            {
                var style = run.Element(A + "rPr"); if (style is null) { style = new XElement(A + "rPr"); run.AddFirst(style); }
                foreach (var (key, attr) in new[] { ("bold", "b"), ("italic", "i") }) if (args.ContainsKey(key)) style.SetAttributeValue(attr, args.Flag(key) ? "1" : "0");
                if (args.ContainsKey("fontSize")) { var size = args.Number("fontSize"); if (size is < 1 or > 400) throw new ArgumentException("Font size must be 1–400 points."); style.SetAttributeValue("sz", (int)Math.Round(size * 100)); }
                if (args.ContainsKey("color")) { style.Elements(A + "solidFill").Remove(); style.AddFirst(Fill(args.Text("color"))); }
                if (args.ContainsKey("fontFamily")) { style.Element(A + "latin")?.Remove(); style.Add(new XElement(A + "latin", new XAttribute("typeface", args.Required("fontFamily", 100)))); }
            }
        }
    }
}
