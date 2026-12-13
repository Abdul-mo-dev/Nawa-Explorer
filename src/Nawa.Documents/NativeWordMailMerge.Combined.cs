using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace Nawa.Documents;

public static partial class NativeWordMailMerge
{
    private static readonly XNamespace R = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
    private static readonly XNamespace Wp = "http://schemas.openxmlformats.org/drawingml/2006/wordprocessingDrawing";

    /// <summary>Combines actual DOCX stories and resources. Pictures, styles and opaque package parts remain byte-preserved.</summary>
    public static byte[] MergeCombined(byte[] template, WordRecipientTable recipients, CancellationToken cancellationToken = default)
    {
        ValidateOutputCount(recipients);
        var first = MergeOne(template, recipients.Records[0], cancellationToken); if (recipients.Records.Count == 1) return first;
        var target = new ArchivePackage(first); var document = target.Xml("word/document.xml"); var body = document.Root?.Element(W + "body") ?? throw new InvalidDataException("The merge template has no document body.");
        var finalSection = body.Element(W + "sectPr") is { } section ? new XElement(section) : new XElement(W + "sectPr"); body.Elements(W + "sectPr").Remove();
        var relationsPath = ArchivePackage.RelationshipsPart("word/document.xml"); var relations = target.Xml(relationsPath);
        var numbering = target.OptionalXml("word/numbering.xml");
        var nextNumId = numbering?.Descendants(W + "num").Select(element => (int?)element.Attribute(W + "numId") ?? 0).DefaultIfEmpty().Max() + 1 ?? 1;
        var nextBookmark = WordParts(target).SelectMany(path => target.Xml(path).Descendants(W + "bookmarkStart")).Select(element => (int?)element.Attribute(W + "id") ?? 0).DefaultIfEmpty().Max() + 1;
        var noteTargets = new Dictionary<string, XDocument>(StringComparer.Ordinal);
        foreach (var path in new[] { "word/footnotes.xml", "word/endnotes.xml", "word/comments.xml", "word/commentsExtended.xml", "word/commentsIds.xml", "word/commentsExtensible.xml" })
            if (target.OptionalXml(path) is { } notes) noteTargets[path] = notes;
        var nextNote = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var path in new[] { "word/footnotes.xml", "word/endnotes.xml", "word/comments.xml" }) if (noteTargets.TryGetValue(path, out var notes))
            nextNote[path] = notes.Root!.Elements().Select(element => (int?)element.Attribute(W + "id") ?? 0).DefaultIfEmpty().Max() + 1;
        uint nextParagraph = 0x40000000;
        var usedParagraphIds = new HashSet<string>(IdentityParts(target).SelectMany(path => target.Xml(path).Descendants().Attributes().Where(attribute => attribute.Name.LocalName is "paraId" or "durableId").Select(attribute => attribute.Value)), StringComparer.OrdinalIgnoreCase);
        long addedCharacters = document.ToString().Length;
        for (var index = 1; index < recipients.Records.Count; index++)
        {
            CancellationToken cancellation = cancellationToken;
            cancellation.ThrowIfCancellationRequested(); var source = new ArchivePackage(MergeOne(template, recipients.Records[index], cancellation));
            var sourceDocument = source.Xml("word/document.xml"); var sourceBody = sourceDocument.Root!.Element(W + "body")!;
            var numMap = new Dictionary<int, int>();
            if (numbering is not null && source.OptionalXml("word/numbering.xml") is { } sourceNumbering)
                foreach (var num in sourceNumbering.Root!.Elements(W + "num"))
                {
                    if ((int?)num.Attribute(W + "numId") is not { } oldId) continue; var clone = new XElement(num); var newId = checked(nextNumId++); numMap.Add(oldId, newId); clone.SetAttributeValue(W + "numId", newId); numbering.Root!.Add(clone);
                }
            var noteMaps = new Dictionary<string, Dictionary<int, int>>(StringComparer.Ordinal);
            foreach (var path in new[] { "word/footnotes.xml", "word/endnotes.xml", "word/comments.xml" }) if (source.OptionalXml(path) is { } sourceNotes && nextNote.TryGetValue(path, out var next))
            {
                var map = new Dictionary<int, int>();
                foreach (var note in sourceNotes.Root!.Elements()) if ((int?)note.Attribute(W + "id") is { } id && (path.EndsWith("comments.xml", StringComparison.Ordinal) || id > 0)) map.Add(id, checked(next++));
                noteMaps[path] = map; nextNote[path] = next;
            }
            var paragraphMap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase); var bookmarkNames = new Dictionary<string, string>(StringComparer.Ordinal);
            var bookmarkIds = new Dictionary<string, int>(StringComparer.Ordinal);
            string ParagraphId(string old)
            {
                if (paragraphMap.TryGetValue(old, out var value)) return value;
                do { value = checked(nextParagraph++).ToString("X8", CultureInfo.InvariantCulture); } while (!usedParagraphIds.Add(value));
                paragraphMap.Add(old, value); return value;
            }
            foreach (var path in IdentityParts(source))
                foreach (var attribute in source.Xml(path).Descendants().Attributes().Where(attribute => attribute.Name.LocalName is "paraId" or "durableId")) _ = ParagraphId(attribute.Value);
            foreach (var path in WordParts(source)) foreach (var bookmark in source.Xml(path).Descendants(W + "bookmarkStart"))
            {
                if ((string?)bookmark.Attribute(W + "id") is { } id && !bookmarkIds.ContainsKey(id)) bookmarkIds.Add(id, checked(nextBookmark++));
                if ((string?)bookmark.Attribute(W + "name") is { } name && !bookmarkNames.ContainsKey(name)) bookmarkNames.Add(name, MergeBookmarkName(name, index + 1));
            }
            void Remap(XElement root)
            {
                foreach (var element in root.DescendantsAndSelf())
                {
                    foreach (var attribute in element.Attributes().Where(attribute => attribute.Name.LocalName is "paraId" or "paraIdParent" or "durableId").ToArray())
                        if (paragraphMap.TryGetValue(attribute.Value, out var identity)) attribute.Value = identity;
                    if (element.Name == W + "numId" && (int?)element.Attribute(W + "val") is { } numId && numMap.TryGetValue(numId, out var newNum)) element.SetAttributeValue(W + "val", newNum);
                    foreach (var (path, elementNames) in new[] { ("word/footnotes.xml", new[] { "footnote", "footnoteReference" }), ("word/endnotes.xml", new[] { "endnote", "endnoteReference" }), ("word/comments.xml", new[] { "comment", "commentRangeStart", "commentRangeEnd", "commentReference" }) })
                        if (element.Name.Namespace == W && elementNames.Contains(element.Name.LocalName) && (int?)element.Attribute(W + "id") is { } id && noteMaps.TryGetValue(path, out var map) && map.TryGetValue(id, out var replacement)) element.SetAttributeValue(W + "id", replacement);
                    if ((element.Name == W + "bookmarkStart" || element.Name == W + "bookmarkEnd") && (string?)element.Attribute(W + "id") is { } bookmark && bookmarkIds.TryGetValue(bookmark, out var bookmarkId)) element.SetAttributeValue(W + "id", bookmarkId);
                    if (element.Name == W + "bookmarkStart" && (string?)element.Attribute(W + "name") is { } name && bookmarkNames.TryGetValue(name, out var renamed)) element.SetAttributeValue(W + "name", renamed);
                    if (element.Name == W + "hyperlink" && (string?)element.Attribute(W + "anchor") is { } anchor && bookmarkNames.TryGetValue(anchor, out var newAnchor)) element.SetAttributeValue(W + "anchor", newAnchor);
                }
                RemapBookmarkFields(root, bookmarkNames);
            }
            var headerMap = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var relationship in source.Xml(relationsPath).Root!.Elements(ArchivePackage.Relationships + "Relationship"))
            {
                var type = (string?)relationship.Attribute("Type") ?? "";
                if (!type.EndsWith("/header", StringComparison.Ordinal) && !type.EndsWith("/footer", StringComparison.Ordinal)) continue;
                if ((string?)relationship.Attribute("TargetMode") == "External") throw new InvalidDataException("An external header or footer cannot be merged.");
                var originalId = (string?)relationship.Attribute("Id") ?? throw new InvalidDataException("A header relationship has no ID.");
                var originalPath = source.RelatedPart("word/document.xml", originalId);
                var part = "word/" + (type.EndsWith("/header", StringComparison.Ordinal) ? "header" : "footer") + "NawaMerge" + index + "_" + headerMap.Count + ".xml";
                var newId = "nawaMerge" + index + "Header" + headerMap.Count;
                if (target.Contains(part) || relations.Root!.Elements().Any(element => (string?)element.Attribute("Id") == newId)) throw new InvalidDataException("A merge resource name conflicts with the template.");
                var header = source.Xml(originalPath); Remap(header.Root!); target.SetXml(part, header); addedCharacters += header.ToString().Length;
                var contentType = type.EndsWith("/header", StringComparison.Ordinal) ? "application/vnd.openxmlformats-officedocument.wordprocessingml.header+xml" : "application/vnd.openxmlformats-officedocument.wordprocessingml.footer+xml";
                target.AddContentType(part, contentType); headerMap.Add(originalId, newId);
                relations.Root!.Add(new XElement(relationship.Name, new XAttribute("Id", newId), new XAttribute("Type", type), new XAttribute("Target", part[5..])));
                if (source.OptionalXml(ArchivePackage.RelationshipsPart(originalPath)) is { } headerRelations)
                {
                    foreach (var link in headerRelations.Root!.Elements()) if ((string?)link.Attribute("TargetMode") != "External") link.SetAttributeValue("Target", "/" + ArchivePackage.ResolvePart(originalPath, (string?)link.Attribute("Target") ?? ""));
                    target.SetXml(ArchivePackage.RelationshipsPart(part), headerRelations);
                }
            }
            Remap(sourceBody);
            foreach (var reference in sourceBody.Descendants().Where(element => element.Name == W + "headerReference" || element.Name == W + "footerReference"))
                if ((string?)reference.Attribute(R + "id") is { } id && headerMap.TryGetValue(id, out var replacement)) reference.SetAttributeValue(R + "id", replacement);
            foreach (var (path, notes) in noteTargets)
            {
                var incoming = source.OptionalXml(path); if (incoming?.Root is null) continue;
                foreach (var entry in incoming.Root.Elements())
                {
                    if (noteMaps.TryGetValue(path, out var map) && (int?)entry.Attribute(W + "id") is { } id && !map.ContainsKey(id)) continue;
                    var copy = new XElement(entry); Remap(copy); notes.Root!.Add(copy); addedCharacters += copy.ToString().Length;
                }
            }
            var boundary = new XElement(finalSection); var breakType = boundary.Element(W + "type");
            if (breakType is null)
            {
                breakType = new XElement(W + "type"); var before = boundary.Elements().LastOrDefault(element => element.Name == W + "headerReference" || element.Name == W + "footerReference" || element.Name == W + "footnotePr" || element.Name == W + "endnotePr");
                if (before is null) boundary.AddFirst(breakType); else before.AddAfterSelf(breakType);
            }
            breakType.SetAttributeValue(W + "val", "nextPage");
            body.Add(new XElement(W + "p", new XElement(W + "pPr", boundary)));
            finalSection = sourceBody.Element(W + "sectPr") is { } incomingSection ? new XElement(incomingSection) : new XElement(W + "sectPr");
            foreach (var element in sourceBody.Elements().Where(element => element.Name != W + "sectPr")) { body.Add(new XElement(element)); addedCharacters += element.ToString().Length; }
            if (addedCharacters > 32 * 1024 * 1024) throw new ArgumentException("The combined merge exceeds 32 million XML characters. Merge fewer recipients.");
        }
        body.Add(finalSection); target.SetXml("word/document.xml", document); target.SetXml(relationsPath, relations);
        if (numbering is not null) target.SetXml("word/numbering.xml", numbering);
        foreach (var (path, notes) in noteTargets) target.SetXml(path, notes);
        uint drawing = 1; var control = 1;
        foreach (var path in WordParts(target))
        {
            var xml = target.Xml(path); var changed = false;
            foreach (var properties in xml.Descendants(Wp + "docPr")) { properties.SetAttributeValue("id", drawing++); changed = true; }
            foreach (var id in xml.Descendants(W + "sdtPr").Elements(W + "id")) { id.SetAttributeValue(W + "val", control++); changed = true; }
            if (changed) target.SetXml(path, xml);
        }
        return Bounded(target.Build());
    }
    private static IEnumerable<string> IdentityParts(ArchivePackage package) => WordParts(package).Concat(package.Names.Where(path => path is "word/commentsExtended.xml" or "word/commentsIds.xml" or "word/commentsExtensible.xml"));
    private static string MergeBookmarkName(string original, int record)
    {
        var prefix = "Nawa" + record.ToString(CultureInfo.InvariantCulture) + "_" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(original)))[..8] + "_";
        return prefix + original[..Math.Min(original.Length, 40 - prefix.Length)];
    }
    private static void RemapBookmarkFields(XElement root, IReadOnlyDictionary<string, string> names)
    {
        string Rewrite(string instruction)
        {
            var match = Regex.Match(instruction, "^(?<prefix>\\s*(?:REF|PAGEREF|NOTEREF)\\s+)(?:\"(?<name>[^\"]+)\"|(?<name>[^\\s\\\\]+))(?<tail>.*)$", RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
            if (match.Success && names.TryGetValue(match.Groups["name"].Value, out var replacement))
                return match.Groups["prefix"].Value + "\"" + replacement + "\"" + match.Groups["tail"].Value;
            if (Regex.IsMatch(instruction, "^\\s*HYPERLINK\\s", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1)))
                return Regex.Replace(instruction, "(?<prefix>\\\\l\\s+)(?:\"(?<name>[^\"]+)\"|(?<name>[^\\s\\\\]+))", link => names.TryGetValue(link.Groups["name"].Value, out var anchor) ? link.Groups["prefix"].Value + "\"" + anchor + "\"" : link.Value, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
            return instruction;
        }
        foreach (var field in root.DescendantsAndSelf(W + "fldSimple")) if (field.Attribute(W + "instr") is { } instruction) instruction.Value = Rewrite(instruction.Value);
        var fields = new Stack<(List<XElement> Instructions, bool Result)>();
        foreach (var element in root.Descendants())
        {
            if (element.Name == W + "fldChar")
            {
                var kind = (string?)element.Attribute(W + "fldCharType");
                if (kind == "begin") { if (fields.Count >= 64) throw new InvalidDataException("Word fields exceed 64 nesting levels."); fields.Push(([], false)); }
                else if (kind == "separate" && fields.TryPop(out var current)) fields.Push((current.Instructions, true));
                else if (kind == "end" && fields.TryPop(out var ended) && ended.Instructions.Count > 0)
                {
                    var text = string.Concat(ended.Instructions.Select(part => part.Value)); var replaced = Rewrite(text);
                    if (replaced != text) { ended.Instructions[0].Value = replaced; foreach (var extra in ended.Instructions.Skip(1)) extra.Value = ""; }
                }
            }
            else if (element.Name == W + "instrText" && fields.TryPeek(out var current) && !current.Result) current.Instructions.Add(element);
        }
    }

}
