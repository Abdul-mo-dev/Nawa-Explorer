using System.Text.Json.Nodes;
using System.Xml.Linq;

namespace Nawa.Documents;

internal sealed partial class PresentationDocumentFormat
{
    private static bool ApplySlideSelectionOperation(ArchivePackage package, string main, XDocument presentation, string operation, JsonObject args)
    {
        if (operation is not ("move_slides" or "duplicate_slides" or "delete_slides")) return false;
        var ids = (args["slideIds"] as JsonArray)?.Select(id => id?.ToString() ?? "").ToArray() ?? [];
        if (ids.Length is < 1 or > 1000 || ids.Distinct(StringComparer.Ordinal).Count() != ids.Length) throw new ArgumentException("Select 1–1,000 distinct slides.");
        var wanted = ids.ToHashSet(StringComparer.Ordinal); var all = Slides(presentation).ToList(); var selected = all.Where(s => wanted.Contains(s.Attribute("id")?.Value ?? "")).ToArray();
        if (selected.Length != ids.Length) throw new ArgumentException("Choose existing slide identities.");
        if (operation == "duplicate_slides")
        {
            if (all.Count + selected.Length > 10000) throw new ArgumentException("The presentation would exceed 10,000 slides.");
            foreach (var slide in selected) ApplyVisualOperation(package, main, presentation, "duplicate_slide", new() { ["slideId"] = slide.Attribute("id")!.Value });
        }
        else if (operation == "delete_slides")
        {
            if (selected.Length == all.Count) throw new ArgumentException("Keep at least one slide in the presentation.");
            foreach (var slide in selected) slide.Remove();
        }
        else
        {
            var remaining = all.Where(s => !selected.Contains(s)).ToList(); var at = args.Int("index", -1);
            if (at < 0 || at > remaining.Count) throw new ArgumentException("Choose a destination index in the remaining slide list.");
            remaining.InsertRange(at, selected); presentation.Root!.Element(Pn + "sldIdLst")!.ReplaceNodes(remaining);
        }
        package.SetXml(main, presentation); return true;
    }
}
