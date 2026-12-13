using System.Text.Json.Nodes;
using System.Xml.Linq;

namespace Nawa.Documents;

internal sealed partial class PresentationDocumentFormat
{
    internal static readonly XNamespace InkNamespace = "urn:nawa:ink:1";
    private static bool ApplyInkOperation(XElement tree, string operation, JsonObject args)
    {
        bool IsInk(XElement shape) => shape.Name == Pn + "sp" && shape.Element(Pn + "nvSpPr")?.Element(Pn + "cNvPr")?.Descendants(InkNamespace + "stroke").Any() == true;
        if (operation == "erase_ink")
        {
            var all = args.Flag("all"); var ids = (args["shapeIds"] as JsonArray)?.Select(node => node?.GetValue<string>() ?? "").ToHashSet(StringComparer.Ordinal) ?? [];
            if (!all && ids.Count is < 1 or > 1000) throw new ArgumentException("Choose 1–1,000 ink shape IDs, or all:true.");
            var ink = tree.Elements().Where(IsInk).ToArray();
            if (!all && ids.Any(id => !ink.Any(shape => ShapeId(shape) == id))) throw new ArgumentException("Erase accepts only top-level Nawa ink strokes on this slide.");
            foreach (var stroke in ink.Where(shape => all || ids.Contains(ShapeId(shape)))) stroke.Remove();
            return true;
        }
        if (operation != "insert_ink") return false;
        if (args["points"] is not JsonArray { Count: > 0 and <= 4096 } points) throw new ArgumentException("Supply 1–4,096 ink points in slide inches.");
        var coordinates = points.Select(node =>
        {
            if (node is not JsonObject point) throw new ArgumentException("Each ink point needs x and y coordinates.");
            var x = point.Number("x", double.NaN); var y = point.Number("y", double.NaN);
            if (!double.IsFinite(x + y) || Math.Abs(x) > 100 || Math.Abs(y) > 100) throw new ArgumentException("Ink points must be finite and within the supported 100-inch canvas.");
            return (X: x, Y: y);
        }).ToArray();
        var tool = args.Text("tool", "pen"); if (tool is not ("pen" or "highlighter")) throw new ArgumentException("Choose pen or highlighter.");
        var width = args.Number("width", tool == "highlighter" ? 12 : 2); if (!double.IsFinite(width) || width is < .25 or > 36) throw new ArgumentException("Ink width must be 0.25–36 points.");
        var color = args.Text("color", tool == "highlighter" ? "#FFF100" : "#2563EB"); _ = OfficeThemePresets.Color(color);
        var padding = width / 144; var left = coordinates.Min(point => point.X) - padding; var top = coordinates.Min(point => point.Y) - padding;
        var shapeWidth = Math.Max(.005, coordinates.Max(point => point.X) - left + padding); var shapeHeight = Math.Max(.005, coordinates.Max(point => point.Y) - top + padding);
        long Emu(double value) => (long)Math.Round(value * 914400);
        XElement Point((double X, double Y) value) => new(A + "pt", new XAttribute("x", Emu(value.X - left)), new XAttribute("y", Emu(value.Y - top)));
        var path = new XElement(A + "path", new XAttribute("w", Emu(shapeWidth)), new XAttribute("h", Emu(shapeHeight)), new XAttribute("fill", "none"), new XAttribute("stroke", 1), new XElement(A + "moveTo", Point(coordinates[0])));
        foreach (var point in coordinates.Skip(1)) path.Add(new XElement(A + "lnTo", Point(point)));
        if (coordinates.Length == 1) path.Add(new XElement(A + "lnTo", Point((coordinates[0].X + .0001, coordinates[0].Y))));
        var geometry = new XElement(A + "custGeom", new XElement(A + "avLst"), new XElement(A + "gdLst"), new XElement(A + "ahLst"), new XElement(A + "cxnLst"), new XElement(A + "rect", new XAttribute("l", "l"), new XAttribute("t", "t"), new XAttribute("r", "r"), new XAttribute("b", "b")), new XElement(A + "pathLst", path));
        var fill = new XElement(A + "solidFill", new XElement(A + "srgbClr", new XAttribute("val", color.TrimStart('#').ToUpperInvariant()), tool == "highlighter" ? new XElement(A + "alpha", new XAttribute("val", 35000)) : null));
        var id = tree.Descendants(Pn + "cNvPr").Select(element => (uint?)element.Attribute("id") ?? 0).DefaultIfEmpty().Max() + 1;
        var shape = new XElement(Pn + "sp", new XElement(Pn + "nvSpPr", new XElement(Pn + "cNvPr", new XAttribute("id", id), new XAttribute("name", "Nawa " + tool + " " + id),
                new XElement(A + "extLst", new XElement(A + "ext", new XAttribute("uri", "{F0A0E96F-3D5F-43F5-859A-26A503A7DC20}"), new XElement(InkNamespace + "stroke", new XAttribute("tool", tool))))), new XElement(Pn + "cNvSpPr"), new XElement(Pn + "nvPr")),
            new XElement(Pn + "spPr", new XElement(A + "xfrm", new XElement(A + "off", new XAttribute("x", Emu(left)), new XAttribute("y", Emu(top))), new XElement(A + "ext", new XAttribute("cx", Emu(shapeWidth)), new XAttribute("cy", Emu(shapeHeight)))), geometry, new XElement(A + "noFill"),
                new XElement(A + "ln", new XAttribute("w", (long)Math.Round(width * 12700)), new XAttribute("cap", "rnd"), fill, new XElement(A + "prstDash", new XAttribute("val", "solid")), new XElement(A + "round"))));
        tree.Add(shape); return true;
    }
}
