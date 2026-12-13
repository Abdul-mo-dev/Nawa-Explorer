using System.Globalization;
using System.Text.Json.Nodes;
using System.Xml.Linq;

namespace Nawa.Documents;

internal sealed partial class PresentationDocumentFormat
{
    private static bool ApplyAnimationEdit(XDocument xml, XElement tree, string operation, JsonObject args)
    {
        if (operation is not ("set_shape_animation" or "clear_shape_animations" or "set_transition")) return false;
        if (operation == "set_transition")
        {
            var type = args.Text("type", "none"); if (type is not ("none" or "cut" or "fade" or "push" or "wipe" or "split" or "cover" or "pull" or "zoom")) throw new ArgumentException("Choose a native cut, fade, push, wipe, split, cover, pull or zoom transition.");
            var direction = args.Text("direction", "l"); if (direction is not ("l" or "r" or "u" or "d" or "lu" or "ru" or "ld" or "rd" or "in" or "out")) throw new ArgumentException("Choose a valid transition direction.");
            var duration = args.Number("durationMs", 750); if (duration is < 0 or > 10000) throw new ArgumentException("Transition duration must be 0–10000 milliseconds.");
            var advance = args.Number("advanceAfterMs", -1); if (advance is < -1 or > 86400000) throw new ArgumentException("Automatic advance must be within one day, or -1 to disable it.");
            xml.Root!.Element(Pn + "transition")?.Remove();
            if (type == "none" && advance < 0) return true;
            var element = new XElement(Pn + "transition", new XAttribute("spd", duration < 650 ? "fast" : duration < 1000 ? "med" : "slow"), new XAttribute("advClick", args.Flag("advanceOnClick", true) ? "1" : "0"));
            if (advance >= 0) element.SetAttributeValue("advTm", (long)Math.Round(advance));
            if (type != "none")
            {
                var effect = new XElement(Pn + type); if (type is "push" or "wipe" or "cover" or "pull") effect.SetAttributeValue("dir", direction is "in" or "out" ? "l" : direction);
                if (type == "split") { effect.SetAttributeValue("dir", direction == "in" ? "in" : "out"); effect.SetAttributeValue("orient", args.Text("orientation", "horz") == "vert" ? "vert" : "horz"); }
                if (type == "zoom") effect.SetAttributeValue("dir", direction == "in" ? "in" : "out"); element.Add(effect);
            }
            var p14 = (XNamespace)"http://schemas.microsoft.com/office/powerpoint/2010/main"; var mc = (XNamespace)"http://schemas.openxmlformats.org/markup-compatibility/2006";
            xml.Root.SetAttributeValue(XNamespace.Xmlns + "p14", p14.NamespaceName); xml.Root.SetAttributeValue(XNamespace.Xmlns + "mc", mc.NamespaceName);
            var ignorable = (xml.Root.Attribute(mc + "Ignorable")?.Value ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries).Append("p14").Distinct(); xml.Root.SetAttributeValue(mc + "Ignorable", string.Join(' ', ignorable)); element.SetAttributeValue(p14 + "dur", (long)Math.Round(duration));
            var next = xml.Root.Elements().FirstOrDefault(e => e.Name == Pn + "timing" || e.Name == Pn + "extLst"); if (next is null) xml.Root.Add(element); else next.AddBeforeSelf(element); return true;
        }
        var shapeId = args.Required("shapeId", 32); if (!tree.Descendants(Pn + "cNvPr").Any(s => s.Attribute("id")?.Value == shapeId)) throw new ArgumentException("Choose an existing slide shape.");
        var timing = xml.Root!.Element(Pn + "timing");
        if (!args.Flag("append"))
        {
            foreach (var existingClock in timing?.Descendants(Pn + "cTn").Where(n => n.Attribute("nodeType")?.Value is "clickEffect" or "withEffect" or "afterEffect").ToArray() ?? [])
            {
                var targets = existingClock.Descendants(Pn + "spTgt").Select(s => s.Attribute("spid")?.Value).Distinct().ToArray();
                if (!targets.Contains(shapeId, StringComparer.Ordinal)) continue;
                if (targets.Length != 1) throw new DocumentOperationException("ANIMATION_LAYOUT", "This effect targets several shapes. Edit it as a group in its original timing authoring tool; unrelated targets were not removed.");
                existingClock.Parent?.Remove();
            }
        }
        if (operation == "clear_shape_animations") return true;
        var kind = args.Text("type", "fade"); if (kind is not ("appear" or "fade" or "wipe" or "motion" or "rotate" or "scale" or "color")) throw new ArgumentException("Choose appear, fade, wipe, motion, rotate, scale or color.");
        var category = args.Text("category", kind is "appear" or "fade" or "wipe" ? "entr" : "emph"); if (category is not ("entr" or "exit" or "emph" or "path")) throw new ArgumentException("Choose entr, exit, emph or path animation category.");
        var trigger = args.Text("trigger", "click"); if (trigger is not ("click" or "with" or "after")) throw new ArgumentException("Choose click, with or after animation timing.");
        var durationMs = args.Number("durationMs", 500); var delayMs = args.Number("delayMs", 0); if (durationMs is < 1 or > 600000 || delayMs is < 0 or > 600000) throw new ArgumentException("Animation duration and delay must be within ten minutes.");
        var repeat = args.Number("repeat", 1); if (repeat is < 1 or > 100) throw new ArgumentException("Repeat an animation 1–100 times.");
        if (timing is null) { timing = new XElement(Pn + "timing", new XElement(Pn + "tnLst", new XElement(Pn + "par", new XElement(Pn + "cTn", new XAttribute("id", 1), new XAttribute("dur", "indefinite"), new XAttribute("restart", "never"), new XAttribute("nodeType", "tmRoot"), new XElement(Pn + "childTnLst", new XElement(Pn + "seq", new XAttribute("concurrent", "1"), new XAttribute("nextAc", "seek"), new XElement(Pn + "cTn", new XAttribute("id", 2), new XAttribute("dur", "indefinite"), new XAttribute("nodeType", "mainSeq"), new XElement(Pn + "childTnLst")))))))); var extensions = xml.Root.Element(Pn + "extLst"); if (extensions is null) xml.Root.Add(timing); else extensions.AddBeforeSelf(timing); }
        var sequence = timing.Descendants(Pn + "cTn").FirstOrDefault(n => n.Attribute("nodeType")?.Value == "mainSeq")?.Element(Pn + "childTnLst") ?? throw new DocumentOperationException("ANIMATION_LAYOUT", "The imported timing tree has no main sequence; it was preserved without alteration.");
        var nextId = timing.Descendants(Pn + "cTn").Select(n => (uint?)n.Attribute("id") ?? 0).DefaultIfEmpty().Max() + 1;
        XElement Common(string? property = null) => new(Pn + "cBhvr", new XElement(Pn + "cTn", new XAttribute("id", nextId++), new XAttribute("dur", (long)Math.Round(durationMs)), new XAttribute("fill", "hold")), new XElement(Pn + "tgtEl", new XElement(Pn + "spTgt", new XAttribute("spid", shapeId))), property is null ? null : new XElement(Pn + "attrNameLst", new XElement(Pn + "attrName", property)));
        var clockId = nextId++; XElement behavior;
        if (kind == "appear") behavior = new XElement(Pn + "set", Common("style.visibility"), new XElement(Pn + "to", new XElement(Pn + "strVal", new XAttribute("val", category == "exit" ? "hidden" : "visible"))));
        else if (kind is "fade" or "wipe") behavior = new XElement(Pn + "animEffect", new XAttribute("transition", category == "exit" ? "out" : "in"), new XAttribute("filter", kind == "fade" ? "fade" : "wipe(" + args.Text("direction", "left") + ")"), Common());
        else if (kind == "motion") { var path = args.Required("path", 16384); if (!PresentationPlayback.TryMotion(path, .5, out _, out _)) throw new ArgumentException("Use a bounded M/L/C/Q/Z motion path in slide-relative coordinates."); behavior = new XElement(Pn + "animMotion", new XAttribute("origin", "layout"), new XAttribute("path", path), new XAttribute("pathEditMode", "relative"), Common()); }
        else if (kind == "rotate") behavior = new XElement(Pn + "animRot", new XAttribute("by", (long)Math.Round(args.Number("degrees", 360) * 60000)), Common());
        else if (kind == "scale") { var scale = args.Number("scale", 1.5); if (scale is <= 0 or > 100) throw new ArgumentException("Choose a positive scale up to 100."); behavior = new XElement(Pn + "animScale", Common(), new XElement(Pn + "by", new XAttribute("x", (long)(scale * 100000)), new XAttribute("y", (long)(scale * 100000)))); }
        else { var fill = Fill(args.Required("color", 7)); if (fill.Name != A + "solidFill") throw new ArgumentException("Choose an RGB animation color."); behavior = new XElement(Pn + "animClr", new XAttribute("clrSpc", "rgb"), Common("fillcolor"), new XElement(Pn + "to", fill.Elements().Select(e => new XElement(e)))); }
        var clock = new XElement(Pn + "cTn", new XAttribute("id", clockId), new XAttribute("fill", "hold"), new XAttribute("presetClass", category), new XAttribute("nodeType", trigger + "Effect"), new XAttribute("repeatCount", (long)(repeat * 1000)), new XAttribute("autoRev", args.Flag("autoReverse") ? "1" : "0"), new XElement(Pn + "stCondLst", new XElement(Pn + "cond", new XAttribute("delay", (long)Math.Round(delayMs)))), new XElement(Pn + "childTnLst", behavior));
        sequence.Add(new XElement(Pn + "par", clock)); return true;
    }
}
