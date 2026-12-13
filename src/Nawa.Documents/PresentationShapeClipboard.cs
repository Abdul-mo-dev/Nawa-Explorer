using System.Text;
using System.Text.Json.Nodes;
using System.Xml;
using System.Xml.Linq;

namespace Nawa.Documents;

/// <summary>Portable selected-shape clipboard. Only selected XML and its relationship closure are copied.</summary>
public static class PresentationShapeClipboard
{
    private static readonly XNamespace P = "http://schemas.openxmlformats.org/presentationml/2006/main";
    private static readonly XNamespace A = "http://schemas.openxmlformats.org/drawingml/2006/main";
    private static readonly XNamespace R = ArchivePackage.RelationshipIds;
    private static readonly XNamespace MC = "http://schemas.openxmlformats.org/markup-compatibility/2006";

    /// <summary>Captures selected top-level objects including pictures/charts and their embedded parts.</summary>
    public static string Copy(byte[] bytes, string slideId, IReadOnlyCollection<string> shapeIds)
    {
        if (shapeIds.Count is < 1 or > 1000) throw new ArgumentException("Select 1–1,000 objects.");
        var package = new ArchivePackage(bytes); var main = package.MainPart(); var presentation = package.Xml(main);
        var slide = presentation.Descendants(P + "sldId").Single(s => s.Attribute("id")?.Value == slideId);
        var part = package.RelatedPart(main, slide.Attribute(R + "id")!.Value); var xml = package.Xml(part);
        var selected = xml.Root!.Element(P + "cSld")!.Element(P + "spTree")!.Elements().Where(s => shapeIds.Contains(Id(s))).ToArray();
        if (selected.Length != shapeIds.Count) throw new ArgumentException("Choose existing top-level objects.");
        var types = package.Xml("[Content_Types].xml"); var parts = new JsonArray(); var visited = new HashSet<string>(StringComparer.Ordinal); long total = 0;
        string ContentType(string name) => types.Root!.Elements().FirstOrDefault(e => e.Name.LocalName == "Override" && e.Attribute("PartName")?.Value == "/" + name)?.Attribute("ContentType")?.Value
            ?? types.Root!.Elements().FirstOrDefault(e => e.Name.LocalName == "Default" && string.Equals(e.Attribute("Extension")?.Value, Path.GetExtension(name).TrimStart('.'), StringComparison.OrdinalIgnoreCase))?.Attribute("ContentType")?.Value
            ?? "application/octet-stream";
        JsonArray Relations(string owner, HashSet<string>? filter = null)
        {
            var result = new JsonArray();
            foreach (var relation in package.OptionalXml(ArchivePackage.RelationshipsPart(owner))?.Root?.Elements() ?? [])
            {
                var id = relation.Attribute("Id")?.Value ?? ""; if (filter is not null && !filter.Contains(id)) continue;
                var target = relation.Attribute("Target")?.Value ?? ""; var external = relation.Attribute("TargetMode")?.Value == "External";
                var name = external ? target : ArchivePackage.ResolvePart(owner, target);
                result.Add(new JsonObject { ["id"] = id, ["type"] = relation.Attribute("Type")?.Value ?? "", ["target"] = name, ["external"] = external });
                if (!external && visited.Add(name))
                {
                    if (visited.Count > 2000) throw new ArgumentException("The selected object relationship graph is too large.");
                    var data = package.Bytes(name); total += data.Length; if (total > 48 * 1024 * 1024) throw new ArgumentException("The selected objects exceed the 48 MB clipboard limit.");
                    var record = new JsonObject { ["name"] = name, ["type"] = ContentType(name), ["base64"] = Convert.ToBase64String(data) }; parts.Add(record); record["relationships"] = Relations(name);
                }
            }
            return result;
        }
        var ids = selected.SelectMany(s => s.DescendantsAndSelf().Attributes()).Where(a => a.Name.Namespace == R).Select(a => a.Value).ToHashSet(StringComparer.Ordinal);
        return new JsonObject { ["version"] = 1, ["shapes"] = new JsonArray(selected.Select(s => (JsonNode?)JsonValue.Create(s.ToString(SaveOptions.DisableFormatting))).ToArray()), ["relationships"] = Relations(part, ids), ["parts"] = parts }.ToJsonString();
    }
    internal static void Paste(ArchivePackage package, string slidePart, XElement tree, string payload)
    {
        if (payload.Length > 96 * 1024 * 1024) throw new ArgumentException("The object clipboard is too large.");
        var data = JsonNode.Parse(payload, documentOptions: new() { MaxDepth = 64 }) as JsonObject ?? throw new ArgumentException("The object clipboard is invalid.");
        if (data.Int("version") != 1 || data["shapes"] is not JsonArray objects || objects.Count is < 1 or > 1000 || data["parts"] is not JsonArray parts || parts.Count > 2000) throw new ArgumentException("Unsupported object clipboard version.");
        var token = Guid.NewGuid().ToString("N"); var names = new Dictionary<string, string>(StringComparer.Ordinal); long total = 0;
        foreach (var part in parts.Objects())
        {
            var name = part.Required("name", 4096); var suffix = Path.GetExtension(name); if (suffix.Length > 24 || suffix.Any(c => c is '/' or '\\' || char.IsControl(c))) throw new ArgumentException("Invalid clipboard part extension.");
            // Keep embedded media under the directory accepted by the native media/model
            // readers. Other relationship parts (charts, workbooks, etc.) retain their
            // independent package location and are addressed through rewritten relations.
            var destination = name.StartsWith("ppt/media/", StringComparison.Ordinal)
                ? "ppt/media/nawa-clipboard-" + token + "-" + names.Count + suffix
                : "ppt/nawaClipboard/" + token + "/" + names.Count + suffix;
            if (!names.TryAdd(name, destination)) throw new ArgumentException("Duplicate clipboard part.");
        }
        JsonArray Relationships(JsonObject owner) => owner["relationships"] as JsonArray ?? [];
        void CopyRelations(string owner, JsonArray relationships, bool newIds, Dictionary<string, string>? ids = null)
        {
            foreach (var relation in relationships.Objects())
            {
                var oldId = relation.Required("id", 256); var id = newIds ? "rNawaClipboard" + Guid.NewGuid().ToString("N") : oldId;
                var type = relation.Required("type", 4096); var target = relation.Required("target", 16384); var external = relation.Flag("external");
                if (!Uri.TryCreate(type, UriKind.Absolute, out _)) throw new ArgumentException("Invalid clipboard relationship type.");
                if (!external && !names.ContainsKey(target)) throw new ArgumentException("An embedded clipboard part is missing.");
                package.AddRelationship(owner, id, type, external ? target : "/" + names[target]);
                if (external)
                {
                    var relationPart = ArchivePackage.RelationshipsPart(owner); var relations = package.Xml(relationPart);
                    relations.Root!.Elements().Single(r => r.Attribute("Id")?.Value == id).SetAttributeValue("TargetMode", "External"); package.SetXml(relationPart, relations);
                }
                ids?.Add(oldId, id);
            }
        }
        foreach (var part in parts.Objects())
        {
            var bytes = Convert.FromBase64String(part.Required("base64", 72 * 1024 * 1024)); total += bytes.Length;
            if (total > 48 * 1024 * 1024) throw new ArgumentException("The selected objects exceed the 48 MB clipboard limit.");
            var name = names[part.Text("name")]; package.SetBytes(name, bytes); package.AddContentType(name, part.Required("type", 1024)); CopyRelations(name, Relationships(part), false);
        }
        var relationshipIds = new Dictionary<string, string>(StringComparer.Ordinal); CopyRelations(slidePart, Relationships(data), true, relationshipIds);
        var shapeIds = new Dictionary<string, string>(StringComparer.Ordinal); var nextId = tree.Descendants(P + "cNvPr").Select(s => uint.TryParse(s.Attribute("id")?.Value, out var n) ? n : 0).DefaultIfEmpty(1U).Max() + 1;
        var shapes = new List<XElement>();
        foreach (var item in objects)
        {
            var text = item?.GetValue<string>() ?? ""; if (text.Length > 16 * 1024 * 1024) throw new ArgumentException("The object XML is too large.");
            using var input = new StringReader(text); using var reader = XmlReader.Create(input, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = 16 * 1024 * 1024 });
            var shape = XElement.Load(reader, LoadOptions.PreserveWhitespace);
            if ((shape.Name.Namespace != P || shape.Name.LocalName is not ("sp" or "pic" or "grpSp" or "graphicFrame" or "cxnSp")) && (shape.Name != MC + "AlternateContent" || shape.Element(MC + "Fallback")?.Elements().FirstOrDefault()?.Name.Namespace != P)) throw new ArgumentException("Unsupported clipboard object.");
            if (shape.Descendants().Count() > 100000 || shape.Descendants().Any(e => e.Ancestors().Take(65).Count() > 64)) throw new ArgumentException("The object XML is too deeply nested.");
            foreach (var identity in shape.Descendants(P + "cNvPr")) { var old = identity.Attribute("id")?.Value ?? ""; if (!shapeIds.TryGetValue(old, out var id)) shapeIds[old] = id = (nextId++).ToString(System.Globalization.CultureInfo.InvariantCulture); identity.SetAttributeValue("id", id); }
            foreach (var attribute in shape.DescendantsAndSelf().Attributes().Where(a => a.Name.Namespace == R).ToArray())
            { if (!relationshipIds.TryGetValue(attribute.Value, out var replacement)) throw new ArgumentException("An object clipboard relationship is missing."); attribute.Value = replacement; }
            PresentationDocumentFormat.OffsetClipboardObject(shape, .25);
            shapes.Add(shape);
        }
        foreach (var connector in shapes.SelectMany(s => s.Descendants()).Where(e => e.Name == A + "stCxn" || e.Name == A + "endCxn"))
            if (shapeIds.TryGetValue(connector.Attribute("id")?.Value ?? "", out var id)) connector.SetAttributeValue("id", id); else connector.Remove();
        PresentationDocumentFormat.AppendSlideObjects(tree, shapes);
    }
    private static string Id(XElement shape) => (shape.Name == MC + "AlternateContent" ? shape.Element(MC + "Fallback")?.Elements().FirstOrDefault() : shape)?.Elements().FirstOrDefault(e => e.Name.LocalName.StartsWith("nv", StringComparison.Ordinal))?.Element(P + "cNvPr")?.Attribute("id")?.Value ?? "";
}
