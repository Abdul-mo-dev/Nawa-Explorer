// C# adaptation of GenOffice ppt2pptx/pptx-writer.ts (Apache-2.0).
// XML is built with the native OPC package and escaped through XElement.
using System.Globalization;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace Nawa.Documents;

public static partial class NativePptImporter
{
    private static byte[] WritePresentation(Context doc, Presentation source) => new PptxWriter(doc).Write(source);
    private sealed class PptxWriter
    {
        private readonly Context doc; private readonly ArchivePackage package; private readonly XDocument presentation, firstSlide;
        private readonly string firstPart, firstRid, layout; private readonly Dictionary<uint, string> mediaParts = []; private int fieldCounter;
        public PptxWriter(Context context)
        {
            doc = context; package = new(new PresentationDocumentFormat().Create("Imported legacy presentation", "")); presentation = package.Xml("ppt/presentation.xml");
            var first = presentation.Root!.Element(P + "sldIdLst")!.Element(P + "sldId")!; firstRid = (string)first.Attribute(R + "id")!; firstPart = package.RelatedPart("ppt/presentation.xml", firstRid); firstSlide = package.Xml(firstPart);
            var link = package.Xml(ArchivePackage.RelationshipsPart(firstPart)).Root!.Elements().First(x => ((string?)x.Attribute("Type"))?.EndsWith("/slideLayout", StringComparison.Ordinal) == true);
            layout = ArchivePackage.ResolvePart(firstPart, (string)link.Attribute("Target")!);
        }
        public byte[] Write(Presentation source)
        {
            var root = presentation.Root!; var ids = root.Element(P + "sldIdLst")!; ids.RemoveNodes();
            var dimensions = root.Element(P + "sldSz")!; dimensions.SetAttributeValue("cx", Round(doc.Width * EmuPerMaster)); dimensions.SetAttributeValue("cy", Round(doc.Height * EmuPerMaster)); dimensions.Attribute("type")?.Remove();
            for (var i = 0; i < source.Slides.Count; i++)
            {
                doc.Token.ThrowIfCancellationRequested(); var part = i == 0 ? firstPart : "ppt/slides/legacy-slide-" + (i + 1) + ".xml"; var rid = i == 0 ? firstRid : "rLegacySlide" + (i + 1);
                if (i > 0) { package.AddRelationship("ppt/presentation.xml", rid, R.NamespaceName + "/slide", part[4..]); package.AddRelationship(part, "rLegacyLayout", R.NamespaceName + "/slideLayout", "/" + layout); package.AddContentType(part, "application/vnd.openxmlformats-officedocument.presentationml.slide+xml"); }
                ids.Add(new XElement(P + "sldId", new XAttribute("id", 256 + i), new XAttribute(R + "id", rid)));
                var sourceSlide = source.Slides[i]; var relationships = new Dictionary<uint, string>();
                var tree = new XElement(P + "spTree", firstSlide.Descendants(P + "spTree").First().Elements().Take(2).Select(x => new XElement(x))); var id = 2;
                var background = new XElement(P + "bg", new XElement(P + "bgPr", FillXml(sourceSlide.Background, part, relationships), new XElement(A + "effectLst")));
                foreach (var shape in sourceSlide.Shapes) { doc.Step(); if (ShapeXml(shape, id++, i + 1, part, relationships) is { } element) tree.Add(element); }
                package.SetXml(part, new XDocument(new XElement(P + "sld", new XAttribute(XNamespace.Xmlns + "p", P), new XAttribute(XNamespace.Xmlns + "a", A), new XAttribute(XNamespace.Xmlns + "r", R), new XElement(P + "cSld", new XAttribute("name", "Slide " + (i + 1)), background, tree), new XElement(P + "clrMapOvr", new XElement(A + "masterClrMapping")))));
            }
            package.SetXml("ppt/presentation.xml", presentation); return package.Build();
        }
        private string? PictureRelationship(uint pib, string owner, Dictionary<uint, string> relationships)
        {
            if (relationships.TryGetValue(pib, out var known)) return known;
            if (!mediaParts.TryGetValue(pib, out var path))
            {
                if (doc.Pictures.Get(pib) is not { } media) { doc.Warn("One or more legacy pictures were unavailable and were omitted."); return null; }
                path = "ppt/media/legacy-image-" + (mediaParts.Count + 1) + "." + media.Extension; package.SetBytes(path, media.Bytes); package.AddContentType(path, media.Mime); mediaParts[pib] = path;
            }
            var rid = "rLegacyImage" + (relationships.Count + 1); relationships[pib] = rid; package.AddRelationship(owner, rid, R.NamespaceName + "/image", "/" + path); return rid;
        }
        private XElement FillXml(Fill? fill, string part, Dictionary<uint, string> media)
        {
            if (fill is null || fill.Kind == "background") return new(A + "noFill");
            if (fill.Kind == "solid") return Solid(fill.Color, fill.Alpha);
            if (fill.Kind == "pattern") return new(A + "pattFill", new XAttribute("prst", fill.Pattern ?? "pct50"), new XElement(A + "fgClr", Rgb(fill.Color)), new XElement(A + "bgClr", Rgb(fill.Background ?? "FFFFFF")));
            if (fill.Kind == "gradient")
            {
                var shade = fill.Radial is { } radial ? new XElement(A + "path", new XAttribute("path", fill.RadialPath ?? "rect"), Insets("fillToRect", radial.Select(value => Round(value * 100000)).ToArray())) : new XElement(A + "lin", new XAttribute("ang", Round(fill.Angle * 60000)), new XAttribute("scaled", "0"));
                return new(A + "gradFill", new XAttribute("rotWithShape", "1"), new XElement(A + "gsLst", fill.Stops.Select(stop => new XElement(A + "gs", new XAttribute("pos", Round(stop.Position * 1000)), Rgb(stop.Color)))), shade);
            }
            var rid = PictureRelationship(fill.Picture, part, media); if (rid is null) return new(A + "noFill");
            var placement = fill.Tile ? new XElement(A + "tile", new XAttribute("tx", 0), new XAttribute("ty", 0), new XAttribute("sx", 100000), new XAttribute("sy", 100000), new XAttribute("flip", "none"), new XAttribute("algn", "tl")) : new XElement(A + "stretch", new XElement(A + "fillRect"));
            return new(A + "blipFill", new XElement(A + "blip", new XAttribute(R + "embed", rid)), placement);
        }
        private XElement? ShapeXml(Shape shape, int id, int slide, string part, Dictionary<uint, string> media)
        {
            if (shape.Width < 0 || shape.Height < 0 || Math.Abs((double)shape.X) > 1e12 || Math.Abs((double)shape.Y) > 1e12 || shape.Width > 1e12 || shape.Height > 1e12) throw Corrupt("A legacy shape has invalid or unbounded geometry.");
            if (shape.IsPicture)
            {
                var rid = PictureRelationship(shape.Picture, part, media); if (rid is null) return null;
                var blip = new XElement(A + "blip", new XAttribute(R + "embed", rid));
                if (shape.Transparent is { } color) blip.Add(new XElement(A + "clrChange", new XElement(A + "clrFrom", Rgb(color)), new XElement(A + "clrTo", Rgb(color, 0))));
                return new(P + "pic", new XElement(P + "nvPicPr", Identity(id, "Picture"), new XElement(P + "cNvPicPr", new XElement(A + "picLocks", new XAttribute("noChangeAspect", "1"))), new XElement(P + "nvPr")),
                    new XElement(P + "blipFill", blip, shape.Crop is { } crop ? Insets("srcRect", crop) : null, new XElement(A + "stretch", new XElement(A + "fillRect"))),
                    new XElement(P + "spPr", Transform(shape), new XElement(A + "prstGeom", new XAttribute("prst", "rect"), new XElement(A + "avLst")), LineXml(shape.Line)));
            }
            var useBackground = shape.Fill?.Kind == "background";
            return new(P + "sp", useBackground ? new XAttribute("useBgFill", "1") : null,
                new XElement(P + "nvSpPr", Identity(id, "Shape"), new XElement(P + "cNvSpPr", shape.Text is not null && shape.Fill is null && shape.Line is null ? new XAttribute("txBox", "1") : null), new XElement(P + "nvPr")),
                new XElement(P + "spPr", Transform(shape), GeometryXml(shape), useBackground ? null : FillXml(shape.Fill, part, media), LineXml(shape.Line)), shape.Text is null ? null : TextXml(shape.Text, slide));
        }
        private static XElement Identity(int id, string kind) => new(P + "cNvPr", new XAttribute("id", id), new XAttribute("name", kind + " " + id));
        private static XElement Rgb(string color, double? alpha = null) => new(A + "srgbClr", new XAttribute("val", color), alpha is < 1 ? new XElement(A + "alpha", new XAttribute("val", Round(Math.Clamp(alpha.Value, 0, 1) * 100000))) : null);
        private static XElement Solid(string color, double? alpha = null) => new(A + "solidFill", Rgb(color, alpha));
        private static XElement Insets(string name, IReadOnlyList<long> values) => new(A + name, new XAttribute("l", values[0]), new XAttribute("t", values[1]), new XAttribute("r", values[2]), new XAttribute("b", values[3]));
        private static XElement LineXml(Line? line) => line is null ? new(A + "ln", new XElement(A + "noFill")) : new(A + "ln", new XAttribute("w", line.Width), line.Compound is null ? null : new XAttribute("cmpd", line.Compound), Solid(line.Color), line.Dash is null ? null : new XElement(A + "prstDash", new XAttribute("val", line.Dash)));
        private static XElement Transform(Shape shape) => new(A + "xfrm", shape.Rotation != 0 ? new XAttribute("rot", Round(shape.Rotation * 60000)) : null, shape.FlipH ? new XAttribute("flipH", "1") : null, shape.FlipV ? new XAttribute("flipV", "1") : null,
            new XElement(A + "off", new XAttribute("x", shape.X), new XAttribute("y", shape.Y)), new XElement(A + "ext", new XAttribute("cx", shape.Width), new XAttribute("cy", shape.Height)));
        private static XElement GeometryXml(Shape shape)
        {
            if (shape.Path is not { } path) return new(A + "prstGeom", new XAttribute("prst", shape.Preset ?? "rect"), new XElement(A + "avLst", shape.Adjust.Select(pair => new XElement(A + "gd", new XAttribute("name", pair.Key), new XAttribute("fmla", "val " + pair.Value.ToString(CultureInfo.InvariantCulture))))));
            var drawing = new XElement(A + "path", new XAttribute("w", Math.Max(1, Round(path.Width))), new XAttribute("h", Math.Max(1, Round(path.Height))));
            XElement Point((double X, double Y) point) => new(A + "pt", new XAttribute("x", Round(point.X)), new XAttribute("y", Round(point.Y)));
            foreach (var command in path.Commands)
            {
                if (command.Kind == "move" && command.Points.Count != 0) drawing.Add(new XElement(A + "moveTo", Point(command.Points[0])));
                else if (command.Kind == "line") foreach (var point in command.Points) drawing.Add(new XElement(A + "lnTo", Point(point)));
                else if (command.Kind == "curve") for (var i = 0; i + 3 <= command.Points.Count; i += 3) drawing.Add(new XElement(A + "cubicBezTo", Point(command.Points[i]), Point(command.Points[i + 1]), Point(command.Points[i + 2])));
                else if (command.Kind == "close") drawing.Add(new XElement(A + "close"));
            }
            return new(A + "custGeom", new XElement(A + "avLst"), new XElement(A + "gdLst"), new XElement(A + "ahLst"), new XElement(A + "cxnLst"), new XElement(A + "rect", new XAttribute("l", "0"), new XAttribute("t", "0"), new XAttribute("r", "r"), new XAttribute("b", "b")), new XElement(A + "pathLst", drawing));
        }
        private XElement TextXml(TextBody body, int slide)
        {
            var properties = new XElement(A + "bodyPr", new XAttribute("wrap", body.Wrap ? "square" : "none"), new XAttribute("lIns", body.Insets[0]), new XAttribute("tIns", body.Insets[1]), new XAttribute("rIns", body.Insets[2]), new XAttribute("bIns", body.Insets[3]), new XAttribute("anchor", body.Anchor), body.Center ? new XAttribute("anchorCtr", "1") : null, body.Vertical is not null ? new XAttribute("vert", body.Vertical) : null, body.AutoFit ? new XElement(A + "spAutoFit") : null);
            return new(P + "txBody", properties, new XElement(A + "lstStyle"), body.Paragraphs.Select(paragraph => ParagraphXml(paragraph, slide)));
        }
        private static XElement? Spacing(string name, long? value) => value is null or 0 ? null : new(A + name, new XElement(A + (value > 0 ? "spcPct" : "spcPts"), new XAttribute("val", value > 0 ? Math.Min(value.Value * 1000, 201000000) : Math.Min(Round(Math.Abs(value.Value) * 12.5), 158400))));
        private XElement ParagraphXml(ResolvedParagraph paragraph, int slide)
        {
            var p = paragraph.Props; string[] align = ["l", "ctr", "r", "just", "dist"]; var alignment = p.Value("align");
            var properties = new XElement(A + "pPr", new XAttribute("marL", Math.Clamp(Round(p.Value("leftMargin") * EmuPerMaster), 0, 51206400)), new XAttribute("indent", Math.Clamp(Round((p.Value("indent") - p.Value("leftMargin")) * EmuPerMaster), -51206400, 51206400)), new XAttribute("lvl", Math.Clamp(p.Value("level"), 0, 8)), new XAttribute("algn", alignment >= 0 && alignment < align.Length ? align[alignment] : "l"), p.Optional("direction") is { } direction ? new XAttribute("rtl", direction != 0 ? "1" : "0") : null,
                Spacing("lnSpc", p.Optional("lineSpacing")), Spacing("spcBef", p.Optional("spaceBefore")), Spacing("spcAft", p.Optional("spaceAfter")));
            if (p.Flag("bullet") && paragraph.Runs.Count != 0)
            {
                if (paragraph.BulletColor is { } color) properties.Add(new XElement(A + "buClr", Rgb(color)));
                var size = p.Value("bulletHasSize", 1) != 0 ? p.Value("bulletSize") : 0;
                if (size > 0) properties.Add(new XElement(A + "buSzPct", new XAttribute("val", Math.Clamp(size * 1000, 25000, 400000))));
                else if (size < 0) properties.Add(new XElement(A + "buSzPts", new XAttribute("val", Math.Clamp(-size * 100, 100, 400000))));
                if (paragraph.BulletFont is { } font) properties.Add(new XElement(A + "buFont", new XAttribute("typeface", Clean(font))));
                if (paragraph.Number is { Scheme: >= 0 } number && number.Scheme < AutoNumberSchemes.Length) properties.Add(new XElement(A + "buAutoNum", new XAttribute("type", AutoNumberSchemes[number.Scheme]), new XAttribute("startAt", Math.Clamp(number.Start, 1, 32767))));
                else properties.Add(new XElement(A + "buChar", new XAttribute("char", Clean(((char)p.Value("bulletChar", '•')).ToString()) is { Length: > 0 } mark ? mark : "•")));
            }
            else properties.Add(new XElement(A + "buNone"));
            if (paragraph.Tabs is { Count: > 0 } tabs)
            {
                string[] names = ["l", "ctr", "r", "dec"];
                properties.Add(new XElement(A + "tabLst", tabs.Select(tab => new XElement(A + "tab", new XAttribute("pos", Math.Clamp(Round(tab.Position * EmuPerMaster), -51206400, 51206400)), new XAttribute("algn", tab.Type >= 0 && tab.Type < names.Length ? names[tab.Type] : "l")))));
            }
            return new(A + "p", properties, paragraph.Runs.SelectMany(run => RunXml(run, slide)), new XElement(A + "endParaRPr", new XAttribute("sz", Math.Clamp(paragraph.EndSize * 100, 100, 400000))));
        }
        private IEnumerable<XElement> RunXml(ResolvedRun run, int slide)
        {
            var p = run.Props; var properties = new XElement(A + "rPr", new XAttribute("sz", Math.Clamp(p.Value("size", 18) * 100, 100, 400000)), new XAttribute("b", p.Flag("bold") ? "1" : "0"), new XAttribute("i", p.Flag("italic") ? "1" : "0"), new XAttribute("u", p.Flag("underline") ? "sng" : "none"), p.Value("position") != 0 ? new XAttribute("baseline", Math.Clamp(p.Value("position") * 1000, -100000, 100000)) : null, Solid(run.Color));
            if (run.Shadow is { } shadow) properties.Add(new XElement(A + "effectLst", new XElement(A + "outerShdw", new XAttribute("blurRad", 38100), new XAttribute("dist", 38100), new XAttribute("dir", 2700000), new XAttribute("algn", "tl"), Rgb(shadow, .43137))));
            if (run.Font is { } font) properties.Add(new XElement(A + "latin", new XAttribute("typeface", Clean(font))));
            if (run.EastAsiaFont is { } eastAsia) properties.Add(new XElement(A + "ea", new XAttribute("typeface", Clean(eastAsia))));
            if (run.Font is { } complexFont) properties.Add(new XElement(A + "cs", new XAttribute("typeface", Clean(complexFont))));
            if (run.Field is { } field)
            {
                var text = field == "slidenum" ? slide.ToString(CultureInfo.InvariantCulture) : run.Text == "*" ? "" : run.Text;
                if (field != "slidenum") doc.Warn("Date/header/footer fields retain their field type, but a missing cached value must be refreshed in the destination application.");
                yield return new XElement(A + "fld", new XAttribute("id", "{" + (++fieldCounter).ToString("X8") + "-0000-0000-0000-000000000000}"), new XAttribute("type", field), properties, new XElement(A + "t", Clean(text))); yield break;
            }
            var lines = run.Text.Split('\v'); for (var i = 0; i < lines.Length; i++) { if (i != 0) yield return new XElement(A + "br", new XElement(properties)); if (lines[i].Length != 0) yield return new XElement(A + "r", new XElement(properties), new XElement(A + "t", Clean(lines[i]))); }
        }
        private static string Clean(string text)
        {
            var output = new StringBuilder(); foreach (var rune in text.EnumerateRunes()) if (rune.Value is 9 or 10 or 13 || rune.Value >= 32 && rune.Value is not (0xfffe or 0xffff)) output.Append(rune.ToString()); return output.ToString();
        }
    }
}
