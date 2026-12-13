using System.Text.Json.Nodes;
using System.Xml.Linq;
using ProEdit.Controls.Skia;
using ProEdit.Documents;
using ProEdit.Editing;

namespace Nawa.Documents;

/// <summary>Structured, revision-guarded counterparts of the native Design and References ribbons.</summary>
internal static class WordAuthoringOperations
{
    internal static readonly string[] Names = ["set_theme", "set_theme_fonts", "set_page_border", "set_watermark", "set_citation_source", "append_citation", "append_bibliography", "append_index_entry", "append_index", "append_bookmark", "append_cross_reference", "update_fields"];
    internal static DocumentEdit Apply(byte[] bytes, string operation, JsonObject args)
    {
        using var host = new ProEditDocumentHost { IsReadOnly = false };
        host.LoadDocument(NativeWordDocumentCodec.Load(bytes));
        foreach (var macro in host.Document.Macros.Items) macro.IsTrusted = false;
        NativeDocumentFonts.Apply(host); host.SetViewport(1100, 1400); host.EditorSession.RefreshLayout();
        void Append()
        {
            // A visual caret at the last displayed field result can still be
            // inside that field. Append a new body paragraph explicitly so
            // later field refresh cannot consume the newly inserted content.
            host.Document.InsertParagraphAfter(host.Document.GetParagraphLocation(host.Document.ParagraphCount - 1), new ParagraphBlock()); host.EditorSession.RefreshLayout();
            var position = new TextPosition(host.Document.ParagraphCount - 1, 0);
            host.EditorSession.SetSelection(new(position, position));
        }
        switch (operation)
        {
            case "set_theme": NativeWordAuthoring.ApplyTheme(host, args.Required("preset", 40), args.Flag("fonts", true), args.Flag("colors", true)); break;
            case "set_theme_fonts": NativeWordAuthoring.ApplyFonts(host, args.Required("headingFont", 100), args.Required("bodyFont", 100), args.Text("eastAsianFont", "Yu Gothic")); break;
            case "set_page_border": NativeWordAuthoring.SetPageBorder(host, args.Flag("enabled", true), OfficeThemePresets.Color(args.Text("color", "#64748B")), (float)args.Number("width", 1)); break;
            case "set_watermark": NativeWordAuthoring.SetWatermark(host, args.Text("text"), args.Flag("diagonal", true), (float)args.Number("fontSize", 48), args.Text("color", "#C7CBD1")); break;
            case "set_citation_source":
                var source = new CitationSource { Tag = args.Required("tag", 80), SourceType = args.Text("type", "Book"), Guid = Guid.NewGuid().ToString("B") };
                foreach (var (key, field) in new[] { ("author", "Author"), ("title", "Title"), ("year", "Year"), ("publisher", "Publisher"), ("journal", "JournalName"), ("url", "URL") }) source.SetField(field, args.Text(key));
                NativeWordAuthoring.SaveCitationSource(host, source, args.Flag("replace")); break;
            case "append_citation": Append(); NativeWordAuthoring.InsertCitation(host, args.Required("tag", 80)); break;
            case "append_bibliography": Append(); NativeWordAuthoring.InsertBibliography(host); break;
            case "append_index_entry":
                Append(); host.EditorSession.InsertText(args.Required("text", 100000)); NativeWordAuthoring.MarkIndexEntry(host, args.Required("term", 200)); break;
            case "append_index": Append(); NativeWordAuthoring.InsertIndex(host); break;
            case "append_bookmark":
                Append(); var start = host.EditorSession.Selection.Normalize().End; host.EditorSession.InsertText(args.Required("text", 100000)); var end = host.EditorSession.Selection.Normalize().End;
                host.EditorSession.SetSelection(new(start, end));
                NativeWordAuthoring.InsertBookmark(host, args.Required("name", 40));
                break;
            case "append_cross_reference":
                var bookmark = args.Required("bookmark", 80);
                if (!NativeWordEditingActions.Paragraphs(host.Document).SelectMany(paragraph => paragraph.Inlines).OfType<BookmarkStartInline>().Any(marker => marker.Name == bookmark)) throw new ArgumentException("Choose a bookmark returned by documents.read.");
                Append(); if (!host.CommandRouter.ExecuteAsync(EditorInsertCommandIds.Links.CrossReference, new EditorCrossReferenceInsertRequest(bookmark, args.Flag("pageNumber"), true)).GetAwaiter().GetResult()) throw new ArgumentException("This bookmark could not be referenced.");
                break;
            case "update_fields": DocumentFieldUpdater.UpdateFields(host.Document, host.EditorSession.Layout, null, false); break;
            default: throw new ArgumentException("Unknown native Word authoring operation.");
        }
        var originalPackage = new ArchivePackage(bytes); var result = new ArchivePackage(NativeWordDocumentCodec.Save(host.Document));
        PreservePackageMetadata(originalPackage, result);
        RequireOpaqueContentPreserved(originalPackage, result);
        return new(result.Build(), $"Applied {operation} through the native Word editor. Review complex imported layouts before sharing.", 1);
    }

    private static void PreservePackageMetadata(ArchivePackage original, ArchivePackage result)
    {
        var declarations = original.Xml("[Content_Types].xml"); var relationships = result.Xml("_rels/.rels");
        foreach (var relation in original.Xml("_rels/.rels").Root!.Elements())
        {
            var type = (string?)relation.Attribute("Type") ?? "";
            if (!type.EndsWith("/metadata/core-properties", StringComparison.Ordinal) && !type.EndsWith("/extended-properties", StringComparison.Ordinal) && !type.EndsWith("/custom-properties", StringComparison.Ordinal)) continue;
            if ((string?)relation.Attribute("TargetMode") == "External") continue;
            var part = original.RelatedPart("", (string?)relation.Attribute("Id") ?? ""); result.SetBytes(part, original.Bytes(part));
            var contentType = declarations.Root!.Elements(ArchivePackage.ContentTypes + "Override").FirstOrDefault(element => (string?)element.Attribute("PartName") == "/" + part)?.Attribute("ContentType")?.Value
                ?? declarations.Root.Elements(ArchivePackage.ContentTypes + "Default").FirstOrDefault(element => (string?)element.Attribute("Extension") == Path.GetExtension(part).TrimStart('.'))?.Attribute("ContentType")?.Value;
            if (contentType is null) throw new InvalidDataException("The source metadata content type is missing."); result.AddContentType(part, contentType);
            foreach (var previous in relationships.Root!.Elements().Where(element => (string?)element.Attribute("Type") == type).ToArray())
            {
                var oldPart = ArchivePackage.ResolvePart("", (string?)previous.Attribute("Target") ?? "");
                if (oldPart != part)
                {
                    result.Remove(oldPart); var resultTypes = result.Xml("[Content_Types].xml"); resultTypes.Root!.Elements(ArchivePackage.ContentTypes + "Override").Where(element => (string?)element.Attribute("PartName") == "/" + oldPart).Remove(); result.SetXml("[Content_Types].xml", resultTypes);
                }
                previous.Remove();
            }
            relationships.Root.Add(new XElement(ArchivePackage.Relationships + "Relationship", new XAttribute("Id", "rNawaMetadata" + Guid.NewGuid().ToString("N")), new XAttribute("Type", type), new XAttribute("Target", "/" + part)));
        }
        result.SetXml("_rels/.rels", relationships);
    }

    private static void RequireOpaqueContentPreserved(ArchivePackage original, ArchivePackage result)
    {
        // These are the same native model edits as the visual ribbon. Do not
        // silently commit a conversion that drops a VBA project, OLE object,
        // chart, custom XML payload, external relationship or other opaque data.
        XNamespace word = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";
        XNamespace drawing = "http://schemas.openxmlformats.org/drawingml/2006/main";
        XNamespace bibliography = "http://schemas.openxmlformats.org/officeDocument/2006/bibliography";
        var knownWordRoots = new HashSet<string>(StringComparer.Ordinal) { "document", "styles", "numbering", "settings", "fonts", "hdr", "ftr", "footnotes", "endnotes", "comments", "webSettings" };
        var resultBytes = result.Names.Select(result.Bytes).ToArray();
        foreach (var part in original.Names)
        {
            if (part == "[Content_Types].xml" || part.EndsWith(".rels", StringComparison.Ordinal)) continue;
            if (part.EndsWith(".xml", StringComparison.Ordinal))
            {
                var root = original.Xml(part).Root;
                if (root is not null && (root.Name.Namespace == word && knownWordRoots.Contains(root.Name.LocalName) || root.Name == drawing + "theme" || root.Name == bibliography + "Sources")) continue;
            }
            var payload = original.Bytes(part);
            if (!resultBytes.Any(candidate => payload.AsSpan().SequenceEqual(candidate)))
                throw new DocumentOperationException("UNSUPPORTED_CONTENT", $"Native authoring cannot preserve the opaque part '{part}' unchanged. Use package-preserving text operations for this document.");
        }
        var external = original.Names.Where(part => part.EndsWith(".rels", StringComparison.Ordinal)).SelectMany(part => original.Xml(part).Root!.Elements()).Where(relation => (string?)relation.Attribute("TargetMode") == "External").Select(relation => ((string?)relation.Attribute("Type"), (string?)relation.Attribute("Target"))).ToHashSet();
        var retained = result.Names.Where(part => part.EndsWith(".rels", StringComparison.Ordinal)).SelectMany(part => result.Xml(part).Root!.Elements()).Where(relation => (string?)relation.Attribute("TargetMode") == "External").Select(relation => ((string?)relation.Attribute("Type"), (string?)relation.Attribute("Target"))).ToHashSet();
        if (!external.IsSubsetOf(retained)) throw new DocumentOperationException("UNSUPPORTED_CONTENT", "Native authoring cannot preserve every external reference in this document. No change was committed.");
    }
}
