using System.Globalization;
using System.Text.Json.Nodes;
using System.Xml.Linq;

namespace Nawa.Documents;

/// <summary>PowerPoint-compatible GLB assets with a managed native rendering and a preserved raster fallback.</summary>
public static class PresentationModel3d
{
    public static NativeGlbModel Open(byte[] presentation, string part)
    {
        if (!part.StartsWith("ppt/media/", StringComparison.Ordinal) || part.Contains("..", StringComparison.Ordinal) || !part.EndsWith(".glb", StringComparison.OrdinalIgnoreCase)) throw new ArgumentException("Choose an embedded GLB model from this presentation.");
        return NativeGlbModel.Read(new ArchivePackage(presentation).Bytes(part));
    }
}

internal sealed partial class PresentationDocumentFormat
{
    private static readonly XNamespace Model3d = "http://schemas.microsoft.com/office/drawing/2017/model3d";
    private static readonly XNamespace Compatibility = "http://schemas.openxmlformats.org/markup-compatibility/2006";
    private static XElement EffectiveShape(XElement shape) => shape.Name == Compatibility + "AlternateContent" ? shape.Element(Compatibility + "Fallback")?.Elements().FirstOrDefault() ?? throw new DocumentOperationException("UNSUPPORTED_CONTENT", "This alternate shape has no editable fallback.") : shape;
    private static XElement ShapeContainer(XElement shape) => shape.Parent?.Name == Compatibility + "Fallback" && shape.Parent.Parent?.Name == Compatibility + "AlternateContent" ? shape.Parent.Parent : shape;
    private static void SyncModelFrame(XElement shape)
    {
        var container = ShapeContainer(shape); var model = container.Descendants(Model3d + "model3d").FirstOrDefault(); if (model is null) return;
        var fallback = EffectiveShape(container); var transform = fallback.Element(Pn + "spPr")?.Element(A + "xfrm"); if (transform is null) return;
        var frame = container.Element(Compatibility + "Choice")?.Element(Pn + "graphicFrame"); var replacement = new XElement(Pn + "xfrm", transform.Attributes().Where(a => !a.IsNamespaceDeclaration), transform.Elements().Select(e => new XElement(e)));
        if (frame?.Element(Pn + "xfrm") is { } old) old.ReplaceWith(replacement);
        if (transform.Element(A + "ext") is { } ext)
        {
            model.Element(Model3d + "spPr")?.Element(A + "xfrm")?.Element(A + "ext")?.ReplaceWith(new XElement(ext));
            model.Element(Model3d + "objViewport")?.SetAttributeValue("viewportSz", Math.Max((long?)ext.Attribute("cx") ?? 1, (long?)ext.Attribute("cy") ?? 1));
        }
    }
    private static bool ApplyModelEdit(ArchivePackage package, string part, XElement tree, string operation, JsonObject args)
    {
        if (operation is not ("insert_model3d" or "set_model_view")) return false;
        var xRotation = args.Number("rotationX"); var yRotation = args.Number("rotationY"); var zRotation = args.Number("rotationZ"); var zoom = args.Number("zoom", 1);
        if (new[] { xRotation, yRotation, zRotation }.Any(v => !double.IsFinite(v) || Math.Abs(v) > 3600) || !double.IsFinite(zoom) || zoom is < .1 or > 5) throw new ArgumentException("Model rotation must be within ±3600 degrees; zoom must be 0.1–5.");
        XElement? container = null; XElement? existingModel = null; byte[] source;
        if (operation == "insert_model3d") source = Convert.FromBase64String(args.Required("base64", 45 * 1024 * 1024));
        else
        {
            container = tree.Elements(Compatibility + "AlternateContent").FirstOrDefault(e => ShapeId(e) == args.Required("shapeId", 32)) ?? throw new ArgumentException("Choose an embedded 3D model.");
            existingModel = container.Descendants(Model3d + "model3d").FirstOrDefault() ?? throw new ArgumentException("The chosen shape is not a PowerPoint 3D model.");
            source = package.Bytes(package.RelatedPart(part, existingModel.Attribute(R + "embed")?.Value ?? throw new InvalidDataException("The model relationship is missing.")));
        }
        using var model = NativeGlbModel.Read(source);
        long Unit(string key, double fallback, bool dimension = false) { var value = args.Number(key, fallback); if (!double.IsFinite(value) || (dimension ? value is <= 0 or > 100 : value is < -100 or > 100)) throw new ArgumentException("Model dimensions exceed the supported canvas."); return (long)Math.Round(value * 914400); }
        var width = container is null ? Unit("width", 5, true) : (long?)EffectiveShape(container).Element(Pn + "spPr")?.Element(A + "xfrm")?.Element(A + "ext")?.Attribute("cx") ?? 4572000;
        var height = container is null ? Unit("height", 4, true) : (long?)EffectiveShape(container).Element(Pn + "spPr")?.Element(A + "xfrm")?.Element(A + "ext")?.Attribute("cy") ?? 3657600;
        var pixelWidth = width >= height ? 720 : Math.Clamp((int)(720d * width / height), 32, 720); var pixelHeight = height >= width ? 720 : Math.Clamp((int)(720d * height / width), 32, 720);
        var poster = model.RenderPng(pixelWidth, pixelHeight, xRotation, yRotation, zRotation, zoom);
        var posterPart = "ppt/media/nawa-model-view-" + Guid.NewGuid().ToString("N") + ".png"; var posterId = "rNawaModelView" + Guid.NewGuid().ToString("N");
        package.SetBytes(posterPart, poster); package.AddContentType(posterPart, "image/png"); package.AddRelationship(part, posterId, R.NamespaceName + "/image", "/" + posterPart);
        var view = ModelScene(model, width, height, xRotation, yRotation, zRotation, zoom, posterId);
        if (container is not null)
        {
            // A fresh poster part avoids changing other objects which share the old
            // preview. The original GLB bytes and every other relationship survive.
            view.SetAttributeValue(R + "embed", existingModel!.Attribute(R + "embed")!.Value); existingModel.ReplaceWith(view);
            EffectiveShape(container).Element(Pn + "blipFill")?.Element(A + "blip")?.SetAttributeValue(R + "embed", posterId); return true;
        }
        var modelPart = "ppt/media/nawa-model-" + Guid.NewGuid().ToString("N") + ".glb"; var modelId = "rNawaModel" + Guid.NewGuid().ToString("N"); package.SetBytes(modelPart, source); package.AddContentType(modelPart, "model/gltf.binary"); package.AddRelationship(part, modelId, "http://schemas.microsoft.com/office/2017/06/relationships/model3d", "/" + modelPart); view.SetAttributeValue(R + "embed", modelId);
        var id = tree.Descendants(Pn + "cNvPr").Select(e => (uint?)e.Attribute("id") ?? 0).DefaultIfEmpty().Max() + 1; var name = args.Text("name", "3D model " + id);
        XElement Identity(string kind) => new(Pn + ("nv" + kind + "Pr"), new XElement(Pn + "cNvPr", new XAttribute("id", id), new XAttribute("name", name)), new XElement(Pn + ("cNv" + kind + "Pr")), new XElement(Pn + "nvPr"));
        XElement Transform(XNamespace space) => new(space + "xfrm", new XElement(A + "off", new XAttribute("x", Unit("x", 1)), new XAttribute("y", Unit("y", 1))), new XElement(A + "ext", new XAttribute("cx", width), new XAttribute("cy", height)));
        var frame = new XElement(Pn + "graphicFrame", Identity("GraphicFrame"), Transform(Pn), new XElement(A + "graphic", new XElement(A + "graphicData", new XAttribute("uri", Model3d.NamespaceName), view)));
        var picture = new XElement(Pn + "pic", Identity("Pic"), new XElement(Pn + "blipFill", new XElement(A + "blip", new XAttribute(R + "embed", posterId)), new XElement(A + "stretch", new XElement(A + "fillRect"))), new XElement(Pn + "spPr", Transform(A), new XElement(A + "prstGeom", new XAttribute("prst", "rect"), new XElement(A + "avLst"))));
        tree.Add(new XElement(Compatibility + "AlternateContent", new XAttribute(XNamespace.Xmlns + "mc", Compatibility.NamespaceName), new XElement(Compatibility + "Choice", new XAttribute(XNamespace.Xmlns + "am3d", Model3d.NamespaceName), new XAttribute("Requires", "am3d"), frame), new XElement(Compatibility + "Fallback", picture))); return true;
    }
    private static XElement ModelScene(NativeGlbModel model, long width, long height, double x, double y, double z, double zoom, string posterId)
    {
        const long ratio = 1_000_000; const double meter = 36_000_000; var extent = Math.Max(model.Size.X, Math.Max(model.Size.Y, model.Size.Z)); if (extent < 1e-12) extent = 1;
        var radius = Math.Max(.5, model.Size.Length() / extent / 2); var cameraZ = (long)Math.Round(radius / Math.Sin(Math.PI / 8) * meter); var fov = (int)Math.Round(2 * Math.Atan(Math.Tan(Math.PI / 8) / zoom) * 180 / Math.PI * 60000);
        XElement Ratio(string name, long n, long d = ratio) => new(Model3d + name, new XAttribute("n", n), new XAttribute("d", d));
        XElement Point(string name, string prefix, double a, double b, double c) => new(Model3d + name, new XAttribute(prefix + "x", (long)Math.Round(a)), new XAttribute(prefix + "y", (long)Math.Round(b)), new XAttribute(prefix + "z", (long)Math.Round(c)));
        return new XElement(Model3d + "model3d", new XElement(Model3d + "spPr", new XElement(A + "xfrm", new XElement(A + "off", new XAttribute("x", 0), new XAttribute("y", 0)), new XElement(A + "ext", new XAttribute("cx", width), new XAttribute("cy", height))), new XElement(A + "prstGeom", new XAttribute("prst", "rect"), new XElement(A + "avLst"))),
            new XElement(Model3d + "camera", Point("pos", "", 0, 0, cameraZ), Point("up", "d", 0, meter, 0), Point("lookAt", "", 0, 0, 0), new XElement(Model3d + "perspective", new XAttribute("fov", fov))),
            new XElement(Model3d + "trans", extent >= 1 ? Ratio("meterPerModelUnit", ratio, checked((long)Math.Round(extent * ratio))) : Ratio("meterPerModelUnit", checked((long)Math.Round(ratio / extent))), Point("preTrans", "d", -model.Center.X / extent * meter, -model.Center.Y / extent * meter, -model.Center.Z / extent * meter), new XElement(Model3d + "scale", Ratio("sx", ratio), Ratio("sy", ratio), Ratio("sz", ratio)), Point("rot", "a", x * 60000, y * 60000, z * 60000), Point("postTrans", "d", 0, 0, 0)),
            new XElement(Model3d + "raster", new XAttribute("rName", "NawaNative3D"), new XAttribute("rVer", "1"), new XElement(Model3d + "blip", new XAttribute(R + "embed", posterId))), new XElement(Model3d + "objViewport", new XAttribute("viewportSz", Math.Max(width, height))),
            new XElement(Model3d + "ambientLight", new XElement(Model3d + "clr", new XElement(A + "scrgbClr", new XAttribute("r", 50000), new XAttribute("g", 50000), new XAttribute("b", 50000))), Ratio("illuminance", 500000)));
    }
}
