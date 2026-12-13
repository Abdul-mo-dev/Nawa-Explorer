using System.Globalization;
using System.Text.Json.Nodes;
using System.Xml.Linq;

namespace Nawa.Documents;

internal static class SpreadsheetDrawingGeometry
{
    internal static void Read(XElement anchor, JsonObject model)
    {
        var d = SpreadsheetImages.D;
        static double Number(string? value) => double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) && double.IsFinite(number) ? number : 0;
        foreach (var key in new[] { "from", "to" }) if (anchor.Element(d + key) is { } marker)
            model[key] = new JsonObject { ["row"] = (int)Number(marker.Element(d + "row")?.Value) + 1, ["column"] = (int)Number(marker.Element(d + "col")?.Value) + 1, ["x"] = Number(marker.Element(d + "colOff")?.Value) / 9525, ["y"] = Number(marker.Element(d + "rowOff")?.Value) / 9525 };
        if (anchor.Element(d + "pos") is { } position) { model["x"] = Number(position.Attribute("x")?.Value) / 9525; model["y"] = Number(position.Attribute("y")?.Value) / 9525; }
        if (anchor.Element(d + "ext") is { } size) { model["width"] = Number(size.Attribute("cx")?.Value) / 9525; model["height"] = Number(size.Attribute("cy")?.Value) / 9525; }
        model["positioned"] = model["from"] is not null || model["x"] is not null;
    }
    internal static Dictionary<string, JsonObject> SlicerFrames(ArchivePackage package, string worksheet)
    {
        var result = new Dictionary<string, JsonObject>(StringComparer.Ordinal); var d = SpreadsheetImages.D; var sle = (XNamespace)"http://schemas.microsoft.com/office/drawing/2010/slicer";
        foreach (var reference in package.Xml(worksheet).Root!.Elements(SpreadsheetImages.S + "drawing"))
        {
            var drawing = package.Xml(package.RelatedPart(worksheet, reference.Attribute(ArchivePackage.RelationshipIds + "id")!.Value));
            foreach (var anchor in drawing.Root!.Elements()) foreach (var slicer in anchor.Descendants(sle + "slicer"))
            {
                if (slicer.Attribute("name")?.Value is not { } name) continue;
                var model = new JsonObject(); Read(anchor, model); model["positionEditable"] = anchor.Descendants(sle + "slicer").Count() == 1 && !anchor.Descendants(d + "grpSp").Any(); result[name] = model;
            }
        }
        return result;
    }
}

internal sealed partial class SpreadsheetDocumentFormat
{
    private static int SetWorksheetObjectBounds(ArchivePackage package, string worksheet, XDocument xml, string operation, JsonObject args)
    {
        var chart = operation == "set_chart_bounds"; var identity = args.Required(chart ? "chartId" : "slicerId", 2048); var d = SpreadsheetImages.D; var a = SpreadsheetImages.A;
        var sle = (XNamespace)"http://schemas.microsoft.com/office/drawing/2010/slicer"; string? slicerName = null;
        if (!chart)
        {
            var split = identity.LastIndexOf('#'); if (split <= 0) throw new ArgumentException("Choose an existing slicer ID.");
            var owner = identity[..split]; slicerName = identity[(split + 1)..];
            if (!SlicerParts(package, worksheet, "slicer").Any(p => p.Part == owner && p.Xml.Root!.Elements(X14 + "slicer").Any(s => s.Attribute("name")?.Value == slicerName))) throw new ArgumentException("The slicer does not belong to this worksheet.");
        }
        foreach (var reference in xml.Root!.Elements(Sn + "drawing"))
        {
            var part = package.RelatedPart(worksheet, reference.Attribute(R + "id")!.Value); var drawing = package.Xml(part);
            foreach (var anchor in drawing.Root!.Elements())
            {
                var match = chart ? anchor.Descendants().Any(n => n.Name.LocalName == "chart" && n.Attribute(R + "id") is { } id && package.RelatedPart(part, id.Value) == identity)
                    : anchor.Descendants(sle + "slicer").Any(n => n.Attribute("name")?.Value == slicerName);
                if (!match) continue;
                if (anchor.Descendants(d + "grpSp").Any() || anchor.Descendants(d + "graphicFrame").Count() != 1) throw new DocumentOperationException("GROUPED_DRAWING", "Separate the chart or slicer from its grouped drawing before moving or resizing it.");
                var at = ParseAddress(args.Required("address", 20).ToUpperInvariant()); var width = args.Number("width", chart ? 640 : 220); var height = args.Number("height", chart ? 360 : 300); var x = args.Number("offsetX"); var y = args.Number("offsetY");
                ValidateImageBounds(width, height, x, y);
                var content = anchor.Elements().Where(n => n.Name != d + "from" && n.Name != d + "to" && n.Name != d + "pos" && n.Name != d + "ext" && n.Name != d + "clientData").Select(n => new XElement(n)).ToArray();
                foreach (var frame in content.SelectMany(n => n.Name == d + "graphicFrame" ? new[] { n } : n.Descendants(d + "graphicFrame")))
                {
                    var transform = frame.Element(d + "xfrm"); if (transform is null) continue;
                    transform.Element(a + "off")?.SetAttributeValue("x", 0); transform.Element(a + "off")?.SetAttributeValue("y", 0);
                    transform.Element(a + "ext")?.SetAttributeValue("cx", PixelEmu(width)); transform.Element(a + "ext")?.SetAttributeValue("cy", PixelEmu(height));
                }
                var replacement = new XElement(d + "oneCellAnchor", anchor.Attributes().Where(attribute => attribute.Name.LocalName != "editAs").Select(attribute => new XAttribute(attribute)),
                    new XElement(d + "from", new XElement(d + "col", at.Column - 1), new XElement(d + "colOff", PixelEmu(x)), new XElement(d + "row", at.Row - 1), new XElement(d + "rowOff", PixelEmu(y))),
                    new XElement(d + "ext", new XAttribute("cx", PixelEmu(width)), new XAttribute("cy", PixelEmu(height))), content,
                    anchor.Element(d + "clientData") is { } client ? new XElement(client) : new XElement(d + "clientData"));
                anchor.ReplaceWith(replacement); package.SetXml(part, drawing); return 1;
            }
        }
        throw new ArgumentException("The worksheet object's drawing anchor was not found.");
    }
}
