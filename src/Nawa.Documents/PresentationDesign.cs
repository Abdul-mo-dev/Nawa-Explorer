using System.Text.Json.Nodes;
using System.Xml.Linq;

namespace Nawa.Documents;

internal sealed partial class PresentationDocumentFormat
{
    private static void ApplyThemePreset(ArchivePackage package, string main, XDocument presentation, JsonObject args)
    {
        var preset = OfficeThemePresets.Get(args.Required("preset", 40)); var changed = 0;
        // The SDK places a master's theme under slideMasters/theme; imported
        // packages may use any legal part name. Follow actual relationships.
        var themeParts = package.Names.Where(path => path.EndsWith(".rels", StringComparison.Ordinal))
            .SelectMany(path => package.Xml(path).Root!.Elements().Where(relation => relation.Attribute("Type")?.Value.EndsWith("/theme", StringComparison.Ordinal) == true && relation.Attribute("TargetMode")?.Value != "External")
                .Select(relation => ArchivePackage.ResolvePart(RelationshipOwner(path), relation.Attribute("Target")?.Value ?? ""))).Distinct().ToArray();
        foreach (var part in themeParts)
        {
            var xml = package.Xml(part); if (xml.Root?.Name != A + "theme") continue;
            var elements = xml.Root.Element(A + "themeElements"); if (elements is null) continue;
            var colors = new XElement(A + "clrScheme", new XAttribute("name", preset.Name), new[] { "dk1", "lt1", "dk2", "lt2", "accent1", "accent2", "accent3", "accent4", "accent5", "accent6", "hlink", "folHlink" }.Select(key => new XElement(A + key, new XElement(A + "srgbClr", new XAttribute("val", preset.Colors[key])))));
            var currentColors = elements.Element(A + "clrScheme"); if (currentColors is null) elements.AddFirst(colors); else currentColors.ReplaceWith(colors);
            var fonts = elements.Element(A + "fontScheme"); if (fonts is null) { fonts = new XElement(A + "fontScheme"); colors.AddAfterSelf(fonts); } fonts.SetAttributeValue("name", preset.Name);
            foreach (var (name, font) in new[] { ("majorFont", preset.HeadingFont), ("minorFont", preset.BodyFont) })
            {
                var family = fonts.Element(A + name); if (family is null) { family = new XElement(A + name); fonts.Add(family); }
                SetTypeface(family, "latin", font); SetTypeface(family, "ea", preset.EastAsianFont); SetTypeface(family, "cs", "Noto Naskh Arabic");
            }
            xml.Root.SetAttributeValue("name", preset.Name); package.SetXml(part, xml); changed++;
        }
        if (changed == 0) throw new DocumentOperationException("UNSUPPORTED_CONTENT", "This presentation has no editable Office theme part.");
        var defaults = presentation.Root!.Element(Pn + "defaultTextStyle"); if (defaults is null) { defaults = new XElement(Pn + "defaultTextStyle"); var extensions = presentation.Root.Element(Pn + "extLst"); if (extensions is null) presentation.Root.Add(defaults); else extensions.AddBeforeSelf(defaults); }
        SetTextStyle(defaults, "+mn-lt", null, null); package.SetXml(main, presentation);
        foreach (var part in package.Names.Where(path => path.StartsWith("ppt/slideMasters/", StringComparison.Ordinal) && path.EndsWith(".xml", StringComparison.Ordinal)).ToArray())
        {
            var xml = package.Xml(part); if (xml.Root?.Name != Pn + "sldMaster") continue;
            var styles = xml.Root.Element(Pn + "txStyles"); if (styles is null) { styles = new XElement(Pn + "txStyles"); var extensions = xml.Root.Element(Pn + "extLst"); if (extensions is null) xml.Root.Add(styles); else extensions.AddBeforeSelf(styles); }
            EnsureMasterTextStyles(styles);
            foreach (var type in new[] { "titleStyle", "bodyStyle", "otherStyle" })
            { var style = styles.Element(Pn + type); if (style is null) { style = new XElement(Pn + type); styles.Add(style); } SetTextStyle(style, type == "titleStyle" ? "+mj-lt" : "+mn-lt", null, null); }
            package.SetXml(part, xml);
        }
    }
    private static string RelationshipOwner(string part)
    {
        if (part == "_rels/.rels") return "";
        var marker = part.LastIndexOf("_rels/", StringComparison.Ordinal);
        if (marker < 0) throw new InvalidDataException("A relationship part has no owner.");
        return part.Remove(marker, 6)[..^5];
    }
    private static void EnsureMasterTextStyles(XElement styles)
    {
        var names = new[] { "titleStyle", "bodyStyle", "otherStyle" };
        foreach (var name in names)
        {
            if (styles.Element(Pn + name) is not null) continue;
            var index = Array.IndexOf(names, name); var following = styles.Elements().FirstOrDefault(element => element.Name.LocalName == "extLst" || Array.IndexOf(names, element.Name.LocalName) > index);
            if (following is null) styles.Add(new XElement(Pn + name)); else following.AddBeforeSelf(new XElement(Pn + name));
        }
    }
    private static void SetTypeface(XElement properties, string element, string font)
    {
        var node = properties.Element(A + element); if (node is null)
        {
            node = new XElement(A + element); var order = new[] { "latin", "ea", "cs", "font", "sym", "hlinkClick", "hlinkMouseOver", "rtl", "extLst" }; var index = Array.IndexOf(order, element);
            var following = properties.Elements().FirstOrDefault(child => Array.IndexOf(order, child.Name.LocalName) > index); if (following is null) properties.Add(node); else following.AddBeforeSelf(node);
        }
        node.SetAttributeValue("typeface", font);
    }
    private static void SetTextStyle(XElement style, string? font, double? size, string? color)
    {
        for (var level = 1; level <= 9; level++)
        {
            var paragraph = style.Element(A + ("lvl" + level + "pPr"));
            if (paragraph is null) { paragraph = new XElement(A + ("lvl" + level + "pPr")); var later = style.Elements().FirstOrDefault(child => child.Name.LocalName is "extLst" || child.Name.LocalName.StartsWith("lvl", StringComparison.Ordinal) && char.IsAsciiDigit(child.Name.LocalName[3]) && child.Name.LocalName[3] - '0' > level); if (later is null) style.Add(paragraph); else later.AddBeforeSelf(paragraph); }
            var run = paragraph.Element(A + "defRPr"); if (run is null) { run = new XElement(A + "defRPr"); var extensions = paragraph.Element(A + "extLst"); if (extensions is null) paragraph.Add(run); else extensions.AddBeforeSelf(run); }
            if (font is not null) { SetTypeface(run, "latin", font); SetTypeface(run, "ea", font.StartsWith("+mj", StringComparison.Ordinal) ? "+mj-ea" : font.StartsWith("+mn", StringComparison.Ordinal) ? "+mn-ea" : "Yu Gothic"); SetTypeface(run, "cs", "Noto Naskh Arabic"); }
            if (size is not null) run.SetAttributeValue("sz", (int)Math.Round(size.Value * 100));
            if (color is not null) { run.Elements().Where(child => child.Name.LocalName is "noFill" or "solidFill" or "gradFill" or "blipFill" or "pattFill" or "grpFill").Remove(); var fill = Fill(color); var line = run.Element(A + "ln"); if (line is null) run.AddFirst(fill); else line.AddAfterSelf(fill); }
        }
    }
    private static bool ApplyDesignOperation(ArchivePackage package, string slidePart, XDocument slide, string operation, JsonObject args)
    {
        if (operation == "clear_slide_background") { slide.Root?.Element(Pn + "cSld")?.Element(Pn + "bg")?.Remove(); package.SetXml(slidePart, slide); return true; }
        if (operation is not ("set_master_background" or "set_master_text_style" or "edit_master_shape" or "insert_master_text")) return false;
        string Related(string owner, string suffix)
        {
            var rels = package.Xml(ArchivePackage.RelationshipsPart(owner)); var id = rels.Root!.Elements().FirstOrDefault(relation => relation.Attribute("Type")?.Value.EndsWith("/" + suffix, StringComparison.Ordinal) == true)?.Attribute("Id")?.Value;
            return id is null ? throw new DocumentOperationException("UNSUPPORTED_CONTENT", "This slide has no editable " + suffix + ".") : package.RelatedPart(owner, id);
        }
        var layoutPart = Related(slidePart, "slideLayout"); var masterPart = Related(layoutPart, "slideMaster");
        var part = args.Text("sourcePart", masterPart); if (part != masterPart && part != layoutPart) throw new ArgumentException("Choose this slide's own layout or master part.");
        var xml = package.Xml(part); var root = xml.Root!; var common = root.Element(Pn + "cSld") ?? throw new InvalidDataException("The master or layout has no common slide data.");
        if (operation == "set_master_background")
        {
            common.Element(Pn + "bg")?.Remove();
            if (!args.Flag("clear")) { var color = args.Required("color", 20); _ = OfficeThemePresets.Color(color); common.AddFirst(new XElement(Pn + "bg", new XElement(Pn + "bgPr", Fill(color), new XElement(A + "effectLst")))); }
        }
        else if (operation == "set_master_text_style")
        {
            if (part != masterPart) throw new ArgumentException("Text defaults belong to the slide master.");
            var kind = args.Text("kind", "body"); if (kind is not ("title" or "body" or "other")) throw new ArgumentException("Choose title, body or other master text.");
            string? font = args.ContainsKey("fontFamily") ? args.Required("fontFamily", 100) : null; if (font?.Any(char.IsControl) == true) throw new ArgumentException("Use a valid font family.");
            double? size = args.ContainsKey("fontSize") ? args.Number("fontSize") : null; if (size is not null && (!double.IsFinite(size.Value) || size is < 1 or > 400)) throw new ArgumentException("Font size must be 1–400 points.");
            string? color = args.ContainsKey("color") ? args.Required("color", 20) : null; if (color is not null) _ = OfficeThemePresets.Color(color);
            if (font is null && size is null && color is null) throw new ArgumentException("Set a master font, size or color.");
            var styles = root.Element(Pn + "txStyles"); if (styles is null) { styles = new XElement(Pn + "txStyles"); var extensions = root.Element(Pn + "extLst"); if (extensions is null) root.Add(styles); else extensions.AddBeforeSelf(styles); }
            EnsureMasterTextStyles(styles);
            SetTextStyle(styles.Element(Pn + (kind + "Style"))!, font, size, color);
        }
        else
        {
            var tree = common.Element(Pn + "spTree") ?? throw new InvalidDataException("The master or layout has no shape tree.");
            long Unit(string key, double fallback, bool dimension = false)
            { var value = args.Number(key, fallback); if (!double.IsFinite(value) || (dimension ? value is <= 0 or > 100 : value is < -100 or > 100)) throw new ArgumentException("Shape coordinates must fit the supported 100-inch canvas."); return (long)Math.Round(value * 914400); }
            if (operation == "insert_master_text")
            {
                var id = tree.Descendants(Pn + "cNvPr").Select(element => (uint?)element.Attribute("id") ?? 0).DefaultIfEmpty().Max() + 1;
                var shape = TextShape(id, args.Text("name", "Master text " + id), args.Required("text", 100000), Unit("x", .5), Unit("y", 6.8), Unit("width", 10, true), Unit("height", .5, true), 1600); StyleShape(shape, args); tree.Add(shape);
            }
            else
            {
                var shape = tree.Elements().FirstOrDefault(element => ShapeId(element) == args.Required("shapeId", 32)) ?? throw new ArgumentException("Choose a top-level object from this master or layout.");
                if (shape.Name != Pn + "sp" && shape.Name != Pn + "pic") throw new DocumentOperationException("UNSUPPORTED_CONTENT", "Only top-level master text, preset shapes and pictures can be edited here.");
                if (args.Flag("delete")) shape.Remove();
                else
                {
                    if (args.ContainsKey("text"))
                    {
                        var body = shape.Element(Pn + "txBody") ?? throw new ArgumentException("The selected master object has no text body."); if (body.Descendants(A + "fld").Any()) throw new DocumentOperationException("UNSUPPORTED_CONTENT", "This master text contains live fields.");
                        var paragraphs = body.Elements(A + "p").ToArray(); var lines = args.Required("text", 100000).Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
                        for (var index = 0; index < Math.Max(paragraphs.Length, lines.Length); index++)
                        { if (index < paragraphs.Length) XmlText.SetParagraphText(paragraphs[index], A, index < lines.Length ? lines[index] : ""); else body.Add(new XElement(A + "p", new XElement(A + "r", new XElement(A + "t", lines[index])))); }
                    }
                    StyleShape(shape, args);
                    if (new[] { "x", "y", "width", "height", "rotation" }.Any(args.ContainsKey))
                    {
                        var properties = shape.Element(Pn + "spPr") ?? throw new InvalidDataException("The master shape has no properties."); var transform = properties.Element(A + "xfrm"); if (transform is null) { transform = new XElement(A + "xfrm"); properties.AddFirst(transform); }
                        var offset = transform.Element(A + "off"); if (offset is null) { offset = new XElement(A + "off", new XAttribute("x", 0), new XAttribute("y", 0)); transform.AddFirst(offset); }
                        var extents = transform.Element(A + "ext"); if (extents is null) { extents = new XElement(A + "ext", new XAttribute("cx", 914400), new XAttribute("cy", 914400)); offset.AddAfterSelf(extents); }
                        foreach (var key in new[] { "x", "y" }) if (args.ContainsKey(key)) offset.SetAttributeValue(key, Unit(key, 0));
                        foreach (var (key, attribute) in new[] { ("width", "cx"), ("height", "cy") }) if (args.ContainsKey(key)) extents.SetAttributeValue(attribute, Unit(key, 1, true));
                        if (args.ContainsKey("rotation")) { var rotation = args.Number("rotation"); if (!double.IsFinite(rotation) || Math.Abs(rotation) > 36000) throw new ArgumentException("Use a finite rotation within 36,000 degrees."); transform.SetAttributeValue("rot", (long)Math.Round(rotation * 60000)); }
                    }
                }
            }
        }
        package.SetXml(part, xml); return true;
    }
}
