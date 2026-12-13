using System.Globalization;
using System.Text.Json.Nodes;
using System.Xml.Linq;

namespace Nawa.Documents;

/// <summary>OpenXML scene resolution. Inheritance and group transforms are display-only.</summary>
internal static partial class PresentationScene
{
    private static readonly XNamespace P = "http://schemas.openxmlformats.org/presentationml/2006/main";
    private static readonly XNamespace A = "http://schemas.openxmlformats.org/drawingml/2006/main";
    private static readonly XNamespace R = ArchivePackage.RelationshipIds;
    private static readonly XNamespace C = "http://schemas.openxmlformats.org/drawingml/2006/chart";
    private static readonly XNamespace MC = "http://schemas.openxmlformats.org/markup-compatibility/2006";
    private static readonly XNamespace M3 = "http://schemas.microsoft.com/office/drawing/2017/model3d";
    private static readonly XNamespace D = "http://schemas.openxmlformats.org/drawingml/2006/diagram";
    private readonly record struct Matrix(double A, double B, double C, double D, double X, double Y)
    {
        public static Matrix Identity => new(1, 0, 0, 1, 0, 0);
        public Matrix Then(Matrix child) => new(A * child.A + C * child.B, B * child.A + D * child.B, A * child.C + C * child.D, B * child.C + D * child.D, A * child.X + C * child.Y + X, B * child.X + D * child.Y + Y);
        public (double X, double Y) Point(double x, double y) => (A * x + C * y + X, B * x + D * y + Y);
        public JsonArray Json() => new(A, B, C, D, X, Y);
        public static Matrix Translate(double x, double y) => new(1, 0, 0, 1, x, y);
        public static Matrix Scale(double x, double y) => new(x, 0, 0, y, 0, 0);
        public static Matrix Rotate(double degrees) { var r = degrees * Math.PI / 180; return new(Math.Cos(r), Math.Sin(r), -Math.Sin(r), Math.Cos(r), 0, 0); }
    }
    internal static JsonObject Read(ArchivePackage package, string part, XDocument slide)
    {
        var layoutPart = Related(package, part, "slideLayout"); var layout = layoutPart is null ? null : package.Xml(layoutPart);
        var masterPart = layoutPart is null ? null : Related(package, layoutPart, "slideMaster"); var master = masterPart is null ? null : package.Xml(masterPart);
        var themePart = masterPart is null ? null : Related(package, masterPart, "theme"); var theme = themePart is null ? null : package.Xml(themePart);
        var presentation = package.Xml(package.MainPart()); var defaults = presentation.Root?.Element(P + "defaultTextStyle");
        var colors = new Dictionary<string, string>(StringComparer.Ordinal) { ["dk1"] = "#000000", ["lt1"] = "#FFFFFF", ["dk2"] = "#1F2937", ["lt2"] = "#F3F4F6", ["accent1"] = "#2563EB", ["accent2"] = "#059669", ["hlink"] = "#0563C1" };
        foreach (var color in theme?.Descendants(A + "clrScheme").Elements() ?? []) { var node = color.Elements().FirstOrDefault(); if (node is not null) colors[color.Name.LocalName] = "#" + (node.Attribute("lastClr")?.Value ?? node.Attribute("val")?.Value ?? "000000"); }
        var mapping = master?.Root?.Element(P + "clrMap");
        foreach (var layer in new[] { layout, slide }) if (layer?.Root?.Element(P + "clrMapOvr")?.Element(A + "overrideClrMapping") is { } overridden) mapping = overridden;
        foreach (var attribute in mapping?.Attributes() ?? []) colors[attribute.Name.LocalName] = colors.GetValueOrDefault(attribute.Value, "#000000");
        colors.TryAdd("tx1", colors["dk1"]); colors.TryAdd("bg1", colors["lt1"]); colors.TryAdd("tx2", colors["dk2"]); colors.TryAdd("bg2", colors["lt2"]);
        var major = theme?.Descendants(A + "majorFont").FirstOrDefault(); var minor = theme?.Descendants(A + "minorFont").FirstOrDefault();
        string Font(string? name) => name switch { "+mj-lt" => major?.Element(A + "latin")?.Attribute("typeface")?.Value ?? "Arial", "+mn-lt" => minor?.Element(A + "latin")?.Attribute("typeface")?.Value ?? "Arial", "+mj-ea" => major?.Element(A + "ea")?.Attribute("typeface")?.Value ?? "Noto Sans CJK JP", "+mn-ea" => minor?.Element(A + "ea")?.Attribute("typeface")?.Value ?? "Noto Sans CJK JP", "+mj-cs" => major?.Element(A + "cs")?.Attribute("typeface")?.Value ?? "Noto Naskh Arabic", "+mn-cs" => minor?.Element(A + "cs")?.Attribute("typeface")?.Value ?? "Noto Naskh Arabic", null or "" => "Arial", _ => name };
        var shapes = new JsonArray(); var groups = new JsonArray(); var warnings = new List<string>(); var visited = 0;
        XElement? Placeholder(XElement shape, XDocument? source, bool byIndex)
        {
            var ph = shape.Descendants(P + "ph").FirstOrDefault(); if (ph is null) return null; var index = ph.Attribute("idx")?.Value ?? "0"; var type = ph.Attribute("type")?.Value ?? "obj";
            var candidates = source?.Root?.Element(P + "cSld")?.Element(P + "spTree")?.Elements(P + "sp") ?? [];
            var exact = byIndex ? candidates.FirstOrDefault(s => s.Descendants(P + "ph").Any(p => (p.Attribute("idx")?.Value ?? "0") == index)) : null;
            return exact ?? candidates.FirstOrDefault(s => s.Descendants(P + "ph").Any(p => SameType(p.Attribute("type")?.Value ?? "obj", type)));
        }
        JsonArray Paragraphs(XElement body, IReadOnlyList<XElement> chain, XElement? styleDefaults, XElement? fontReference)
        {
            var result = new JsonArray(); var paragraphIndex = 0;
            foreach (var paragraph in body.Elements(A + "p"))
            {
                var own = paragraph.Element(A + "pPr"); var level = Math.Clamp((int?)own?.Attribute("lvl") ?? 0, 0, 8); var levelName = A + ("lvl" + (level + 1) + "pPr");
                var styles = new List<XElement?> { styleDefaults?.Element(levelName) };
                styles.AddRange(chain.Reverse().Select(s => s.Element(P + "txBody")?.Element(A + "lstStyle")?.Element(levelName))); styles.Add(body.Element(A + "lstStyle")?.Element(levelName)); styles.Add(own);
                var paragraphStyle = Merge(styles, A + "pPr"); var runDefault = Merge(styles.Select(s => s?.Element(A + "defRPr")), A + "rPr");
                if (fontReference is not null && runDefault.Element(A + "solidFill") is null) runDefault.Add(new XElement(A + "solidFill", fontReference.Elements().Select(e => new XElement(e))));
                var runs = new JsonArray();
                JsonObject Run(string text, XElement? specific)
                {
                    var style = Merge([runDefault, specific], A + "rPr");
                    return new() { ["text"] = text, ["fontSize"] = Math.Clamp(N(style, "sz", 2000) / 100, 1, 400), ["bold"] = True(style.Attribute("b")), ["italic"] = True(style.Attribute("i")), ["underline"] = style.Attribute("u")?.Value is not (null or "none"), ["strike"] = style.Attribute("strike")?.Value is not (null or "noStrike"), ["fontFamily"] = Font(style.Element(A + "latin")?.Attribute("typeface")?.Value), ["eastAsianFont"] = Font(style.Element(A + "ea")?.Attribute("typeface")?.Value), ["complexScriptFont"] = Font(style.Element(A + "cs")?.Attribute("typeface")?.Value), ["color"] = FillColor(style, colors["tx1"], colors), ["highlight"] = NodeColor(style.Element(A + "highlight")?.Elements().FirstOrDefault(), "transparent", colors), ["language"] = style.Attribute("lang")?.Value ?? "", ["baseline"] = N(style, "baseline") / 1000 };
                }
                string bullet = "";
                if (paragraphStyle.Element(A + "buNone") is null)
                {
                    if (paragraphStyle.Element(A + "buChar")?.Attribute("char") is { } character) bullet = character.Value + " ";
                    else if (paragraphStyle.Element(A + "buAutoNum") is { } numbering) { var number = (int)N(numbering, "startAt", 1) + paragraphIndex; bullet = numbering.Attribute("type")?.Value?.Contains("Alpha", StringComparison.Ordinal) == true ? ((char)('a' + (number - 1) % 26)).ToString() + ". " : number.ToString(CultureInfo.InvariantCulture) + ". "; }
                }
                if (bullet.Length > 0) runs.Add(Run(bullet, null));
                foreach (var child in paragraph.Elements())
                {
                    if (child.Name == A + "r" || child.Name == A + "fld") runs.Add(Run(child.Element(A + "t")?.Value ?? "", child.Element(A + "rPr")));
                    else if (child.Name == A + "br") runs.Add(Run("\n", child.Element(A + "rPr")));
                }
                if (runs.Count == 0) runs.Add(Run("", paragraph.Element(A + "endParaRPr")));
                var spacing = paragraphStyle.Element(A + "lnSpc");
                result.Add(new JsonObject { ["text"] = string.Concat(runs.Select(r => r!["text"]!.ToString())), ["runs"] = runs, ["list"] = paragraphStyle.Element(A + "buNone") is not null ? "none" : paragraphStyle.Element(A + "buAutoNum") is not null ? "number" : paragraphStyle.Element(A + "buChar") is not null ? "bullet" : "none", ["alignment"] = paragraphStyle.Attribute("algn")?.Value ?? "l", ["rtl"] = True(paragraphStyle.Attribute("rtl")), ["marginLeft"] = N(paragraphStyle, "marL") / 9525, ["marginRight"] = N(paragraphStyle, "marR") / 9525, ["indent"] = N(paragraphStyle, "indent") / 9525, ["spaceBefore"] = N(paragraphStyle.Element(A + "spcBef")?.Element(A + "spcPts"), "val") / 100, ["spaceAfter"] = N(paragraphStyle.Element(A + "spcAft")?.Element(A + "spcPts"), "val") / 100, ["linePercent"] = N(spacing?.Element(A + "spcPct"), "val", 100000) / 100000, ["linePoints"] = N(spacing?.Element(A + "spcPts"), "val") / 100 }); paragraphIndex++;
            }
            return result;
        }
        void Read(XElement shape, string owner, bool inherited, Matrix parent, List<string> ancestors, int depth)
        {
            if (++visited > 10000 || depth > 64) throw new DocumentOperationException("SLIDE_LIMIT", "A slide exceeds the native 10,000-shape/64-group-depth rendering budget.");
            if (shape.Name == MC + "AlternateContent")
            {
                var model = shape.Elements(MC + "Choice").SelectMany(e => e.Descendants(M3 + "model3d")).FirstOrDefault(); var fallback = shape.Element(MC + "Fallback"); var before = shapes.Count;
                foreach (var child in fallback?.Elements() ?? []) Read(child, owner, inherited, parent, ancestors, depth + 1);
                if (model is not null)
                {
                    foreach (var modelItem in shapes.Skip(before).OfType<JsonObject>())
                    {
                        modelItem["kind"] = "model3d"; var relationship = model.Attribute(R + "embed")?.Value; if (relationship is not null) modelItem["modelPart"] = package.RelatedPart(owner, relationship);
                        var modelRotation = model.Element(M3 + "trans")?.Element(M3 + "rot"); var fov = N(model.Element(M3 + "camera")?.Element(M3 + "perspective"), "fov", 2700000) / 60000 * Math.PI / 180;
                        modelItem["modelView"] = new JsonObject { ["rotationX"] = N(modelRotation, "ax") / 60000, ["rotationY"] = N(modelRotation, "ay") / 60000, ["rotationZ"] = N(modelRotation, "az") / 60000, ["zoom"] = Math.Clamp(Math.Tan(Math.PI / 8) / Math.Tan(Math.Clamp(fov, .001, Math.PI - .001) / 2), .1, 5) };
                    }
                    if (shapes.Count == before) warnings.Add("A 3D model has no saved raster fallback. Its source GLB is preserved; open and save a model view to create a preview.");
                }
                else if (shapes.Count == before) warnings.Add("An alternate-content object has no supported saved fallback; its original XML is preserved.");
                return;
            }
            if (shape.Name.LocalName is not ("sp" or "pic" or "graphicFrame" or "cxnSp" or "grpSp")) return;
            var identity = shape.Elements().FirstOrDefault(e => e.Name.LocalName.StartsWith("nv", StringComparison.Ordinal))?.Elements().FirstOrDefault(e => e.Name.LocalName == "cNvPr");
            if (True(identity?.Attribute("hidden"))) return;
            var ph = shape.Descendants(P + "ph").FirstOrDefault(); if (inherited && ph is not null) return;
            var id = identity?.Attribute("id")?.Value ?? ""; var layoutShape = inherited ? null : Placeholder(shape, layout, true); var masterShape = inherited ? null : Placeholder(layoutShape ?? shape, master, false);
            var chain = new[] { shape, layoutShape, masterShape }.OfType<XElement>().Distinct().ToArray();
            XElement? Property(string name) => chain.Select(s => s.Element(s.Name.Namespace + name)).FirstOrDefault(p => p is not null);
            var properties = Merge(chain.Reverse().Select(s => s.Element(s.Name.Namespace + "spPr") ?? s.Element(s.Name.Namespace + "grpSpPr")), P + "spPr");
            var transforms = chain.Select(s => (s.Element(s.Name.Namespace + "spPr") ?? s.Element(s.Name.Namespace + "grpSpPr"))?.Element(A + "xfrm") ?? s.Element(s.Name.Namespace + "xfrm")).OfType<XElement>().Reverse();
            var transform = Merge(transforms, A + "xfrm");
            var x = Inches(transform.Element(A + "off"), "x"); var y = Inches(transform.Element(A + "off"), "y"); var width = Inches(transform.Element(A + "ext"), "cx", 5); var height = Inches(transform.Element(A + "ext"), "cy", 1);
            if (!new[] { x, y, width, height }.All(double.IsFinite) || Math.Abs(x) > 1e5 || Math.Abs(y) > 1e5 || Math.Abs(width) > 1e5 || Math.Abs(height) > 1e5) throw new InvalidDataException("Slide coordinates exceed the safe native rendering range.");
            var rotation = N(transform, "rot") / 60000; var flipX = True(transform.Attribute("flipH")); var flipY = True(transform.Attribute("flipV"));
            var around = Matrix.Translate(x + width / 2, y + height / 2).Then(Matrix.Rotate(rotation)).Then(Matrix.Scale(flipX ? -1 : 1, flipY ? -1 : 1)).Then(Matrix.Translate(-x - width / 2, -y - height / 2));
            if (shape.Name.LocalName == "grpSp")
            {
                if (!inherited && ancestors.Count == 0) groups.Add(new JsonObject { ["id"] = id, ["sourceId"] = id, ["name"] = identity?.Attribute("name")?.Value ?? "Group", ["kind"] = "group", ["editable"] = true, ["zOrder"] = visited, ["x"] = x, ["y"] = y, ["width"] = width, ["height"] = height, ["rotation"] = rotation, ["flipH"] = flipX, ["flipV"] = flipY,
                    ["children"] = new JsonArray(shape.Descendants(P + "cNvPr").Skip(1).Select(child => (JsonNode?)JsonValue.Create(child.Attribute("id")?.Value ?? "")).ToArray()) });
                var childWidth = Inches(transform.Element(A + "chExt"), "cx", width); var childHeight = Inches(transform.Element(A + "chExt"), "cy", height);
                var scaleX = childWidth <= 0 ? 1 : width / childWidth; var scaleY = childHeight <= 0 ? 1 : height / childHeight;
                if (!double.IsFinite(scaleX) || !double.IsFinite(scaleY) || Math.Abs(scaleX) > 100000 || Math.Abs(scaleY) > 100000) throw new InvalidDataException("A group transform exceeds the safe rendering scale.");
                var group = parent.Then(around).Then(Matrix.Translate(x, y)).Then(Matrix.Scale(scaleX, scaleY)).Then(Matrix.Translate(-Inches(transform.Element(A + "chOff"), "x"), -Inches(transform.Element(A + "chOff"), "y")));
                foreach (var child in shape.Elements()) Read(child, owner, inherited, group, [.. ancestors, id], depth + 1); return;
            }
            var combined = parent.Then(around); var corners = new[] { parent.Point(x, y), parent.Point(x + width, y), parent.Point(x, y + height), parent.Point(x + width, y + height) };
            var style = Property("style"); var fill = FillColor(properties, "transparent", colors); var line = properties?.Element(A + "ln"); var stroke = FillColor(line, "transparent", colors);
            if (properties?.Elements().Any(e => e.Name.LocalName is "noFill" or "solidFill" or "gradFill" or "blipFill" or "pattFill") != true && style?.Element(A + "fillRef") is { } fillRef && N(fillRef, "idx") > 0) fill = NodeColor(fillRef.Elements().FirstOrDefault(), colors.GetValueOrDefault("accent1", "#2563EB"), colors);
            if (line is null && style?.Element(A + "lnRef") is { } lineRef && N(lineRef, "idx") > 0) stroke = NodeColor(lineRef.Elements().FirstOrDefault(), colors["tx1"], colors);
            var item = new JsonObject { ["id"] = inherited ? "layout:" + owner + ":" + id : id, ["sourceId"] = id, ["name"] = identity?.Attribute("name")?.Value ?? "", ["kind"] = shape.Name.LocalName == "pic" ? "image" : "shape", ["editable"] = !inherited && ancestors.Count == 0, ["inherited"] = inherited, ["zOrder"] = visited, ["ancestorIds"] = new JsonArray(ancestors.Select(s => (JsonNode?)JsonValue.Create(s)).ToArray()), ["sourcePart"] = owner,
                ["x"] = corners.Min(p => p.X), ["y"] = corners.Min(p => p.Y), ["width"] = Math.Max(.001, corners.Max(p => p.X) - corners.Min(p => p.X)), ["height"] = Math.Max(.001, corners.Max(p => p.Y) - corners.Min(p => p.Y)),
                ["renderX"] = x, ["renderY"] = y, ["renderWidth"] = width, ["renderHeight"] = height, ["matrix"] = parent.Json(), ["rotation"] = rotation, ["flipH"] = flipX, ["flipV"] = flipY,
                ["geometry"] = properties?.Element(A + "prstGeom")?.Attribute("prst")?.Value ?? (shape.Name.LocalName == "cxnSp" ? "line" : "rect"), ["fill"] = fill, ["stroke"] = stroke, ["strokeWidth"] = N(line, "w", 12700) / 9525, ["geometryUnits"] = "inches" };
            var geometry = chain.Select(s => s.Element(s.Name.Namespace + "spPr")?.Elements().FirstOrDefault(e => e.Name == A + "prstGeom" || e.Name == A + "custGeom")).FirstOrDefault(g => g is not null)
                ?? new XElement(A + "prstGeom", new XAttribute("prst", shape.Name.LocalName == "cxnSp" ? "line" : "rect"));
            item["geometry"] = geometry.Name.LocalName == "custGeom" ? "custom" : geometry.Attribute("prst")?.Value ?? "";
            item["strokeCap"] = line?.Attribute("cap")?.Value ?? "flat"; item["strokeJoin"] = line?.Element(A + "round") is not null ? "round" : line?.Element(A + "bevel") is not null ? "bevel" : "miter";
            if (identity?.Descendants(PresentationDocumentFormat.InkNamespace + "stroke").FirstOrDefault() is { } ink) { item["ink"] = true; item["inkTool"] = (string?)ink.Attribute("tool") ?? "pen"; }
            try { item["paths"] = DrawingMlGeometry.Read(geometry, Math.Max(.001, width * 96), Math.Max(.001, height * 96)); }
            catch (Exception error) when (error is NotSupportedException or InvalidDataException or ArgumentException)
            { item["paths"] = new JsonArray(); item["geometryUnavailable"] = true; warnings.Add($"Shape '{identity?.Attribute("name")?.Value ?? id}' could not be drawn: {error.Message} Its source geometry is preserved."); }
            if (properties?.Element(A + "gradFill") is { } gradient) item["gradient"] = new JsonObject { ["angle"] = N(gradient.Element(A + "lin"), "ang") / 60000, ["radial"] = gradient.Element(A + "path") is not null, ["stops"] = new JsonArray(gradient.Element(A + "gsLst")?.Elements(A + "gs").Select(stop => (JsonNode)new JsonObject { ["position"] = N(stop, "pos") / 100000, ["color"] = NodeColor(stop.Elements().FirstOrDefault(), "#000000", colors) }).ToArray() ?? []) };
            if (shape.Element(shape.Name.Namespace + "txBody") is { } body)
            {
                var type = ph?.Attribute("type")?.Value ?? "obj"; var textDefaults = ph is null ? defaults : master?.Root?.Element(P + "txStyles")?.Element(P + (type is "title" or "ctrTitle" ? "titleStyle" : type is "body" or "obj" ? "bodyStyle" : "otherStyle"));
                var paragraphs = Paragraphs(body, chain, textDefaults, style?.Element(A + "fontRef")); item["paragraphs"] = paragraphs; item["text"] = string.Join('\n', paragraphs.Select(p => p!["text"]!.ToString())); item["kind"] = "text";
                var bodyStyle = Merge(chain.Reverse().Select(s => s.Element(P + "txBody")?.Element(A + "bodyPr")), A + "bodyPr");
                item["textAnchor"] = bodyStyle.Attribute("anchor")?.Value ?? "t"; item["textRotation"] = N(bodyStyle, "rot") / 60000; item["wrap"] = bodyStyle.Attribute("wrap")?.Value != "none";
                item["insetLeft"] = Inches(bodyStyle, "lIns", .1) * 96; item["insetRight"] = Inches(bodyStyle, "rIns", .1) * 96; item["insetTop"] = Inches(bodyStyle, "tIns", .05) * 96; item["insetBottom"] = Inches(bodyStyle, "bIns", .05) * 96;
                item["fontScale"] = N(bodyStyle.Element(A + "normAutofit"), "fontScale", 100000) / 100000;
                if (bodyStyle.Attribute("vert")?.Value is { } orientation && orientation != "horz") { item["verticalText"] = orientation; warnings.Add("Vertical text uses a rotated native text layout; source character orientation is preserved."); }
            }
            if (shape.Name.LocalName == "pic")
            {
                var image = shape.Descendants(A + "blip").FirstOrDefault(); if (image?.Attribute(R + "embed") is { } imageId) item["imagePart"] = package.RelatedPart(owner, imageId.Value);
                var crop = shape.Descendants(A + "srcRect").FirstOrDefault(); if (crop is not null) item["crop"] = new JsonObject { ["left"] = N(crop, "l") / 100000, ["top"] = N(crop, "t") / 100000, ["right"] = N(crop, "r") / 100000, ["bottom"] = N(crop, "b") / 100000 };
                var media = shape.Descendants().FirstOrDefault(e => e.Name.LocalName == "media" && e.Attribute(R + "embed") is not null) ?? shape.Descendants().FirstOrDefault(e => e.Name.LocalName is "videoFile" or "audioFile" or "wavAudioFile");
                if (media is not null)
                {
                    var rid = media.Attribute(R + "embed")?.Value ?? media.Attribute(R + "link")?.Value; var relation = package.OptionalXml(ArchivePackage.RelationshipsPart(owner))?.Root?.Elements().FirstOrDefault(r => r.Attribute("Id")?.Value == rid);
                    item["kind"] = "media"; item["mediaKind"] = shape.Descendants(A + "audioFile").Any() || shape.Descendants(A + "wavAudioFile").Any() ? "audio" : "video";
                    if (relation?.Attribute("TargetMode")?.Value == "External") { item["mediaBlocked"] = true; warnings.Add("Linked external media is preserved but is never downloaded or played automatically."); }
                    else if (rid is not null) { item["mediaPart"] = package.RelatedPart(owner, rid); item["mediaBytes"] = package.Bytes(item["mediaPart"]!.ToString()).Length; }
                }
            }
            if (shape.Descendants(A + "tbl").FirstOrDefault() is { } table)
                ReadTable(package, package.MainPart(), table, item, defaults, theme, colors, (body, tableDefaults, fontReference) => Paragraphs(body, [], tableDefaults, fontReference), warnings);
            if (shape.Descendants().FirstOrDefault(e => e.Name.LocalName == "chart" && e.Attribute(R + "id") is not null)?.Attribute(R + "id") is { } chartId)
            {
                ReadChart(package.Xml(package.RelatedPart(owner, chartId.Value)), item, colors);
                if (item["chart"]?["previewWarning"]?.ToString() is { Length: > 0 } warning) warnings.Add(warning);
            }
            if (shape.Descendants(D + "relIds").FirstOrDefault() is { } diagram)
            {
                var dataId = diagram.Attribute(R + "dm")?.Value; var dataPart = dataId is null ? null : package.RelatedPart(owner, dataId); var data = dataPart is null ? null : package.Xml(dataPart);
                var drawingId = data?.Descendants().FirstOrDefault(e => e.Name.LocalName == "dataModelExt")?.Attribute("relId")?.Value;
                var drawingPart = dataPart is null ? null : drawingId is not null ? package.RelatedPart(dataPart, drawingId) : Related(package, dataPart, "diagramDrawing");
                if (drawingPart is not null && package.OptionalXml(drawingPart) is { } drawing)
                {
                    var tree = drawing.Descendants().FirstOrDefault(e => e.Name.LocalName == "spTree"); var children = tree?.Elements().Where(e => e.Name.LocalName is "sp" or "pic" or "grpSp" or "cxnSp").ToArray() ?? [];
                    var bounds = children.Select(e => e.Descendants(A + "xfrm").FirstOrDefault()).Where(e => e is not null).ToArray(); var contentWidth = bounds.Select(t => Inches(t?.Element(A + "off"), "x") + Inches(t?.Element(A + "ext"), "cx")).DefaultIfEmpty(width).Max(); var contentHeight = bounds.Select(t => Inches(t?.Element(A + "off"), "y") + Inches(t?.Element(A + "ext"), "cy")).DefaultIfEmpty(height).Max();
                    var diagramMatrix = combined.Then(Matrix.Translate(x, y)).Then(Matrix.Scale(contentWidth > width * 1.2 ? width / contentWidth : 1, contentHeight > height * 1.2 ? height / contentHeight : 1));
                    foreach (var child in children) Read(child, drawingPart, true, diagramMatrix, [.. ancestors, id], depth + 1);
                    if (children.Length > 0) return;
                }
                var texts = data?.Descendants(D + "pt").Where(p => p.Attribute("type")?.Value is null or "node").Select(p => string.Join('\n', p.Descendants(A + "t").Select(t => t.Value))).Where(t => t.Length > 0).ToArray() ?? [];
                item["kind"] = "text"; item["text"] = string.Join('\n', texts.Select(t => "• " + t)); item["paragraphs"] = new JsonArray(); item["diagramFallback"] = true; item["editable"] = false; item["fill"] = "#EEF3F9";
                warnings.Add("A SmartArt diagram has no cached drawing. Its node text is shown as a semantic fallback; the complete diagram parts remain unchanged.");
            }
            shapes.Add(item);
        }
        void Layer(XDocument? xml, string? owner, bool inherited) { foreach (var shape in xml?.Root?.Element(P + "cSld")?.Element(P + "spTree")?.Elements() ?? []) Read(shape, owner ?? part, inherited, Matrix.Identity, [], 0); }
        if (slide.Root?.Attribute("showMasterSp")?.Value is not ("0" or "false")) { if (layout?.Root?.Attribute("showMasterSp")?.Value is not ("0" or "false")) Layer(master, masterPart, true); Layer(layout, layoutPart, true); }
        Layer(slide, part, false);
        var background = new[] { slide, layout, master }.Select(s => s?.Root?.Element(P + "cSld")?.Element(P + "bg")?.Element(P + "bgPr")).FirstOrDefault(p => p is not null);
        var notesPart = Related(package, part, "notesSlide"); var notes = notesPart is null ? "" : string.Join('\n', package.Xml(notesPart).Descendants(P + "sp").Where(s => s.Descendants(P + "ph").Any(p => p.Attribute("type")?.Value == "body")).SelectMany(s => s.Descendants(A + "p")).Select(p => XmlText.ParagraphText(p, A)));
        var playback = PresentationPlayback.Read(slide); foreach (var warning in (playback["warnings"] as JsonArray) ?? []) warnings.Add(warning!.ToString());
        var mediaNodes = (playback["media"] as JsonArray)?.OfType<JsonObject>().ToArray() ?? [];
        var slideSize = presentation.Root?.Element(P + "sldSz"); var slideWidth = N(slideSize, "cx", 12192000) / 914400; var slideHeight = N(slideSize, "cy", 6858000) / 914400;
        var propertiesPart = Related(package, package.MainPart(), "presProps"); var show = propertiesPart is null ? null : package.Xml(propertiesPart).Root?.Element(P + "showPr");
        playback["showNarration"] = show?.Attribute("showNarration")?.Value is not ("0" or "false"); playback["useTimings"] = show?.Attribute("useTimings")?.Value is not ("0" or "false");
        foreach (var shape in shapes.OfType<JsonObject>().Where(s => s["inherited"]?.ToString() != "true"))
        {
            var target = shape["sourceId"]?.ToString() ?? shape["id"]?.ToString(); var media = mediaNodes.FirstOrDefault(m => m["targetId"]?.ToString() == target);
            if (media is not null) { shape["narration"] = media["narration"]?.DeepClone(); shape["mediaHidden"] = media["hidden"]?.DeepClone(); shape["mediaVolume"] = media["volume"]?.DeepClone(); shape["mediaDurationMs"] = media["durationMs"]?.DeepClone(); }
            foreach (var effect in ((playback["effects"] as JsonArray)?.OfType<JsonObject>() ?? []).Where(e => e["targetId"]?.ToString() == target))
            {
                if (effect["kind"]?.ToString() == "color" && effect["fromColor"] is null) effect["fromColor"] = shape["fill"]?.DeepClone();
                if (effect["kind"]?.ToString() is "x" or "y")
                {
                    var horizontal = effect["kind"]!.ToString() == "x"; var center = (double.Parse(shape[horizontal ? "x" : "y"]!.ToString(), CultureInfo.InvariantCulture) + double.Parse(shape[horizontal ? "width" : "height"]!.ToString(), CultureInfo.InvariantCulture) / 2) / (horizontal ? slideWidth : slideHeight);
                    effect["from"] = double.Parse(effect["from"]!.ToString(), CultureInfo.InvariantCulture) - center; effect["to"] = double.Parse(effect["to"]!.ToString(), CultureInfo.InvariantCulture) - center;
                }
            }
        }
        return new() { ["shapes"] = shapes, ["groups"] = groups, ["background"] = FillColor(background, colors["bg1"], colors), ["notes"] = notes, ["transition"] = playback["transition"]?["type"]?.ToString() ?? "none", ["playback"] = playback, ["pictureCount"] = shapes.Count(s => s?["kind"]?.ToString() == "image"), ["layoutPart"] = layoutPart, ["masterPart"] = masterPart, ["renderWarnings"] = new JsonArray(warnings.Distinct().Take(100).Select(s => (JsonNode?)JsonValue.Create(s)).ToArray()) };
    }
    private static bool SameType(string a, string b) => a == b || a is "title" or "ctrTitle" && b is "title" or "ctrTitle" || a is "body" or "obj" && b is "body" or "obj";
    private static XElement Merge(IEnumerable<XElement?> sources, XName name)
    {
        var result = new XElement(name);
        foreach (var source in sources.OfType<XElement>()) { foreach (var attribute in source.Attributes()) result.SetAttributeValue(attribute.Name, attribute.Value); foreach (var child in source.Elements()) { if (child.Name.LocalName is "noFill" or "solidFill" or "gradFill" or "blipFill" or "pattFill" or "grpFill") result.Elements().Where(e => e.Name.LocalName is "noFill" or "solidFill" or "gradFill" or "blipFill" or "pattFill" or "grpFill").Remove(); else if (child.Name.LocalName is "prstGeom" or "custGeom") result.Elements().Where(e => e.Name.LocalName is "prstGeom" or "custGeom").Remove(); else result.Elements(child.Name).Remove(); result.Add(new XElement(child)); } }
        return result;
    }
    private static string? Related(ArchivePackage package, string owner, string suffix) { var relation = package.OptionalXml(ArchivePackage.RelationshipsPart(owner))?.Root?.Elements().FirstOrDefault(r => r.Attribute("Type")?.Value.EndsWith("/" + suffix, StringComparison.Ordinal) == true && r.Attribute("TargetMode")?.Value != "External"); return relation is null ? null : package.RelatedPart(owner, relation.Attribute("Id")!.Value); }
    private static bool True(XAttribute? value) => value?.Value is "1" or "true";
    private static double N(XElement? element, string attribute, double fallback = 0) => double.TryParse(element?.Attribute(attribute)?.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) && double.IsFinite(value) ? value : fallback;
    private static double Inches(XElement? element, string attribute, double fallback = 0) => N(element, attribute, fallback * 914400) / 914400;
    private static string FillColor(XElement? parent, string fallback, Dictionary<string, string> colors) => parent?.Element(A + "noFill") is not null ? "transparent" : NodeColor(parent?.Element(A + "solidFill")?.Elements().FirstOrDefault(), fallback, colors);
    private static string NodeColor(XElement? color, string fallback, Dictionary<string, string> colors)
    {
        if (color is null) return fallback; var text = color.Name.LocalName == "schemeClr" ? colors.GetValueOrDefault(color.Attribute("val")?.Value ?? "", fallback) : color.Name.LocalName is "sysClr" or "srgbClr" ? "#" + (color.Attribute("lastClr")?.Value ?? color.Attribute("val")?.Value) : fallback;
        if (!uint.TryParse(text.TrimStart('#'), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var rgb)) return text;
        var r = (double)((rgb >> 16) & 255); var g = (double)((rgb >> 8) & 255); var b = (double)(rgb & 255); var alpha = 255d;
        foreach (var transform in color.Elements()) { var amount = N(transform, "val") / 100000; switch (transform.Name.LocalName) { case "tint": r = r * amount + 255 * (1 - amount); g = g * amount + 255 * (1 - amount); b = b * amount + 255 * (1 - amount); break; case "shade": case "lumMod": r *= amount; g *= amount; b *= amount; break; case "lumOff": r += 255 * amount; g += 255 * amount; b += 255 * amount; break; case "alpha": alpha = 255 * amount; break; } }
        string Byte(double n) => ((int)Math.Clamp(Math.Round(n), 0, 255)).ToString("X2", CultureInfo.InvariantCulture); return "#" + (alpha < 255 ? Byte(alpha) : "") + Byte(r) + Byte(g) + Byte(b);
    }
    private static void ReadChart(XDocument chart, JsonObject item, Dictionary<string, string> colors)
    {
        var model = OfficeChartReader.Read(chart, colors);
        item["kind"] = "chart"; item["chart"] = model;
        item["chartType"] = model["type"]?.DeepClone(); item["chartTitle"] = model["title"]?.DeepClone();
        item["series"] = model["series"]?.DeepClone();
    }
}
