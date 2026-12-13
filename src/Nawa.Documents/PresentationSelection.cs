using System.Globalization;
using System.Text.Json.Nodes;
using System.Xml.Linq;

namespace Nawa.Documents;

internal sealed partial class PresentationDocumentFormat
{
    private static bool ApplySelectionOperation(ArchivePackage package, string main, XDocument presentation, string operation, JsonObject args)
    {
        if (operation is not ("transform_shapes" or "group_shapes" or "ungroup_shape" or "delete_shapes" or "duplicate_shapes" or "order_shapes" or "paste_shapes" or "format_shapes")) return false;
        var selected = Slides(presentation).FirstOrDefault(s => s.Attribute("id")?.Value == args.Required("slideId", 32)) ?? throw new ArgumentException("Choose a slide.");
        var part = package.RelatedPart(main, selected.Attribute(R + "id")!.Value); var xml = package.Xml(part);
        var tree = xml.Root?.Element(Pn + "cSld")?.Element(Pn + "spTree") ?? throw new InvalidDataException("The slide shape tree is missing.");
        if (operation == "paste_shapes") { PresentationShapeClipboard.Paste(package, part, tree, args.Required("payload", 96 * 1024 * 1024)); package.SetXml(part, xml); return true; }
        var identities = operation == "ungroup_shape" ? new[] { args.Required("shapeId", 32) }
            : operation == "transform_shapes" ? args["shapes"].Objects().Select(s => s.Required("shapeId", 32)).ToArray()
            : (args["shapeIds"] as JsonArray)?.Select(v => v?.GetValue<string>() ?? "").ToArray() ?? [];
        if (identities.Length is < 1 or > 1000 || identities.Any(string.IsNullOrEmpty) || identities.Distinct(StringComparer.Ordinal).Count() != identities.Length) throw new ArgumentException("Select 1–1,000 distinct objects.");
        var wanted = identities.ToHashSet(StringComparer.Ordinal);
        var shapes = tree.Elements().Where(s => wanted.Contains(ShapeId(s))).ToArray();
        if (shapes.Length != identities.Length) throw new ArgumentException("Select editable top-level objects on this slide.");
        uint nextId = tree.Descendants(Pn + "cNvPr").Select(s => uint.TryParse(s.Attribute("id")?.Value, out var value) ? value : 0).DefaultIfEmpty(1U).Max() + 1;
        if (operation == "format_shapes")
        {
            if (args["style"] is not JsonObject style) throw new ArgumentException("Supply the selected object style.");
            foreach (var shape in shapes) StyleShape(EffectiveShape(shape), style);
        }
        else if (operation == "transform_shapes")
        {
            foreach (var value in args["shapes"].Objects()) SetTransform(EffectiveShape(shapes.Single(s => ShapeId(s) == value.Text("shapeId"))), value);
        }
        else if (operation == "group_shapes")
        {
            if (shapes.Length < 2) throw new ArgumentException("Select at least two objects to group.");
            var boxes = shapes.Select(s => TransformBounds(EffectiveShape(s))).ToArray();
            var x = boxes.Min(b => b.X); var y = boxes.Min(b => b.Y); var width = Math.Max(1, boxes.Max(b => b.X + b.Width) - x); var height = Math.Max(1, boxes.Max(b => b.Y + b.Height) - y);
            var group = new XElement(Pn + "grpSp", new XElement(Pn + "nvGrpSpPr", new XElement(Pn + "cNvPr", new XAttribute("id", nextId), new XAttribute("name", "Group " + nextId)), new XElement(Pn + "cNvGrpSpPr"), new XElement(Pn + "nvPr")),
                new XElement(Pn + "grpSpPr", new XElement(A + "xfrm", new XElement(A + "off", new XAttribute("x", x), new XAttribute("y", y)), new XElement(A + "ext", new XAttribute("cx", width), new XAttribute("cy", height)), new XElement(A + "chOff", new XAttribute("x", x), new XAttribute("y", y)), new XElement(A + "chExt", new XAttribute("cx", width), new XAttribute("cy", height)))));
            shapes[0].AddBeforeSelf(group); foreach (var shape in shapes) { shape.Remove(); group.Add(shape); }
        }
        else if (operation == "ungroup_shape")
        {
            var group = EffectiveShape(shapes[0]); if (group.Name != Pn + "grpSp") throw new ArgumentException("Select a group.");
            var transform = group.Element(Pn + "grpSpPr")?.Element(A + "xfrm") ?? throw new InvalidDataException("The group transform is missing.");
            var box = TransformBounds(group); var childOffset = transform.Element(A + "chOff"); var childExtent = transform.Element(A + "chExt");
            var sx = box.Width / Math.Max(1d, Attribute(childExtent, "cx", box.Width)); var sy = box.Height / Math.Max(1d, Attribute(childExtent, "cy", box.Height));
            var rotation = Attribute(transform, "rot") / 60000d; var radians = rotation * Math.PI / 180; var cos = Math.Cos(radians); var sin = Math.Sin(radians);
            var flipH = transform.Attribute("flipH")?.Value is "1" or "true"; var flipV = transform.Attribute("flipV")?.Value is "1" or "true";
            var children = group.Elements().Where(s => s.Name.LocalName is "sp" or "pic" or "grpSp" or "graphicFrame" or "cxnSp" || s.Name == Compatibility + "AlternateContent").ToArray();
            var visualChildren = PresentationScene.Read(package, part, xml)["shapes"].Objects().Where(s => !s.Bool("inherited")).GroupBy(s => s.Text("sourceId")).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
            foreach (var container in children)
            {
                var child = EffectiveShape(container);
                var childBox = TransformBounds(child); var childTransform = ShapeTransform(child); var childRotation = Attribute(childTransform, "rot") / 60000d;
                if (Math.Abs(sx - sy) > 1e-7 && Math.Abs(Math.Sin(childRotation * Math.PI / 90)) > 1e-7)
                    throw new DocumentOperationException("GROUP_SHEAR", "This non-uniformly scaled group contains rotated objects. Preserve the group to retain its exact geometry.");
                var quarterTurn = Math.Abs(Math.Cos(childRotation * Math.PI / 180)) < 1e-7;
                var width = childBox.Width * (quarterTurn ? sy : sx); var height = childBox.Height * (quarterTurn ? sx : sy);
                var centerX = (childBox.X + childBox.Width / 2d - Attribute(childOffset, "x")) * sx - box.Width / 2d;
                var centerY = (childBox.Y + childBox.Height / 2d - Attribute(childOffset, "y")) * sy - box.Height / 2d;
                if (flipH) centerX = -centerX; if (flipV) centerY = -centerY;
                var cx = box.X + box.Width / 2d + centerX * cos - centerY * sin; var cy = box.Y + box.Height / 2d + centerX * sin + centerY * cos;
                SetTransform(child, new JsonObject { ["x"] = (cx - width / 2) / 914400, ["y"] = (cy - height / 2) / 914400, ["width"] = width / 914400, ["height"] = height / 914400,
                    ["rotation"] = rotation + (flipH != flipV ? -childRotation : childRotation), ["flipH"] = flipH != (childTransform?.Attribute("flipH")?.Value is "1" or "true"), ["flipV"] = flipV != (childTransform?.Attribute("flipV")?.Value is "1" or "true") });
                if (child.Name != Pn + "grpSp" && visualChildren.TryGetValue(ShapeId(child), out var visual)) ScaleUngroupedText(child, visual, sx, sy);
                container.Remove(); shapes[0].AddBeforeSelf(container);
            }
            RemoveAnimationTargets(xml, new HashSet<string>([ShapeId(group)], StringComparer.Ordinal)); shapes[0].Remove();
        }
        else if (operation == "delete_shapes")
        {
            RemoveAnimationTargets(xml, shapes.SelectMany(s => s.DescendantsAndSelf(Pn + "cNvPr")).Select(e => e.Attribute("id")?.Value ?? "").ToHashSet(StringComparer.Ordinal));
            foreach (var shape in shapes) shape.Remove();
        }
        else if (operation == "duplicate_shapes")
        {
            var clones = shapes.Select(shape => new XElement(shape)).ToArray(); var map = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var clone in clones)
            {
                foreach (var identity in clone.Descendants(Pn + "cNvPr")) { var old = identity.Attribute("id")?.Value ?? ""; if (!map.TryGetValue(old, out var id)) map[old] = id = (nextId++).ToString(CultureInfo.InvariantCulture); identity.SetAttributeValue("id", id); }
            }
            foreach (var clone in clones)
            {
                foreach (var connector in clone.Descendants().Where(e => e.Name == A + "stCxn" || e.Name == A + "endCxn").ToArray()) if (map.TryGetValue(connector.Attribute("id")?.Value ?? "", out var id)) connector.SetAttributeValue("id", id); else connector.Remove();
                var bounds = TransformBounds(EffectiveShape(clone)); SetTransform(EffectiveShape(clone), new() { ["x"] = bounds.X / 914400d + .25, ["y"] = bounds.Y / 914400d + .25 }); AppendSlideObjects(tree, [clone]);
            }
        }
        else if (operation == "order_shapes")
        {
            var direction = args.Text("direction", "front");
            if (direction is not ("front" or "back" or "forward" or "backward")) throw new ArgumentException("Choose front, back, forward or backward.");
            if (direction is "front" or "back")
            {
                foreach (var shape in shapes) shape.Remove();
                if (direction == "front") AppendSlideObjects(tree, shapes); else tree.Element(Pn + "grpSpPr")!.AddAfterSelf(shapes);
            }
            else foreach (var shape in direction == "forward" ? shapes.Reverse() : shapes)
            {
                var next = direction == "forward" ? shape.ElementsAfterSelf().FirstOrDefault(s => ShapeId(s).Length > 0) : shape.ElementsBeforeSelf().LastOrDefault(s => ShapeId(s).Length > 0);
                if (next is null || wanted.Contains(ShapeId(next))) continue; shape.Remove(); if (direction == "forward") next.AddAfterSelf(shape); else next.AddBeforeSelf(shape);
            }
        }
        package.SetXml(part, xml); return true;
    }
    private static XElement? ShapeTransform(XElement shape) => (shape.Element(Pn + "spPr") ?? shape.Element(Pn + "grpSpPr"))?.Element(A + "xfrm") ?? shape.Element(Pn + "xfrm");
    internal static void AppendSlideObjects(XElement tree, IEnumerable<XElement> shapes) { if (tree.Element(Pn + "extLst") is { } extension) extension.AddBeforeSelf(shapes); else tree.Add(shapes); }
    internal static void OffsetClipboardObject(XElement container, double offset)
    {
        var shape = EffectiveShape(container); if (ShapeTransform(shape) is null) return;
        var box = TransformBounds(shape); SetTransform(shape, new() { ["x"] = box.X / 914400d + offset, ["y"] = box.Y / 914400d + offset });
    }
    private static void ScaleUngroupedText(XElement shape, JsonObject visual, double sx, double sy)
    {
        if (Math.Abs(sx - 1) < 1e-7 && Math.Abs(sy - 1) < 1e-7) return;
        if (Math.Abs(sx - sy) > 1e-7 && shape.Descendants(A + "t").Any(t => t.Value.Length > 0)) throw new DocumentOperationException("GROUP_TEXT_STRETCH", "This group stretches text differently horizontally and vertically. Keep the group to preserve that exact typography.");
        void ScaleBody(XElement body, JsonObject style)
        {
            var paragraphs = style["paragraphs"].Objects().ToArray(); var index = 0;
            foreach (var paragraph in body.Elements(A + "p"))
            {
                var effective = paragraphs.ElementAtOrDefault(index++); var runs = effective?["runs"].Objects().ToArray() ?? [];
                var raw = paragraph.Elements().Where(e => e.Name.LocalName is "r" or "fld" or "br").ToArray(); var markerCount = Math.Max(0, runs.Length - Math.Max(1, raw.Length));
                for (var i = 0; i < raw.Length; i++)
                {
                    var properties = raw[i].Element(A + "rPr"); if (properties is null) raw[i].AddFirst(properties = new XElement(A + "rPr"));
                    var size = (runs.ElementAtOrDefault(i + markerCount)?.Number("fontSize", 20) ?? 20) * sy;
                    if (size is < 1 or > 400) throw new DocumentOperationException("GROUP_FONT_SIZE", "Ungrouping would put text outside the supported 1–400 point font range. Keep the group to preserve it.");
                    properties.SetAttributeValue("sz", Math.Round(size * 100).ToString(CultureInfo.InvariantCulture));
                }
                if (paragraph.Element(A + "endParaRPr") is { } end) end.SetAttributeValue("sz", Math.Round((runs.LastOrDefault()?.Number("fontSize", 20) ?? 20) * sy * 100).ToString(CultureInfo.InvariantCulture));
                var ppr = paragraph.Element(A + "pPr"); if (ppr is null) paragraph.AddFirst(ppr = new XElement(A + "pPr"));
                foreach (var (key, attribute) in new[] { ("marginLeft", "marL"), ("marginRight", "marR"), ("indent", "indent") }) ppr.SetAttributeValue(attribute, Math.Round((effective?.Number(key) ?? 0) * sx * 9525).ToString(CultureInfo.InvariantCulture));
                foreach (var (key, name) in new[] { ("spaceBefore", "spcBef"), ("spaceAfter", "spcAft"), ("linePoints", "lnSpc") })
                {
                    var value = effective?.Number(key) ?? 0; if (key == "linePoints" && value <= 0) continue;
                    ppr.Element(A + name)?.Remove(); var node = new XElement(A + name, new XElement(A + "spcPts", new XAttribute("val", Math.Round(value * sy * 100).ToString(CultureInfo.InvariantCulture)))); ppr.AddFirst(node);
                }
                var order = new[] { "lnSpc", "spcBef", "spcAft", "buClrTx", "buClr", "buSzTx", "buSzPct", "buSzPts", "buFontTx", "buFont", "buNone", "buAutoNum", "buChar", "buBlip", "tabLst", "defRPr", "extLst" };
                var children = ppr.Elements().OrderBy(e => { var orderIndex = Array.IndexOf(order, e.Name.LocalName); return orderIndex < 0 ? order.Length - 1 : orderIndex; }).ToArray(); children.Remove(); ppr.Add(children);
            }
            var bp = body.Element(A + "bodyPr"); if (bp is not null) foreach (var (key, attribute, scale, fallback) in new[] { ("insetLeft", "lIns", sx, 9.6), ("insetRight", "rIns", sx, 9.6), ("insetTop", "tIns", sy, 4.8), ("insetBottom", "bIns", sy, 4.8) }) bp.SetAttributeValue(attribute, Math.Round(style.Number(key, fallback) * scale * 9525).ToString(CultureInfo.InvariantCulture));
        }
        if (shape.Element(Pn + "txBody") is { } body) ScaleBody(body, visual);
        if (shape.Descendants(A + "tbl").FirstOrDefault() is { } table)
        {
            var row = 0; foreach (var sourceRow in table.Elements(A + "tr")) { var column = 0; foreach (var cell in sourceRow.Elements(A + "tc")) { if (cell.Element(A + "txBody") is { } text && visual["tableCells"]?[row]?[column] is JsonObject style) { ScaleBody(text, style); var properties = cell.Element(A + "tcPr"); if (properties is null) cell.Add(properties = new XElement(A + "tcPr")); foreach (var (key, attribute, scale, fallback) in new[] { ("insetLeft", "marL", sx, 9.6), ("insetRight", "marR", sx, 9.6), ("insetTop", "marT", sy, 4.8), ("insetBottom", "marB", sy, 4.8) }) properties.SetAttributeValue(attribute, Math.Round(style.Number(key, fallback) * scale * 9525).ToString(CultureInfo.InvariantCulture)); } column++; } sourceRow.SetAttributeValue("h", Math.Round(Attribute(sourceRow, "h") * sy).ToString(CultureInfo.InvariantCulture)); row++; }
            foreach (var column in table.Element(A + "tblGrid")?.Elements(A + "gridCol") ?? []) column.SetAttributeValue("w", Math.Round(Attribute(column, "w") * sx).ToString(CultureInfo.InvariantCulture));
        }
        if (shape.Element(Pn + "spPr")?.Element(A + "ln") is { } line && Math.Abs(sx - sy) < 1e-7) line.SetAttributeValue("w", Math.Round(Attribute(line, "w", 12700) * sx).ToString(CultureInfo.InvariantCulture));
    }
    private static double Attribute(XElement? element, string key, double fallback = 0) => double.TryParse(element?.Attribute(key)?.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) && double.IsFinite(value) ? value : fallback;
    private static (long X, long Y, long Width, long Height) TransformBounds(XElement shape)
    {
        var transform = ShapeTransform(shape) ?? throw new DocumentOperationException("SHAPE_TRANSFORM", "This object inherits its transform. Set a slide-specific position before grouping it.");
        return ((long)Attribute(transform.Element(A + "off"), "x"), (long)Attribute(transform.Element(A + "off"), "y"), (long)Attribute(transform.Element(A + "ext"), "cx", 1), (long)Attribute(transform.Element(A + "ext"), "cy", 1));
    }
    private static void SetTransform(XElement shape, JsonObject args)
    {
        var transform = ShapeTransform(shape); if (transform is null)
        {
            var properties = shape.Element(Pn + "spPr") ?? shape.Element(Pn + "grpSpPr") ?? shape;
            transform = new XElement((shape.Name == Pn + "graphicFrame" ? Pn : A) + "xfrm", new XElement(A + "off", new XAttribute("x", "0"), new XAttribute("y", "0")), new XElement(A + "ext", new XAttribute("cx", "914400"), new XAttribute("cy", "914400"))); properties.AddFirst(transform);
        }
        foreach (var (key, child, attribute) in new[] { ("x", "off", "x"), ("y", "off", "y"), ("width", "ext", "cx"), ("height", "ext", "cy") })
        {
            if (!args.ContainsKey(key)) continue; var value = args.Number(key);
            if (key is "width" or "height" ? value is <= 0 or > 100 : value is < -100 or > 100) throw new ArgumentException("Object coordinates exceed the supported canvas range.");
            var node = transform.Element(A + child); if (node is null) transform.Add(node = new XElement(A + child)); node.SetAttributeValue(attribute, Math.Round(value * 914400).ToString(CultureInfo.InvariantCulture));
        }
        if (args.ContainsKey("rotation")) transform.SetAttributeValue("rot", Math.Round(args.Number("rotation") % 360 * 60000).ToString(CultureInfo.InvariantCulture));
        foreach (var flag in new[] { "flipH", "flipV" }) if (args.ContainsKey(flag)) transform.SetAttributeValue(flag, args.Bool(flag) ? "1" : "0");
        SyncModelFrame(shape);
    }
    private static void RemoveAnimationTargets(XDocument slide, HashSet<string> ids)
    {
        foreach (var target in slide.Descendants(Pn + "spTgt").Where(e => ids.Contains(e.Attribute("spid")?.Value ?? "")).ToArray())
        { var behavior = target.Ancestors(Pn + "cBhvr").FirstOrDefault()?.Parent ?? target.Ancestors(Pn + "cMediaNode").FirstOrDefault()?.Parent; if (behavior is not null) behavior.Remove(); else target.Remove(); }
        foreach (var build in slide.Descendants(Pn + "bldLst").Elements().Where(e => ids.Contains(e.Attribute("spid")?.Value ?? "")).ToArray()) build.Remove();
    }
}
