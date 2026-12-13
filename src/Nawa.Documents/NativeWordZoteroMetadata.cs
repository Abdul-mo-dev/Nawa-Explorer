using System.Globalization;
using System.Runtime.CompilerServices;
using System.Xml.Linq;
using ProEdit.Documents;

namespace Nawa.Documents;

/// <summary>Persists Zotero's real custom properties through the native model and its undo snapshots.</summary>
internal static class NativeWordZoteroMetadata
{
    private const string RelationshipType = "http://schemas.openxmlformats.org/officeDocument/2006/relationships/custom-properties";
    private const string ContentType = "application/vnd.openxmlformats-officedocument.custom-properties+xml";
    private static readonly XNamespace Custom = "http://schemas.openxmlformats.org/officeDocument/2006/custom-properties";
    private static readonly XNamespace Vt = "http://schemas.openxmlformats.org/officeDocument/2006/docPropsVTypes";
    private sealed record Source(string Path, byte[] Bytes, XDocument Xml, Dictionary<string, string> Values);
    private static readonly ConditionalWeakTable<Document, Source> Originals = new();

    internal static void Load(Document document, ArchivePackage package)
    {
        var relations = package.Xml("_rels/.rels").Root!.Elements(ArchivePackage.Relationships + "Relationship").Where(item => (string?)item.Attribute("Type") == RelationshipType).ToArray();
        if (relations.Length == 0) return;
        if (relations.Length != 1) throw new InvalidDataException("The document has duplicate custom-property relationships.");
        var path = package.RelatedPart("", (string?)relations[0].Attribute("Id") ?? ""); var xml = package.Xml(path);
        if (xml.Root?.Name != Custom + "Properties") throw new InvalidDataException("The document custom-property part has an invalid root.");
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var property in xml.Root.Elements(Custom + "property"))
        {
            var name = (string?)property.Attribute("name") ?? throw new InvalidDataException("A custom property is missing its name.");
            var value = property.Elements().SingleOrDefault()?.Value ?? "";
            if (!values.TryAdd(name, value)) throw new InvalidDataException("The document has duplicate custom-property names.");
            document.Properties.SetCustomProperty(name, value);
        }
        Originals.Add(document, new(path, package.Bytes(path), xml, values));
    }

    internal static bool Save(Document document, ArchivePackage package)
    {
        Originals.TryGetValue(document, out var source); var values = document.Properties.CustomProperties;
        if (source is null && values.Count == 0) return false;
        var path = source?.Path ?? "docProps/custom.xml";
        // Keep unrelated typed/extended property XML intact. Native snapshots carry the current string values;
        // the original XML supplies the type and attributes for entries whose values did not change.
        if (source is not null && values.Count == source.Values.Count && values.All(pair => source.Values.TryGetValue(pair.Key, out var value) && value == pair.Value))
            package.SetBytes(path, source.Bytes);
        else
        {
            var xml = source is null ? new XDocument(new XElement(Custom + "Properties", new XAttribute(XNamespace.Xmlns + "vt", Vt.NamespaceName))) : new XDocument(source.Xml);
            var root = xml.Root!; var maximumId = 1;
            foreach (var property in root.Elements(Custom + "property").ToArray())
            {
                if (int.TryParse((string?)property.Attribute("pid"), NumberStyles.None, CultureInfo.InvariantCulture, out var pid)) maximumId = Math.Max(maximumId, pid);
                var name = (string?)property.Attribute("name") ?? "";
                if (!values.TryGetValue(name, out var value)) { property.Remove(); continue; }
                if (source!.Values.GetValueOrDefault(name) == value) continue;
                property.ReplaceNodes(new XElement(Vt + "lpwstr", value));
            }
            var existing = root.Elements(Custom + "property").Select(property => (string?)property.Attribute("name")).ToHashSet(StringComparer.Ordinal);
            foreach (var pair in values.Where(pair => !existing.Contains(pair.Key)))
                root.Add(new XElement(Custom + "property", new XAttribute("fmtid", "{D5CDD505-2E9C-101B-9397-08002B2CF9AE}"),
                    new XAttribute("pid", checked(++maximumId)), new XAttribute("name", pair.Key), new XElement(Vt + "lpwstr", pair.Value)));
            package.SetXml(path, xml);
        }
        var relationships = package.Xml("_rels/.rels");
        relationships.Root!.Elements(ArchivePackage.Relationships + "Relationship").Where(item => (string?)item.Attribute("Type") == RelationshipType).Remove();
        var id = "rNawaCustomProperties";
        while (relationships.Root.Elements().Any(item => (string?)item.Attribute("Id") == id)) id += "x";
        relationships.Root.Add(new XElement(ArchivePackage.Relationships + "Relationship", new XAttribute("Id", id), new XAttribute("Type", RelationshipType), new XAttribute("Target", "/" + path)));
        package.SetXml("_rels/.rels", relationships); package.AddContentType(path, ContentType); return true;
    }
}
