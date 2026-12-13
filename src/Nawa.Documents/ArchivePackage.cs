using System.IO.Compression;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace Nawa.Documents;

/// <summary>Copies every unedited OPC part byte-for-byte; only selected XML parts are serialized.</summary>
internal sealed class ArchivePackage
{
    internal static readonly XNamespace Relationships = "http://schemas.openxmlformats.org/package/2006/relationships";
    internal static readonly XNamespace ContentTypes = "http://schemas.openxmlformats.org/package/2006/content-types";
    internal static readonly XNamespace RelationshipIds = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
    private readonly Dictionary<string, byte[]> entries = new(StringComparer.Ordinal);
    private readonly Dictionary<string, DateTimeOffset> timestamps = new(StringComparer.Ordinal);
    internal IEnumerable<string> Names => entries.Keys;
    internal bool Signed => entries.Keys.Any(x => x.StartsWith("_xmlsignatures/", StringComparison.OrdinalIgnoreCase));
    internal ArchivePackage(byte[] bytes)
    {
        using var source = new MemoryStream(bytes, false);
        using var zip = new ZipArchive(source, ZipArchiveMode.Read);
        if (zip.Entries.Count > 20_000) throw new InvalidDataException("The Office archive contains too many parts.");
        long total = 0, streamedTotal = 0; var buffer = new byte[65536];
        foreach (var entry in zip.Entries)
        {
            if (entry.FullName.EndsWith('/')) continue;
            if (entry.FullName.Contains('\\') || entry.FullName.StartsWith('/') || entry.FullName.Split('/').Contains("..")) throw new InvalidDataException("The Office archive contains an invalid part path.");
            if (entry.Length > 64 * 1024 * 1024 || (total += entry.Length) > 256 * 1024 * 1024) throw new InvalidDataException("The Office archive exceeds the expanded document size limit.");
            using var stream = entry.Open(); using var memory = new MemoryStream((int)entry.Length); long streamed = 0; var checksum = uint.MaxValue; int read;
            while ((read = stream.Read(buffer)) > 0)
            {
                streamed += read; streamedTotal += read;
                if (streamed > entry.Length || streamed > 64 * 1024 * 1024 || streamedTotal > 256 * 1024 * 1024) throw new InvalidDataException("The Office archive entry exceeds its declared length or expanded document size limit.");
                checksum = ZipEntryIntegrity.Update(checksum,buffer.AsSpan(0,read));
                memory.Write(buffer,0,read);
            }
            if (streamed != entry.Length) throw new InvalidDataException("The Office archive entry does not match its declared length.");
            if (~checksum != entry.Crc32) throw new InvalidDataException("The Office archive entry CRC-32 checksum does not match its declared content.");
            if (!entries.TryAdd(entry.FullName, memory.ToArray())) throw new InvalidDataException("The Office archive contains duplicate part names.");
            timestamps[entry.FullName] = entry.LastWriteTime;
        }
        if (!entries.ContainsKey("[Content_Types].xml") || !entries.ContainsKey("_rels/.rels")) throw new InvalidDataException("This file is not an Office Open XML package.");
    }
    internal bool Contains(string path) => entries.ContainsKey(path);
    internal byte[] Bytes(string path) => entries.TryGetValue(path, out var value) ? value : throw new InvalidDataException($"The Office package is missing {path}.");
    internal void SetBytes(string path, byte[] bytes) => entries[path] = (byte[])bytes.Clone();
    internal XDocument Xml(string path)
    {
        using var stream = new MemoryStream(Bytes(path), false);
        using var reader = XmlReader.Create(stream, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = 32 * 1024 * 1024 });
        return XDocument.Load(reader, LoadOptions.PreserveWhitespace);
    }
    internal XDocument? OptionalXml(string path) => Contains(path) ? Xml(path) : null;
    internal void SetXml(string path, XDocument xml)
    {
        using var output = new MemoryStream();
        using (var writer = XmlWriter.Create(output, new XmlWriterSettings { Encoding = new UTF8Encoding(false), Indent = false, OmitXmlDeclaration = false })) xml.Save(writer);
        entries[path] = output.ToArray();
    }
    internal void Remove(string path) => entries.Remove(path);
    internal void RequireEditable()
    {
        if (Signed) throw new DocumentOperationException("SIGNED_DOCUMENT", "This package has digital signatures. Editing would invalidate them, so this engine keeps it read-only.");
    }
    internal string MainPart()
    {
        var relationship = Xml("_rels/.rels").Root?.Elements(Relationships + "Relationship").FirstOrDefault(x => ((string?)x.Attribute("Type"))?.EndsWith("/officeDocument", StringComparison.Ordinal) == true)
            ?? throw new InvalidDataException("The package has no main Office document relationship.");
        if ((string?)relationship.Attribute("TargetMode") == "External") throw new InvalidDataException("The main Office part cannot be external.");
        return ResolvePart("", (string?)relationship.Attribute("Target") ?? "");
    }
    internal static string RelationshipsPart(string owner)
    {
        var slash = owner.LastIndexOf('/'); return (slash >= 0 ? owner[..(slash + 1)] : "") + "_rels/" + owner[(slash + 1)..] + ".rels";
    }
    internal string RelatedPart(string owner, string relationshipId)
    {
        var relationship = Xml(RelationshipsPart(owner)).Root?.Elements(Relationships + "Relationship").FirstOrDefault(x => (string?)x.Attribute("Id") == relationshipId)
            ?? throw new InvalidDataException("A document part relationship is missing.");
        if ((string?)relationship.Attribute("TargetMode") == "External") throw new DocumentOperationException("EXTERNAL_PART", "External document parts are not loaded by the native editor.");
        return ResolvePart(owner, (string?)relationship.Attribute("Target") ?? "");
    }
    internal static string ResolvePart(string owner, string target)
    {
        if (string.IsNullOrWhiteSpace(target) || target.Contains('\\') || target.Contains(':')) throw new InvalidDataException("Invalid Office relationship target.");
        var slash = owner.LastIndexOf('/'); var parent = slash < 0 ? "" : owner[..(slash + 1)];
        var path = new List<string>();
        foreach (var piece in (target.StartsWith('/') ? target[1..] : parent + target).Split('/'))
        {
            var decoded = Uri.UnescapeDataString(piece);
            if (decoded is "" or ".") continue;
            if (decoded == "..") { if (path.Count == 0) throw new InvalidDataException("An Office relationship escapes its package."); path.RemoveAt(path.Count - 1); }
            else { if (decoded.Contains('/') || decoded.Contains('\\')) throw new InvalidDataException("Invalid encoded Office path."); path.Add(decoded); }
        }
        return string.Join('/', path);
    }
    internal void AddRelationship(string owner, string id, string type, string target)
    {
        var path = RelationshipsPart(owner); var xml = OptionalXml(path) ?? new XDocument(new XElement(Relationships + "Relationships"));
        if (xml.Root!.Elements().Any(x => (string?)x.Attribute("Id") == id)) throw new InvalidDataException("Duplicate relationship ID.");
        xml.Root.Add(new XElement(Relationships + "Relationship", new XAttribute("Id", id), new XAttribute("Type", type), new XAttribute("Target", target)));
        SetXml(path, xml);
    }
    internal void AddContentType(string path, string type)
    {
        var xml = Xml("[Content_Types].xml"); var name = "/" + path;
        if (!xml.Root!.Elements(ContentTypes + "Override").Any(x => (string?)x.Attribute("PartName") == name)) xml.Root.Add(new XElement(ContentTypes + "Override", new XAttribute("PartName", name), new XAttribute("ContentType", type)));
        SetXml("[Content_Types].xml", xml);
    }
    internal byte[] Build()
    {
        using var output = new MemoryStream();
        using (var zip = new ZipArchive(output, ZipArchiveMode.Create, true)) foreach (var (name, bytes) in entries)
        {
            var entry = zip.CreateEntry(name, CompressionLevel.Optimal);
            if (timestamps.TryGetValue(name, out var timestamp)) entry.LastWriteTime = timestamp;
            using var part = entry.Open(); part.Write(bytes);
        }
        return output.ToArray();
    }
}

internal static class XmlText
{
    private static IEnumerable<XElement> Leaves(XElement container, XNamespace ns) => container.Descendants().Where(x => (x.Name == ns + "t" || x.Name == ns + "tab" || x.Name == ns + "br") && (container.Name != ns + "p" || x.Ancestors(ns + "p").FirstOrDefault() == container));
    private static string LeafText(XElement leaf) => leaf.Name.LocalName switch { "tab" => "\t", "br" => "\n", _ => leaf.Value };
    internal static string ParagraphText(XElement paragraph, XNamespace ns) => string.Concat(Leaves(paragraph, ns).Select(LeafText));
    internal static int ReplaceInRuns(XElement paragraph, XNamespace ns, string find, string replacement, bool matchCase)
    {
        if (find.Length == 0) throw new ArgumentException("find must not be empty.");
        // Replacement never crosses a paragraph boundary or a tab/line break.
        if (find.IndexOfAny(['\t', '\n', '\r']) >= 0) throw new ArgumentException("Paragraph replacement does not span tabs or line breaks.");
        if (replacement.IndexOfAny(['\t', '\n', '\r']) >= 0) throw new ArgumentException("Use set_paragraph_text or set_slide_text to insert line breaks; replace_text preserves existing paragraph boundaries.");
        var nodes = Leaves(paragraph, ns).ToList(); var combined = string.Concat(nodes.Select(LeafText));
        var hits = new List<int>(); var comparison = matchCase ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
        for (var position = 0; position <= combined.Length - find.Length;)
        {
            var index = combined.IndexOf(find, position, comparison); if (index < 0) break;
            hits.Add(index); position = index + find.Length;
        }
        foreach (var index in hits.AsEnumerable().Reverse())
        {
            var offset = 0; var end = index + find.Length; var inserted = false;
            foreach (var node in nodes)
            {
                var original = LeafText(node); var start = offset; offset += original.Length;
                if (offset <= index || start >= end) continue;
                if (node.Name != ns + "t") continue;
                var left = Math.Max(0, index - start); var right = Math.Min(original.Length, end - start);
                node.Value = original[..left] + (inserted ? "" : replacement) + original[right..]; node.SetAttributeValue(XNamespace.Xml + "space", "preserve"); inserted = true;
            }
        }
        return hits.Count;
    }
    internal static void SetParagraphText(XElement paragraph, XNamespace ns, string text)
    {
        var leaves = Leaves(paragraph, ns).ToList(); var texts = leaves.Where(x => x.Name == ns + "t").ToList();
        foreach (var node in texts.Skip(1)) node.Value = "";
        foreach (var lineBreak in leaves.Where(x => x.Name == ns + "br" || x.Name == ns + "tab")) lineBreak.Remove();
        XElement first;
        if (texts.Count > 0) first = texts[0];
        else { first = new XElement(ns + "t"); var run = new XElement(ns + "r", first); var end = paragraph.Element(ns + "endParaRPr"); if (end is null) paragraph.Add(run); else end.AddBeforeSelf(run); }
        var lines = text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n').Split('\n');
        first.Value = lines[0]; first.SetAttributeValue(XNamespace.Xml + "space", "preserve"); XNode cursor = first;
        foreach (var line in lines.Skip(1))
        {
            var lineBreak = new XElement(ns + "br"); var next = new XElement(ns + "t", new XAttribute(XNamespace.Xml + "space", "preserve"), line);
            cursor.AddAfterSelf(lineBreak); lineBreak.AddAfterSelf(next); cursor = next;
        }
    }
}
