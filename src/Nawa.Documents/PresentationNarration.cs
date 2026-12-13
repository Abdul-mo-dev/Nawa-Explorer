using System.Globalization;
using System.Text.Json.Nodes;
using System.Xml.Linq;

namespace Nawa.Documents;

internal sealed partial class PresentationDocumentFormat
{
    private static bool ApplyNarration(ArchivePackage package, string main, XDocument presentation, string part, XDocument xml, XElement tree, string operation, JsonObject args)
    {
        if (operation is not ("set_narration" or "remove_narration")) return false;
        var timing = xml.Root!.Element(Pn + "timing");
        var narration = timing?.Descendants(Pn + "audio").Where(e => e.Attribute("isNarration")?.Value is "1" or "true").ToArray() ?? [];
        var ids = narration.SelectMany(e => e.Descendants(Pn + "spTgt")).Select(e => e.Attribute("spid")?.Value ?? "").ToHashSet(StringComparer.Ordinal);
        var obsoleteRelationships = new HashSet<string>(StringComparer.Ordinal);
        foreach (var shape in tree.Elements().Where(e => ids.Contains(ShapeId(e))).ToArray())
        {
            foreach (var attribute in shape.DescendantsAndSelf().Attributes().Where(a => a.Name.Namespace == R)) obsoleteRelationships.Add(attribute.Value);
            shape.Remove();
        }
        var owners = (timing?.Descendants(Pn + "spTgt").Where(t => ids.Contains(t.Attribute("spid")?.Value ?? "")) ?? [])
            .Select(t => t.Ancestors(Pn + "cBhvr").FirstOrDefault()?.Parent ?? t.Ancestors(Pn + "cMediaNode").FirstOrDefault()?.Parent).Where(e => e is not null).Distinct().ToArray();
        var affectedGroups = owners.SelectMany(e => e!.Ancestors()).Where(e => e.Name == Pn + "par" || e.Name == Pn + "seq" || e.Name == Pn + "excl").Distinct().OrderByDescending(e => e.Ancestors().Count()).ToArray();
        foreach (var owner in owners)
        {
            if (owner!.Descendants(Pn + "spTgt").Any(t => !ids.Contains(t.Attribute("spid")?.Value ?? ""))) throw new DocumentOperationException("SHARED_NARRATION_TIMING", "This narration shares an animation behaviour with another object. Keep that behaviour or separate it before replacing the narration.");
            owner.Remove();
        }
        // Remove only timing containers made empty by the targeted removals.
        // An empty childTnLst is schema-invalid and would also leave a phantom click.
        foreach (var group in affectedGroups)
            if (group.Element(Pn + "cTn") is { } clock && clock.Element(Pn + "childTnLst") is { HasElements: false } && clock.Element(Pn + "subTnLst") is null) group.Remove();
        foreach (var build in timing?.Element(Pn + "bldLst")?.Elements().Where(e => ids.Contains(e.Attribute("spid")?.Value ?? "")).ToArray() ?? []) build.Remove();
        foreach (var list in timing?.Elements().Where(e => (e.Name == Pn + "tnLst" || e.Name == Pn + "bldLst") && !e.HasElements).ToArray() ?? []) list.Remove();
        if (timing is { HasElements: false }) { timing.Remove(); timing = null; }
        RemoveNarrationAssets(package, part, xml, obsoleteRelationships);
        if (operation == "remove_narration") return true;

        var source = Convert.FromBase64String(args.Required("base64", 45 * 1024 * 1024)); var media = PresentationMedia.Inspect(source);
        if (media.ContentType.StartsWith("video/", StringComparison.Ordinal) && media.Extension != "mp4") throw new ArgumentException("Choose an audio narration file.");
        var actualDuration = NarrationAudio.WaveDurationMilliseconds(source); var duration = actualDuration ?? args.Number("durationMs", -1);
        if (!double.IsFinite(duration) || duration is < 1 or > 86400000) throw new ArgumentException("Provide a narration duration between one millisecond and one day. PCM WAV duration is measured from its audio samples.");
        if (actualDuration is not null && args.ContainsKey("durationMs") && Math.Abs(args.Number("durationMs") - actualDuration.Value) > 2) throw new ArgumentException("The supplied narration duration does not match the WAV sample count.");
        var size = presentation.Root!.Element(Pn + "sldSz"); var width = (long?)size?.Attribute("cx") ?? 12192000; var height = (long?)size?.Attribute("cy") ?? 6858000;
        var mediaArgs = new JsonObject { ["base64"] = Convert.ToBase64String(source), ["kind"] = "audio", ["name"] = "Narration", ["x"] = Math.Max(0, width / 914400d - 1d / 3), ["y"] = Math.Max(0, height / 914400d - 1d / 3), ["width"] = 1d / 3, ["height"] = 1d / 3 };
        ApplyMediaOrLayout(package, part, xml, tree, "insert_media", mediaArgs); var id = ShapeId(tree.Elements(Pn + "pic").Last());
        if (timing is null)
        {
            timing = new XElement(Pn + "timing"); var ext = xml.Root.Element(Pn + "extLst");
            if (ext is null) xml.Root.Add(timing); else ext.AddBeforeSelf(timing);
        }
        var timeline = timing.Element(Pn + "tnLst"); if (timeline is null) { timeline = new XElement(Pn + "tnLst"); timing.AddFirst(timeline); }
        var lastId = timing.Descendants(Pn + "cTn").Select(e => (uint?)e.Attribute("id") ?? 0).DefaultIfEmpty().Max();
        if (lastId > uint.MaxValue - 8) throw new InvalidDataException("The presentation timing identifiers are exhausted.");
        var next = lastId + 1;
        var root = timing.Descendants(Pn + "cTn").FirstOrDefault(e => e.Attribute("nodeType")?.Value == "tmRoot");
        if (root is null)
        {
            root = new XElement(Pn + "cTn", new XAttribute("id", next++), new XAttribute("dur", "indefinite"), new XAttribute("restart", "never"), new XAttribute("nodeType", "tmRoot"), new XElement(Pn + "childTnLst"));
            timeline.Add(new XElement(Pn + "par", root));
        }
        var children = root.Element(Pn + "childTnLst"); if (children is null) { children = new XElement(Pn + "childTnLst"); root.Add(children); }
        var sequence = root.Descendants(Pn + "cTn").FirstOrDefault(e => e.Attribute("nodeType")?.Value == "mainSeq")?.Element(Pn + "childTnLst");
        if (sequence is null)
        {
            sequence = new XElement(Pn + "childTnLst");
            children.AddFirst(new XElement(Pn + "seq", new XAttribute("concurrent", "1"), new XAttribute("nextAc", "seek"),
                new XElement(Pn + "cTn", new XAttribute("id", next++), new XAttribute("dur", "indefinite"), new XAttribute("nodeType", "mainSeq"), sequence)));
        }
        XElement Target() => new(Pn + "tgtEl", new XElement(Pn + "spTgt", new XAttribute("spid", id)));
        var command = new XElement(Pn + "cmd", new XAttribute("type", "call"), new XAttribute("cmd", "playFrom(0.0)"),
            new XElement(Pn + "cBhvr", new XElement(Pn + "cTn", new XAttribute("id", next++), new XAttribute("dur", 1), new XAttribute("fill", "hold")), Target()));
        sequence.AddFirst(new XElement(Pn + "par", new XElement(Pn + "cTn", new XAttribute("id", next++), new XAttribute("fill", "hold"), new XAttribute("nodeType", "afterEffect"),
            new XElement(Pn + "stCondLst", new XElement(Pn + "cond", new XAttribute("delay", 0))), new XElement(Pn + "childTnLst", command))));
        var audioClock = new XElement(Pn + "cTn", new XAttribute("id", next), new XAttribute("dur", ((long)Math.Ceiling(duration)).ToString(CultureInfo.InvariantCulture)), new XAttribute("fill", "hold"), new XAttribute("display", "0"),
            new XElement(Pn + "stCondLst", new XElement(Pn + "cond", new XAttribute("delay", "indefinite"))),
            new XElement(Pn + "endCondLst", new XElement(Pn + "cond", new XAttribute("evt", "onNext"), new XAttribute("delay", 0), new XElement(Pn + "tgtEl", new XElement(Pn + "sldTgt")))));
        children.Add(new XElement(Pn + "audio", new XAttribute("isNarration", "1"), new XElement(Pn + "cMediaNode", new XAttribute("vol", 100000), new XAttribute("showWhenStopped", "0"), audioClock, Target())));
        var propertiesPart = RelatedType(package, main, "presProps"); var properties = propertiesPart is null ? null : package.Xml(propertiesPart);
        if (propertiesPart is null)
        {
            propertiesPart = "ppt/nawa-presProps-" + Guid.NewGuid().ToString("N") + ".xml"; properties = new XDocument(new XElement(Pn + "presentationPr"));
            package.AddRelationship(main, "rNawaPresProps" + Guid.NewGuid().ToString("N"), R.NamespaceName + "/presProps", "/" + propertiesPart);
            package.AddContentType(propertiesPart, "application/vnd.openxmlformats-officedocument.presentationml.presProps+xml");
        }
        var show = properties!.Root!.Element(Pn + "showPr"); if (show is null) { show = new XElement(Pn + "showPr"); var follower = properties.Root.Elements().FirstOrDefault(e => e.Name.LocalName is "clrMru" or "extLst"); if (follower is null) properties.Root.Add(show); else follower.AddBeforeSelf(show); }
        show.SetAttributeValue("showNarration", "1"); if (args.Flag("autoAdvance", true)) show.SetAttributeValue("useTimings", "1"); package.SetXml(propertiesPart, properties);
        if (args.Flag("autoAdvance", true))
        {
            var transition = xml.Root.Element(Pn + "transition"); if (transition is null) { transition = new XElement(Pn + "transition"); timing.AddBeforeSelf(transition); }
            transition.SetAttributeValue("advTm", (long)Math.Ceiling(duration));
        }
        return true;
    }

    private static void RemoveNarrationAssets(ArchivePackage package, string part, XDocument slide, HashSet<string> ids)
    {
        if (ids.Count == 0) return;
        var references = slide.Descendants().Attributes().Where(a => a.Name.Namespace == R).Select(a => a.Value).ToHashSet(StringComparer.Ordinal);
        var relationships = package.OptionalXml(ArchivePackage.RelationshipsPart(part)); if (relationships?.Root is null) return;
        var candidates = new HashSet<string>(StringComparer.Ordinal);
        foreach (var relation in relationships.Root.Elements().Where(e => ids.Contains(e.Attribute("Id")?.Value ?? "") && !references.Contains(e.Attribute("Id")?.Value ?? "")).ToArray())
        {
            if (relation.Attribute("TargetMode")?.Value != "External") candidates.Add(ArchivePackage.ResolvePart(part, relation.Attribute("Target")?.Value ?? ""));
            relation.Remove();
        }
        package.SetXml(ArchivePackage.RelationshipsPart(part), relationships);
        foreach (var path in package.Names.Where(n => n.EndsWith(".rels", StringComparison.Ordinal)).ToArray())
        {
            var slash = path.LastIndexOf("_rels/", StringComparison.Ordinal); if (slash < 0) continue;
            var owner = path == "_rels/.rels" ? "" : path[..slash] + path[(slash + 6)..^5];
            foreach (var relation in package.Xml(path).Root?.Elements() ?? []) if (relation.Attribute("TargetMode")?.Value != "External") candidates.Remove(ArchivePackage.ResolvePart(owner, relation.Attribute("Target")?.Value ?? ""));
        }
        var types = package.Xml("[Content_Types].xml");
        foreach (var asset in candidates.Where(p => p.StartsWith("ppt/media/", StringComparison.Ordinal)))
        {
            package.Remove(asset); foreach (var type in types.Root!.Elements().Where(t => t.Attribute("PartName")?.Value == "/" + asset).ToArray()) type.Remove();
        }
        package.SetXml("[Content_Types].xml", types);
    }
}
