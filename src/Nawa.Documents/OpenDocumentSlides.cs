using System.Globalization;
using System.Xml.Linq;

namespace Nawa.Documents;

public static partial class OpenDocumentImporter
{
    private static byte[] ConvertSlides(Context context, string title) => new SlideBuilder(context, title).Build();
    private sealed class SlideBuilder
    {
        private readonly Context context; private readonly ArchivePackage package; private readonly XDocument presentation, firstSlide; private readonly string firstPart, firstRid, layout;
        private readonly long width, height; private int imageId, linkId;
        internal SlideBuilder(Context ctx, string title)
        {
            context = ctx; package = new(new PresentationDocumentFormat().Create(title, "")); presentation = package.Xml("ppt/presentation.xml");
            var first = presentation.Root!.Element(P + "sldIdLst")!.Element(P + "sldId")!; firstRid = (string)first.Attribute(R + "id")!; firstPart = package.RelatedPart("ppt/presentation.xml", firstRid); firstSlide = package.Xml(firstPart);
            var layoutLink = package.Xml(ArchivePackage.RelationshipsPart(firstPart)).Root!.Elements().First(x => ((string?)x.Attribute("Type"))?.EndsWith("/slideLayout", StringComparison.Ordinal) == true); layout = ArchivePackage.ResolvePart(firstPart, (string)layoutLink.Attribute("Target")!);
            width = Math.Clamp(Length((string?)ctx.PageLayout?.Attribute(F + "page-width")) ?? 12192000, 914400, 91440000); height = Math.Clamp(Length((string?)ctx.PageLayout?.Attribute(F + "page-height")) ?? 6858000, 914400, 91440000);
            presentation.Root.Element(P + "sldSz")!.SetAttributeValue("cx", width); presentation.Root.Element(P + "sldSz")!.SetAttributeValue("cy", height);
        }
        internal byte[] Build()
        {
            var pages = context.Body.Elements(D + "page").ToArray(); if (pages.Length is < 1 or > 2000) throw new DocumentOperationException("IMPORT_LIMIT", "Import between 1 and 2000 OpenDocument slides.");
            var ids = presentation.Root!.Element(P + "sldIdLst")!; ids.RemoveNodes();
            for (var index = 0; index < pages.Length; index++)
            {
                context.Cancellation.ThrowIfCancellationRequested(); var part = index == 0 ? firstPart : "ppt/slides/odf-slide-" + (index + 1) + ".xml"; var rid = index == 0 ? firstRid : "rOdfSlide" + (index + 1);
                if (index > 0) { package.AddRelationship("ppt/presentation.xml", rid, R.NamespaceName + "/slide", part[4..]); package.AddRelationship(part, "rOdfLayout", R.NamespaceName + "/slideLayout", "/" + layout); package.AddContentType(part, "application/vnd.openxmlformats-officedocument.presentationml.slide+xml"); }
                ids.Add(new XElement(P + "sldId", new XAttribute("id", 256 + index), new XAttribute(R + "id", rid)));
                var tree = new XElement(P + "spTree", firstSlide.Descendants(P + "spTree").First().Elements().Take(2).Select(x => new XElement(x))); uint shape = 2;
                foreach (var source in pages[index].Elements())
                {
                    context.CheckBlock();
                    if (source.Name == Pr + "notes") { context.Drop("presentation notes"); continue; }
                    if (source.Name.NamespaceName.Contains("animation", StringComparison.Ordinal) || source.Name.LocalName is "animations" or "animation") { context.Drop("animations and transitions"); continue; }
                    if (source.Name == D + "frame")
                    {
                        if ((string?)source.Attribute(Pr + "class") == "notes") { context.Drop("presentation notes"); continue; }
                        if (source.Descendants(D + "text-box").FirstOrDefault() is { } text) tree.Add(TextShape(text, source, part, shape++));
                        else if (source.Descendants(D + "image").Any()) { if (Picture(source, part, shape++) is { } picture) tree.Add(picture); }
                        else if (source.Descendants(Tb + "table").Any()) context.Drop("presentation tables");
                        else context.Drop("embedded objects and unsupported frames");
                    }
                    else if (source.Name.Namespace == D)
                    {
                        if (source.Descendants(T + "p").Any() || source.Descendants(T + "h").Any()) { tree.Add(TextShape(source, source, part, shape++)); context.Drop("shape outlines and custom geometry (text retained)"); }
                        else context.Drop("presentation shapes");
                    }
                }
                if (pages[index].Attribute(D + "master-page-name") is not null) context.Drop("master-page inheritance (slide frames retained)");
                package.SetXml(part, new XDocument(new XElement(P + "sld", new XElement(P + "cSld", new XAttribute("name", (string?)pages[index].Attribute(D + "name") ?? "Slide " + (index + 1)), tree), new XElement(P + "clrMapOvr", new XElement(A + "masterClrMapping")))));
            }
            package.SetXml("ppt/presentation.xml", presentation); return package.Build();
        }
        private (long X, long Y, long Width, long Height) Box(XElement source)
        {
            var kind = (string?)source.Attribute(Pr + "class"); var top = kind == "title" ? .04 : .22; var size = kind == "title" ? .14 : kind == "subtitle" ? .1 : .7;
            var x = Length((string?)source.Attribute(G + "x")) ?? (long)(width * .08); var y = Length((string?)source.Attribute(G + "y")) ?? (long)(height * top);
            var w = Length((string?)source.Attribute(G + "width")) ?? (long)(width * .84); var h = Length((string?)source.Attribute(G + "height")) ?? (long)(height * size);
            if (w <= 0 || h <= 0 || w > 91440000 || h > 91440000 || Math.Abs(x) > 91440000 || Math.Abs(y) > 91440000) throw new InvalidDataException("The OpenDocument frame geometry is invalid.");
            if (source.Attribute(D + "transform") is not null) context.Drop("frame transforms"); return (x, y, w, h);
        }
        private XElement Transform((long X, long Y, long Width, long Height) box) => new(A + "xfrm", new XElement(A + "off", new XAttribute("x", box.X), new XAttribute("y", box.Y)), new XElement(A + "ext", new XAttribute("cx", box.Width), new XAttribute("cy", box.Height)));
        private XElement TextShape(XElement source, XElement frame, string owner, uint id)
        {
            var box = Box(frame); var paragraphs = new List<XElement>();
            foreach (var paragraph in source.DescendantsAndSelf().Where(x => x.Name == T + "p" || x.Name == T + "h"))
            {
                var target = new XElement(A + "p"); var properties = new XElement(A + "pPr"); var style = context.Properties((string?)paragraph.Attribute(T + "style-name"), "paragraph-properties", "paragraph", "presentation", "graphic");
                var alignment = Property(style, F + "text-align"); if (alignment is "left" or "start" or "center" or "right" or "end" or "justify") properties.SetAttributeValue("algn", alignment switch { "center" => "ctr", "right" or "end" => "r", "justify" => "just", _ => "l" });
                if (Property(style, S + "writing-mode") is "rl-tb" or "rl") properties.SetAttributeValue("rtl", "1");
                var depth = paragraph.Ancestors(T + "list").Count(); if (depth > 0) { properties.SetAttributeValue("lvl", Math.Clamp(depth - 1, 0, 8)); properties.SetAttributeValue("marL", 342900 * Math.Min(depth, 9)); properties.SetAttributeValue("indent", -285750); }
                foreach (var (sourceKey, targetKey) in new[] { ("margin-top", "spcBef"), ("margin-bottom", "spcAft") }) if (Length(Property(style, F + sourceKey)) is { } spacing) properties.Add(new XElement(A + targetKey, new XElement(A + "spcPts", new XAttribute("val", Math.Clamp((int)Math.Round(spacing / 127d), 0, 158400)))));
                properties.Add(depth > 0 ? new XElement(A + "buChar", new XAttribute("char", "•")) : new XElement(A + "buNone"));
                target.Add(properties);
                foreach (var run in context.Runs(paragraph))
                {
                    if (run.Image is not null) { context.Drop("inline pictures inside presentation text boxes"); continue; }
                    var pieces = run.Text.Split('\n'); for (var line = 0; line < pieces.Length; line++) { if (line > 0) target.Add(new XElement(A + "br")); target.Add(TextRun(run with { Text = pieces[line] }, owner)); }
                }
                target.Add(new XElement(A + "endParaRPr")); paragraphs.Add(target);
            }
            if (paragraphs.Count == 0) paragraphs.Add(new XElement(A + "p", new XElement(A + "endParaRPr")));
            return new XElement(P + "sp", new XElement(P + "nvSpPr", new XElement(P + "cNvPr", new XAttribute("id", id), new XAttribute("name", (string?)frame.Attribute(D + "name") ?? "Text " + id)), new XElement(P + "cNvSpPr", new XAttribute("txBox", "1")), new XElement(P + "nvPr")),
                new XElement(P + "spPr", Transform(box), new XElement(A + "prstGeom", new XAttribute("prst", "rect"), new XElement(A + "avLst")), new XElement(A + "noFill"), new XElement(A + "ln", new XElement(A + "noFill"))),
                new XElement(P + "txBody", new XElement(A + "bodyPr", new XAttribute("wrap", "square"), new XElement(A + "normAutofit")), new XElement(A + "lstStyle"), paragraphs));
        }
        private XElement TextRun(Inline source, string owner)
        {
            var style = source.Style; var properties = new XElement(A + "rPr");
            properties.SetAttributeValue("sz", Length(Property(style, F + "font-size")) is { } size ? Math.Clamp((int)Math.Round(size / 127d), 100, 40000) : 2000);
            var bold = Property(style, F + "font-weight"); if (bold is not null) properties.SetAttributeValue("b", bold is "bold" or "700" or "800" or "900" ? "1" : "0");
            var italic = Property(style, F + "font-style"); if (italic is not null) properties.SetAttributeValue("i", italic is "italic" or "oblique" ? "1" : "0");
            var underline = Property(style, S + "text-underline-style") ?? Property(style, S + "text-underline-type"); if (underline is not null) properties.SetAttributeValue("u", underline == "none" ? "none" : "sng");
            var strike = Property(style, S + "text-line-through-style") ?? Property(style, S + "text-line-through-type"); if (strike is not null) properties.SetAttributeValue("strike", strike == "none" ? "noStrike" : "sngStrike");
            if (Property(style, F + "font-variant") == "small-caps") properties.SetAttributeValue("cap", "small"); else if (Property(style, F + "text-transform") == "uppercase") properties.SetAttributeValue("cap", "all");
            var position = Property(style, S + "text-position"); if (position?.StartsWith("super", StringComparison.Ordinal) == true) properties.SetAttributeValue("baseline", 30000); else if (position?.StartsWith("sub", StringComparison.Ordinal) == true) properties.SetAttributeValue("baseline", -25000);
            if (Color(Property(style, F + "color")) is { } color) properties.Add(new XElement(A + "solidFill", new XElement(A + "srgbClr", new XAttribute("val", color))));
            var font = Property(style, S + "font-name") ?? Property(style, F + "font-family"); if (!string.IsNullOrEmpty(font)) properties.Add(new XElement(A + "latin", new XAttribute("typeface", font)), new XElement(A + "ea", new XAttribute("typeface", font)), new XElement(A + "cs", new XAttribute("typeface", font)));
            if (source.Link is not null)
            {
                var id = "rOdfLink" + ++linkId; var path = ArchivePackage.RelationshipsPart(owner); var xml = package.Xml(path);
                xml.Root!.Add(new XElement(ArchivePackage.Relationships + "Relationship", new XAttribute("Id", id), new XAttribute("Type", R.NamespaceName + "/hyperlink"), new XAttribute("Target", source.Link), new XAttribute("TargetMode", "External"))); package.SetXml(path, xml); properties.Add(new XElement(A + "hlinkClick", new XAttribute(R + "id", id)));
            }
            return new XElement(A + "r", properties, new XElement(A + "t", source.Text));
        }
        private XElement? Picture(XElement frame, string owner, uint id)
        {
            var image = context.ReadImage(frame); if (image is null) return null; var box = Box(frame); var name = "odf-image-" + ++imageId + "." + image.Extension; var rid = "rOdfImage" + imageId;
            package.SetBytes("ppt/media/" + name, image.Bytes); package.AddContentType("ppt/media/" + name, image.Mime); package.AddRelationship(owner, rid, R.NamespaceName + "/image", "../media/" + name);
            return new XElement(P + "pic", new XElement(P + "nvPicPr", new XElement(P + "cNvPr", new XAttribute("id", id), new XAttribute("name", (string?)frame.Attribute(D + "name") ?? name)), new XElement(P + "cNvPicPr", new XElement(A + "picLocks", new XAttribute("noChangeAspect", "1"))), new XElement(P + "nvPr")), new XElement(P + "blipFill", new XElement(A + "blip", new XAttribute(R + "embed", rid)), new XElement(A + "stretch", new XElement(A + "fillRect"))), new XElement(P + "spPr", Transform(box), new XElement(A + "prstGeom", new XAttribute("prst", "rect"), new XElement(A + "avLst"))));
        }
    }
}
