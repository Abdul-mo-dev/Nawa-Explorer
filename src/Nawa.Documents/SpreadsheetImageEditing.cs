using System.Globalization;
using System.Text.Json.Nodes;
using System.Xml.Linq;

namespace Nawa.Documents;

internal sealed partial class SpreadsheetDocumentFormat
{
    private static int? ApplyImageOperation(ArchivePackage package, string main, XDocument workbook, XElement selectedSheet, XDocument xml, string part, string operation, JsonObject args)
    {
        if (operation is not ("insert_image" or "delete_image" or "set_image_bounds" or "set_image_crop")) return null;
        var d = SpreadsheetImages.D; var a = SpreadsheetImages.A;
        if (operation == "insert_image")
        {
            var image = SpreadsheetImages.Inspect(Convert.FromBase64String(args.Required("base64", 23 * 1024 * 1024)));
            if (package.Names.Sum(p => (long)package.Bytes(p).Length) + image.Bytes.Length > 256 * 1024 * 1024) throw new DocumentOperationException("IMAGE_LIMIT", "The picture would exceed the expanded workbook size limit.");
            var kind = args.Text("kind", "drawing"); if (kind is not ("drawing" or "cell")) throw new ArgumentException("Choose an image placed over cells or in a cell.");
            var address = args.Text("address", "A1").ToUpperInvariant(); var at = ParseAddress(address);
            var prefix = main[..(main.LastIndexOf('/') + 1)]; var imagePart = prefix + "media/nawa-" + Guid.NewGuid().ToString("N") + "." + image.Extension;
            package.SetBytes(imagePart, image.Bytes); package.AddContentType(imagePart, image.ContentType);
            if (kind == "cell")
            {
                if (image.Extension is not ("png" or "jpg" or "gif")) throw new ArgumentException("Use PNG, JPEG or GIF for a native Excel in-cell picture.");
                GuardPivotOutput(package, part, [address]);
                var existing = xml.Descendants(Sn + "c").FirstOrDefault(c => c.Attribute("r")?.Value == address);
                if (!args.Flag("overwrite") && existing is not null && existing.Elements().Any(e => e.Name == Sn + "f" || e.Name == Sn + "v" || e.Name == Sn + "is")) throw new ArgumentException("The destination cell contains data. Choose an empty cell or explicitly confirm overwrite.");
                SetCell(xml, new() { ["address"] = address, ["value"] = null }); var cell = xml.Descendants(Sn + "c").Single(c => c.Attribute("r")?.Value == address);
                var vm = AddRichImage(package, main, imagePart, args.Text("altText")); cell.SetAttributeValue("vm", vm); cell.SetAttributeValue("t", "e");
                var value = new XElement(Sn + "v", "#VALUE!"); var extension = cell.Element(Sn + "extLst"); if (extension is null) cell.Add(value); else extension.AddBeforeSelf(value);
            }
            else
            {
                var drawingPart = EnsureImageDrawing(package, main, part, xml); var drawing = package.Xml(drawingPart);
                if (drawing.Root!.Elements().Count() >= 1000) throw new DocumentOperationException("IMAGE_LIMIT", "A worksheet drawing exceeds the 1,000-object authoring budget.");
                var rid = "rNawaImage" + Guid.NewGuid().ToString("N"); package.AddRelationship(drawingPart, rid, R.NamespaceName + "/image", "/" + imagePart);
                var id = drawing.Descendants(d + "cNvPr").Select(e => (uint?)e.Attribute("id") ?? 0).DefaultIfEmpty().Max(); if (id == uint.MaxValue) throw new InvalidDataException("The drawing identifiers are exhausted."); id++;
                var width = args.Number("width", Math.Min(400, image.Width)); var height = args.Number("height", width * image.Height / image.Width); ValidateImageBounds(width, height, args.Number("offsetX"), args.Number("offsetY"));
                var picture = new XElement(d + "pic", new XElement(d + "nvPicPr", new XElement(d + "cNvPr", new XAttribute("id", id), new XAttribute("name", args.Text("name", "Picture " + id)), new XAttribute("descr", args.Text("altText"))), new XElement(d + "cNvPicPr", new XElement(a + "picLocks", new XAttribute("noChangeAspect", "1")))),
                    new XElement(d + "blipFill", new XElement(a + "blip", new XAttribute(R + "embed", rid)), new XElement(a + "stretch", new XElement(a + "fillRect"))),
                    new XElement(d + "spPr", new XElement(a + "xfrm", new XElement(a + "off", new XAttribute("x", 0), new XAttribute("y", 0)), new XElement(a + "ext", new XAttribute("cx", PixelEmu(width)), new XAttribute("cy", PixelEmu(height)))), new XElement(a + "prstGeom", new XAttribute("prst", "rect"), new XElement(a + "avLst"))));
                drawing.Root.Add(ImageAnchor(at.Column, (int)at.Row, args.Number("offsetX"), args.Number("offsetY"), width, height, picture)); package.SetXml(drawingPart, drawing);
            }
            package.SetXml(part, xml); return 1;
        }
        var imageId = args.Required("imageId", 2048);
        if (imageId.StartsWith("cell:", StringComparison.Ordinal))
        {
            if (operation != "delete_image") throw new ArgumentException("An in-cell picture follows its cell. Resize its row and column, or insert it over cells for free positioning.");
            var address = imageId[5..]; ParseAddress(address); GuardPivotOutput(package, part, [address]);
            var images = SpreadsheetImages.Read(package, main, part, xml, []); if (!images.OfType<JsonObject>().Any(i => i.Text("id") == imageId)) throw new ArgumentException("Choose an existing in-cell picture.");
            SetCell(xml, new() { ["address"] = address, ["value"] = null }); package.SetXml(part, xml); return 1;
        }
        var separator = imageId.LastIndexOf('#'); if (separator < 0) throw new ArgumentException("Choose an image ID returned by documents.read.");
        var owner = imageId[..separator]; var shapeId = imageId[(separator + 1)..];
        if (!xml.Root!.Elements(Sn + "drawing").Any(e => package.RelatedPart(part, e.Attribute(R + "id")?.Value ?? "") == owner)) throw new ArgumentException("That picture does not belong to the selected worksheet.");
        var drawingXml = package.Xml(owner); var target = drawingXml.Root!.Elements().SelectMany(e => e.Elements(d + "pic")).SingleOrDefault(p => p.Element(d + "nvPicPr")?.Element(d + "cNvPr")?.Attribute("id")?.Value == shapeId) ?? throw new ArgumentException("The worksheet picture no longer exists.");
        if (operation == "delete_image") target.Parent!.Remove();
        else if (operation == "set_image_crop")
        {
            var left = args.Number("left"); var top = args.Number("top"); var right = args.Number("right"); var bottom = args.Number("bottom");
            if (new[] { left, top, right, bottom }.Any(v => v is < 0 or >= 1) || left + right >= .99 || top + bottom >= .99) throw new ArgumentException("Crop fractions must retain at least one percent of each image dimension.");
            var fill = target.Element(d + "blipFill")!; fill.Element(a + "srcRect")?.Remove(); var crop = new XElement(a + "srcRect", new XAttribute("l", (int)Math.Round(left * 100000)), new XAttribute("t", (int)Math.Round(top * 100000)), new XAttribute("r", (int)Math.Round(right * 100000)), new XAttribute("b", (int)Math.Round(bottom * 100000)));
            if (fill.Element(a + "blip") is { } blip) blip.AddAfterSelf(crop); else fill.AddFirst(crop);
        }
        else
        {
            var address = args.Required("address", 20).ToUpperInvariant(); var at = ParseAddress(address); var width = args.Number("width", 300); var height = args.Number("height", 200); var x = args.Number("offsetX"); var y = args.Number("offsetY"); ValidateImageBounds(width, height, x, y);
            var old = target.Parent!; target.Remove(); var replacement = ImageAnchor(at.Column, (int)at.Row, x, y, width, height, target); old.ReplaceWith(replacement);
            var properties = target.Element(d + "spPr")!; var transform = properties.Element(a + "xfrm"); if (transform is null) { transform = new XElement(a + "xfrm"); properties.AddFirst(transform); }
            transform.Element(a + "off")?.Remove(); transform.Element(a + "ext")?.Remove(); transform.Add(new XElement(a + "off", new XAttribute("x", 0), new XAttribute("y", 0)), new XElement(a + "ext", new XAttribute("cx", PixelEmu(width)), new XAttribute("cy", PixelEmu(height))));
            if (args.ContainsKey("rotation")) { var degrees = args.Number("rotation"); if (degrees is < -3600 or > 3600) throw new ArgumentException("Choose a rotation between -3600 and 3600 degrees."); transform.SetAttributeValue("rot", (int)Math.Round(degrees * 60000)); }
        }
        package.SetXml(owner, drawingXml); return 1;
    }
    private static void ValidateImageBounds(double width, double height, double x, double y)
    { if (width is < 1 or > 8192 || height is < 1 or > 8192 || x is < 0 or > 8192 || y is < 0 or > 8192) throw new ArgumentException("Picture dimensions must be 1–8192 pixels and cell offsets 0–8192 pixels."); }
    private static long PixelEmu(double pixels) => (long)Math.Round(pixels * 9525);
    private static XElement ImageAnchor(int column, int row, double x, double y, double width, double height, XElement picture)
    {
        var d = SpreadsheetImages.D;
        return new XElement(d + "oneCellAnchor", new XElement(d + "from", new XElement(d + "col", column - 1), new XElement(d + "colOff", PixelEmu(x)), new XElement(d + "row", row - 1), new XElement(d + "rowOff", PixelEmu(y))), new XElement(d + "ext", new XAttribute("cx", PixelEmu(width)), new XAttribute("cy", PixelEmu(height))), picture, new XElement(d + "clientData"));
    }
    private static string EnsureImageDrawing(ArchivePackage package, string main, string part, XDocument worksheet)
    {
        if (worksheet.Root!.Element(Sn + "drawing") is { } existing) return package.RelatedPart(part, existing.Attribute(R + "id")?.Value ?? "");
        var drawing = main[..(main.LastIndexOf('/') + 1)] + "drawings/nawa-" + Guid.NewGuid().ToString("N") + ".xml"; var rid = "rNawaDrawing" + Guid.NewGuid().ToString("N");
        package.SetXml(drawing, new XDocument(new XElement(SpreadsheetImages.D + "wsDr", new XAttribute(XNamespace.Xmlns + "xdr", SpreadsheetImages.D), new XAttribute(XNamespace.Xmlns + "a", SpreadsheetImages.A))));
        package.AddContentType(drawing, "application/vnd.openxmlformats-officedocument.drawing+xml"); package.AddRelationship(part, rid, R.NamespaceName + "/drawing", "/" + drawing); InsertWorksheetElement(worksheet, new XElement(Sn + "drawing", new XAttribute(R + "id", rid))); return drawing;
    }
    private static int AddRichImage(ArchivePackage package, string main, string imagePart, string altText)
    {
        var rich = SpreadsheetImages.Rich; var relationNs = SpreadsheetImages.RichRel; var prefix = main[..(main.LastIndexOf('/') + 1)];
        (string Part, XDocument Xml) Part(string suffix, string relative, string type, XName root)
        {
            var path = SpreadsheetImages.Related(package, main, suffix); XDocument data;
            if (path is null) { path = prefix + relative; if (package.Contains(path)) path = prefix + "richData/nawa-" + Guid.NewGuid().ToString("N") + ".xml"; data = new XDocument(new XElement(root)); package.AddRelationship(main, "rNawaRich" + Guid.NewGuid().ToString("N"), suffix == "sheetMetadata" ? R.NamespaceName + "/" + suffix : suffix == "richValueRel" ? "http://schemas.microsoft.com/office/2022/10/relationships/" + suffix : "http://schemas.microsoft.com/office/2017/06/relationships/" + suffix, "/" + path); package.AddContentType(path, type); }
            else { data = package.Xml(path); if (data.Root?.Name != root) throw new InvalidDataException("An existing rich-value part has an unexpected root element."); }
            return (path, data);
        }
        var metadata = Part("sheetMetadata", "metadata.xml", "application/vnd.openxmlformats-officedocument.spreadsheetml.sheetMetadata+xml", Sn + "metadata");
        var structures = Part("rdRichValueStructure", "richData/rdrichvaluestructure.xml", "application/vnd.ms-excel.rdrichvaluestructure+xml", rich + "rvStructures");
        var values = Part("rdRichValue", "richData/rdrichvalue.xml", "application/vnd.ms-excel.rdrichvalue+xml", rich + "rvData");
        var relations = Part("richValueRel", "richData/richValueRel.xml", "application/vnd.ms-excel.richvaluerel+xml", relationNs + "richValueRels");
        var list = structures.Xml.Root!.Elements(rich + "s").ToList(); var structure = list.FirstOrDefault(s => s.Attribute("t")?.Value == "_localImage" && s.Elements(rich + "k").Select(k => k.Attribute("n")?.Value).SequenceEqual(new[] { "_rvRel:LocalImageIdentifier", "CalcOrigin", "Text" }));
        if (structure is null) { structure = new XElement(rich + "s", new XAttribute("t", "_localImage"), new XElement(rich + "k", new XAttribute("n", "_rvRel:LocalImageIdentifier"), new XAttribute("t", "i")), new XElement(rich + "k", new XAttribute("n", "CalcOrigin"), new XAttribute("t", "i")), new XElement(rich + "k", new XAttribute("n", "Text"), new XAttribute("t", "s"))); list.Add(structure); structures.Xml.Root.Add(structure); }
        structures.Xml.Root.SetAttributeValue("count", list.Count);
        var relationIndex = relations.Xml.Root!.Elements(relationNs + "rel").Count(); var rid = "rNawaCellImage" + Guid.NewGuid().ToString("N"); relations.Xml.Root.Add(new XElement(relationNs + "rel", new XAttribute(R + "id", rid))); package.AddRelationship(relations.Part, rid, R.NamespaceName + "/image", "/" + imagePart);
        var valueIndex = values.Xml.Root!.Elements(rich + "rv").Count(); if (valueIndex >= 100000) throw new DocumentOperationException("IMAGE_LIMIT", "The workbook rich-value records exceed 100,000 entries.");
        if (altText.Length > 32767) throw new ArgumentException("Image alternative text is limited to 32767 characters.");
        values.Xml.Root.Add(new XElement(rich + "rv", new XAttribute("s", list.IndexOf(structure)), new XElement(rich + "v", relationIndex), new XElement(rich + "v", 5), new XElement(rich + "v", altText))); values.Xml.Root.SetAttributeValue("count", valueIndex + 1);
        var types = metadata.Xml.Root!.Element(Sn + "metadataTypes"); if (types is null) { types = new XElement(Sn + "metadataTypes"); metadata.Xml.Root.AddFirst(types); }
        var typeList = types.Elements(Sn + "metadataType").ToList(); var type = typeList.FirstOrDefault(t => t.Attribute("name")?.Value == "XLRICHVALUE");
        if (type is null) { type = new XElement(Sn + "metadataType", new XAttribute("name", "XLRICHVALUE"), new XAttribute("minSupportedVersion", 120000)); foreach (var flag in new[] { "copy", "pasteAll", "pasteValues", "merge", "splitFirst", "rowColShift", "clearFormats", "clearComments", "assign", "coerce" }) type.SetAttributeValue(flag, "1"); types.Add(type); typeList.Add(type); }
        types.SetAttributeValue("count", typeList.Count);
        var future = metadata.Xml.Root.Elements(Sn + "futureMetadata").FirstOrDefault(e => e.Attribute("name")?.Value == "XLRICHVALUE"); if (future is null) { future = new XElement(Sn + "futureMetadata", new XAttribute("name", "XLRICHVALUE")); var after = metadata.Xml.Root.Elements().FirstOrDefault(e => e.Name.LocalName is "cellMetadata" or "valueMetadata" or "extLst"); if (after is null) metadata.Xml.Root.Add(future); else after.AddBeforeSelf(future); }
        var futureIndex = future.Elements(Sn + "bk").Count(); future.Add(new XElement(Sn + "bk", new XElement(Sn + "extLst", new XElement(Sn + "ext", new XAttribute("uri", "{3e2802c4-a4d2-4d8b-9148-e3be6c30e623}"), new XElement(rich + "rvb", new XAttribute("i", valueIndex)))))); future.SetAttributeValue("count", futureIndex + 1);
        var records = metadata.Xml.Root.Element(Sn + "valueMetadata"); if (records is null) { records = new XElement(Sn + "valueMetadata"); var ext = metadata.Xml.Root.Element(Sn + "extLst"); if (ext is null) metadata.Xml.Root.Add(records); else ext.AddBeforeSelf(records); }
        var vm = records.Elements(Sn + "bk").Count() + 1; records.Add(new XElement(Sn + "bk", new XElement(Sn + "rc", new XAttribute("t", typeList.IndexOf(type) + 1), new XAttribute("v", futureIndex)))); records.SetAttributeValue("count", vm);
        foreach (var item in new[] { metadata, structures, values, relations }) package.SetXml(item.Part, item.Xml); return vm;
    }
}
