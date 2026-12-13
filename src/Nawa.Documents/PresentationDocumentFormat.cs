using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using System.Xml.Linq;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using P = DocumentFormat.OpenXml.Presentation;

namespace Nawa.Documents;

internal sealed partial class PresentationDocumentFormat : IDocumentFormat
{
    private static readonly XNamespace Pn = "http://schemas.openxmlformats.org/presentationml/2006/main";
    private static readonly XNamespace A = "http://schemas.openxmlformats.org/drawingml/2006/main";
    private static readonly XNamespace R = ArchivePackage.RelationshipIds;
    public string Kind => "slides";
    public byte[] Create(string title, string content)
    {
        using var output = new MemoryStream();
        using (var document = PresentationDocument.Create(output, PresentationDocumentType.Presentation, true))
        {
            document.PackageProperties.Title = title;
            var main = document.AddPresentationPart();
            var master = main.AddNewPart<SlideMasterPart>("rIdMaster"); var layout = master.AddNewPart<SlideLayoutPart>("rIdLayout"); layout.AddPart(master, "rIdMaster");
            Feed(layout, new XDocument(new XElement(Pn + "sldLayout", new XAttribute("type", "blank"), new XAttribute("preserve", "1"), new XElement(Pn + "cSld", ShapeTree()), new XElement(Pn + "clrMapOvr", new XElement(A + "masterClrMapping")))));
            Feed(master, new XDocument(new XElement(Pn + "sldMaster", new XElement(Pn + "cSld", ShapeTree()), ColorMap(), new XElement(Pn + "sldLayoutIdLst", new XElement(Pn + "sldLayoutId", new XAttribute("id", "2147483649"), new XAttribute(R + "id", "rIdLayout"))), new XElement(Pn + "txStyles", new XElement(Pn + "titleStyle"), new XElement(Pn + "bodyStyle"), new XElement(Pn + "otherStyle")))));
            Feed(master.AddNewPart<ThemePart>("rIdTheme"), Theme());
            var slide = main.AddNewPart<SlidePart>("rIdSlide1"); slide.AddPart(layout, "rIdLayout"); Feed(slide, Slide(title, content));
            main.Presentation = new P.Presentation(new P.SlideMasterIdList(new P.SlideMasterId { Id = 2147483648U, RelationshipId = "rIdMaster" }), new P.SlideIdList(new P.SlideId { Id = 256U, RelationshipId = "rIdSlide1" }), new P.SlideSize { Cx = 12192000, Cy = 6858000 }, new P.NotesSize { Cx = 6858000, Cy = 9144000 });
            main.Presentation.Save();
        }
        return output.ToArray();
    }
    private static void Feed(OpenXmlPart part, XDocument xml) { using var stream = new MemoryStream(Encoding.UTF8.GetBytes(xml.ToString(SaveOptions.DisableFormatting))); part.FeedData(stream); }
    private static XElement ShapeTree(params XElement[] shapes) => new(Pn + "spTree",
        new XElement(Pn + "nvGrpSpPr", new XElement(Pn + "cNvPr", new XAttribute("id", "1"), new XAttribute("name", "")), new XElement(Pn + "cNvGrpSpPr"), new XElement(Pn + "nvPr")),
        new XElement(Pn + "grpSpPr", new XElement(A + "xfrm", new XElement(A + "off", new XAttribute("x", "0"), new XAttribute("y", "0")), new XElement(A + "ext", new XAttribute("cx", "0"), new XAttribute("cy", "0")), new XElement(A + "chOff", new XAttribute("x", "0"), new XAttribute("y", "0")), new XElement(A + "chExt", new XAttribute("cx", "0"), new XAttribute("cy", "0")))), shapes);
    private static XElement TextShape(uint id, string name, string text, long x, long y, long width, long height, int fontSize) => new(Pn + "sp",
        new XElement(Pn + "nvSpPr", new XElement(Pn + "cNvPr", new XAttribute("id", id), new XAttribute("name", name)), new XElement(Pn + "cNvSpPr", new XAttribute("txBox", "1")), new XElement(Pn + "nvPr")),
        new XElement(Pn + "spPr", new XElement(A + "xfrm", new XElement(A + "off", new XAttribute("x", x), new XAttribute("y", y)), new XElement(A + "ext", new XAttribute("cx", width), new XAttribute("cy", height))), new XElement(A + "prstGeom", new XAttribute("prst", "rect"), new XElement(A + "avLst")), new XElement(A + "noFill"), new XElement(A + "ln", new XElement(A + "noFill"))),
        new XElement(Pn + "txBody", new XElement(A + "bodyPr", new XAttribute("wrap", "square")), new XElement(A + "lstStyle"), text.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n').Select(line => new XElement(A + "p", new XElement(A + "r", new XElement(A + "rPr", new XAttribute("lang", "en-US"), new XAttribute("sz", fontSize)), new XElement(A + "t", line)), new XElement(A + "endParaRPr", new XAttribute("lang", "en-US"))))));
    private static XDocument Slide(string title, string text) => new(new XElement(Pn + "sld", new XElement(Pn + "cSld", ShapeTree(TextShape(2, "Title", title, 457200, 274320, 11277600, 1005840, 3200), TextShape(3, "Body", text, 457200, 1554480, 11277600, 4572000, 2000))), new XElement(Pn + "clrMapOvr", new XElement(A + "masterClrMapping"))));
    private static XElement ColorMap() => new(Pn + "clrMap", new XAttribute("bg1", "lt1"), new XAttribute("tx1", "dk1"), new XAttribute("bg2", "lt2"), new XAttribute("tx2", "dk2"), Enumerable.Range(1, 6).Select(i => new XAttribute("accent" + i, "accent" + i)), new XAttribute("hlink", "hlink"), new XAttribute("folHlink", "folHlink"));
    private static XDocument Theme()
    {
        XElement Fill() => new(A + "solidFill", new XElement(A + "schemeClr", new XAttribute("val", "phClr")));
        var colors = new[] { ("dk1", "000000"), ("lt1", "FFFFFF"), ("dk2", "1F2937"), ("lt2", "F3F4F6"), ("accent1", "2563EB"), ("accent2", "059669"), ("accent3", "D97706"), ("accent4", "7C3AED"), ("accent5", "DB2777"), ("accent6", "0891B2"), ("hlink", "0563C1"), ("folHlink", "954F72") };
        XElement Font(string name) => new(A + name, new XElement(A + "latin", new XAttribute("typeface", "Arial")), new XElement(A + "ea", new XAttribute("typeface", "Yu Gothic")), new XElement(A + "cs", new XAttribute("typeface", "Arial")));
        return new(new XElement(A + "theme", new XAttribute("name", "Nawa"), new XElement(A + "themeElements",
            new XElement(A + "clrScheme", new XAttribute("name", "Nawa"), colors.Select(pair => new XElement(A + pair.Item1, new XElement(A + "srgbClr", new XAttribute("val", pair.Item2))))),
            new XElement(A + "fontScheme", new XAttribute("name", "Nawa"), Font("majorFont"), Font("minorFont")),
            new XElement(A + "fmtScheme", new XAttribute("name", "Nawa"), new XElement(A + "fillStyleLst", Enumerable.Range(0, 3).Select(_ => Fill())), new XElement(A + "lnStyleLst", Enumerable.Range(1, 3).Select(i => new XElement(A + "ln", new XAttribute("w", i * 12700), Fill(), new XElement(A + "prstDash", new XAttribute("val", "solid"))))), new XElement(A + "effectStyleLst", Enumerable.Range(0, 3).Select(_ => new XElement(A + "effectStyle", new XElement(A + "effectLst")))), new XElement(A + "bgFillStyleLst", Enumerable.Range(0, 3).Select(_ => Fill()))))));
    }
    private static (ArchivePackage Package, string Main, XDocument Presentation) Open(byte[] bytes)
    {
        var package = new ArchivePackage(bytes); var main = package.MainPart(); var xml = package.Xml(main);
        if (xml.Root?.Name != Pn + "presentation") throw new DocumentOperationException("UNSUPPORTED_FORMAT", "The presentation is not a supported transitional PPTX file.");
        return (package, main, xml);
    }
    private static IEnumerable<XElement> Slides(XDocument presentation) => presentation.Root?.Element(Pn + "sldIdLst")?.Elements(Pn + "sldId") ?? [];
    public DocumentContent Read(byte[] bytes)
    {
        var (package, main, presentation) = Open(bytes); var slides = new JsonArray(); var index = 0; var text = new List<string>(); var warnings = new List<string>();
        foreach (var slide in Slides(presentation))
        {
            var part = package.RelatedPart(main, (string?)slide.Attribute(R + "id") ?? ""); var xml = package.Xml(part); var shapes = new JsonArray(); var slideText = new List<string>();
            foreach (var shape in xml.Descendants(Pn + "sp"))
            {
                var properties = shape.Element(Pn + "nvSpPr")?.Element(Pn + "cNvPr"); var transform = shape.Element(Pn + "spPr")?.Element(A + "xfrm");
                var shapeText = string.Join('\n', shape.Element(Pn + "txBody")?.Elements(A + "p").Select(p => XmlText.ParagraphText(p, A)) ?? []); slideText.Add(shapeText);
                double Number(XElement? node, string key) => long.TryParse((string?)node?.Attribute(key), CultureInfo.InvariantCulture, out var result) ? result / 914400d : 0;
                shapes.Add(new JsonObject { ["id"] = (string?)properties?.Attribute("id"), ["name"] = (string?)properties?.Attribute("name"), ["text"] = shapeText, ["x"] = Number(transform?.Element(A + "off"), "x"), ["y"] = Number(transform?.Element(A + "off"), "y"), ["width"] = Number(transform?.Element(A + "ext"), "cx"), ["height"] = Number(transform?.Element(A + "ext"), "cy"), ["geometryUnits"] = "inches" });
            }
            // Tables and diagram text remain readable even when they are not editable here.
            var allText = string.Join('\n', xml.Descendants(A + "p").Select(p => XmlText.ParagraphText(p, A)));
            var visual = ReadVisualSlide(package, part, xml);
            visual["id"] = (string?)slide.Attribute("id"); visual["index"] = index++; visual["text"] = allText;
            foreach (var warning in visual["renderWarnings"] as JsonArray ?? []) warnings.Add(warning!.ToString());
            slides.Add(visual); text.Add(allText);
        }
        var layouts = new JsonArray(package.Names.Where(p => p.Contains("/slideLayouts/", StringComparison.Ordinal) && p.EndsWith(".xml", StringComparison.Ordinal)).Select(p => (Part: p, Xml: package.Xml(p))).Where(p => p.Xml.Root?.Name == Pn + "sldLayout").Select(p => (JsonNode)new JsonObject { ["part"] = p.Part, ["name"] = p.Xml.Root?.Element(Pn + "cSld")?.Attribute("name")?.Value ?? p.Xml.Root?.Attribute("type")?.Value ?? Path.GetFileNameWithoutExtension(p.Part) }).ToArray());
        var size = presentation.Root?.Element(Pn + "sldSz");
        return new(string.Join("\n\n", text), new JsonObject { ["slides"] = slides, ["layouts"] = layouts, ["widthEmu"] = (long?)size?.Attribute("cx"), ["heightEmu"] = (long?)size?.Attribute("cy") }, [.. package.Signed ? new[] { "Digital signatures are present; the presentation is read-only." } : [], .. warnings.Distinct().Take(100)], package.Signed);
    }
    public DocumentEdit Apply(byte[] bytes, string operation, JsonObject arguments)
    {
        var (package, main, presentation) = Open(bytes); package.RequireEditable(); var changed = 1;
        XElement Selected() => Slides(presentation).FirstOrDefault(x => (string?)x.Attribute("id") == arguments.Required("slideId", 32)) ?? throw new ArgumentException("Choose a slideId returned by documents.read.");
        if (operation == "set_slide_text")
        {
            var slide = Selected(); var part = package.RelatedPart(main, (string?)slide.Attribute(R + "id") ?? ""); var xml = package.Xml(part);
            var shapeId = arguments.Required("shapeId", 32);
            var shape = xml.Descendants(Pn + "sp").FirstOrDefault(x => (string?)x.Element(Pn + "nvSpPr")?.Element(Pn + "cNvPr")?.Attribute("id") == shapeId) ?? throw new ArgumentException("Choose a text shape ID returned by documents.read.");
            var body = shape.Element(Pn + "txBody") ?? throw new DocumentOperationException("UNSUPPORTED_CONTENT", "The chosen shape has no text body."); var paragraphs = body.Elements(A + "p").ToList();
            if (paragraphs.Any(p => p.Descendants(A + "fld").Any())) throw new DocumentOperationException("UNSUPPORTED_CONTENT", "This shape contains live fields and cannot be overwritten here.");
            var lines = arguments.Required("text").Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
            for (var i = 0; i < Math.Max(lines.Length, paragraphs.Count); i++)
            {
                if (i < paragraphs.Count) XmlText.SetParagraphText(paragraphs[i], A, i < lines.Length ? lines[i] : "");
                else { var paragraph = new XElement(A + "p", new XElement(A + "r", new XElement(A + "t", lines[i]))); body.Add(paragraph); }
            }
            package.SetXml(part, xml);
        }
        else if (operation == "replace_text")
        {
            changed = 0;
            foreach (var slide in Slides(presentation))
            {
                var part = package.RelatedPart(main, (string?)slide.Attribute(R + "id") ?? ""); var xml = package.Xml(part); var count = 0;
                foreach (var paragraph in xml.Descendants(A + "p").Where(p => !p.Descendants(A + "fld").Any())) count += XmlText.ReplaceInRuns(paragraph, A, arguments.Required("find"), arguments.Required("replace"), arguments.Flag("matchCase", true));
                if (count > 0) { package.SetXml(part, xml); changed += count; }
            }
        }
        else if (operation == "add_slide")
        {
            var first = Slides(presentation).FirstOrDefault() ?? throw new DocumentOperationException("UNSUPPORTED_CONTENT", "Adding a slide requires an existing slide layout.");
            var firstPart = package.RelatedPart(main, (string?)first.Attribute(R + "id") ?? "");
            var layoutRelationship = package.Xml(ArchivePackage.RelationshipsPart(firstPart)).Root?.Elements().FirstOrDefault(x => ((string?)x.Attribute("Type"))?.EndsWith("/slideLayout", StringComparison.Ordinal) == true) ?? throw new InvalidDataException("The original slide has no layout relationship.");
            var layout = ArchivePackage.ResolvePart(firstPart, (string?)layoutRelationship.Attribute("Target") ?? "");
            var folder = main[..(main.LastIndexOf('/') + 1)]; var part = folder + "slides/nawa-" + Guid.NewGuid().ToString("N") + ".xml"; var rid = "rNawa" + Guid.NewGuid().ToString("N");
            package.SetXml(part, Slide(arguments.Text("title", "New slide"), arguments.Text("text")));
            package.AddRelationship(part, "rIdLayout", R.NamespaceName + "/slideLayout", "/" + layout);
            package.AddRelationship(main, rid, R.NamespaceName + "/slide", part[folder.Length..]); package.AddContentType(part, "application/vnd.openxmlformats-officedocument.presentationml.slide+xml");
            var id = Slides(presentation).Select(x => uint.TryParse((string?)x.Attribute("id"), out var value) ? value : 255U).DefaultIfEmpty(255U).Max() + 1;
            presentation.Root!.Element(Pn + "sldIdLst")!.Add(new XElement(Pn + "sldId", new XAttribute("id", id), new XAttribute(R + "id", rid))); package.SetXml(main, presentation);
        }
        else if (operation == "move_slide")
        {
            var selected = Selected(); var list = Slides(presentation).ToList(); var index = arguments.Int("index", -1);
            if (index < 0 || index >= list.Count) throw new ArgumentException("The target slide index is out of range.");
            list.Remove(selected); list.Insert(index, selected); presentation.Root!.Element(Pn + "sldIdLst")!.ReplaceNodes(list); package.SetXml(main, presentation);
        }
        else if (!ApplyVisualOperation(package, main, presentation, operation, arguments)) Input.Unsupported(Kind, operation);
        return changed == 0 ? new(bytes, "No matching text was found.", 0) : new(package.Build(), $"Applied {operation}.", changed);
    }
}
