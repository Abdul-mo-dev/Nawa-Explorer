using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace Nawa.Documents;

public sealed record SlideAnimationFrame(double Opacity = 1, double X = 0, double Y = 0, double ScaleX = 1, double ScaleY = 1, double Rotation = 0, double Reveal = 1, string Direction = "left", string? Fill = null);

/// <summary>Deterministic managed playback of supported DrawingML timing behaviours.</summary>
public static class PresentationPlayback
{
    private static readonly XNamespace P = "http://schemas.openxmlformats.org/presentationml/2006/main";
    private static readonly XNamespace A = "http://schemas.openxmlformats.org/drawingml/2006/main";
    internal static JsonObject Read(XDocument slide)
    {
        var transition = slide.Root?.Element(P + "transition"); var node = transition?.Elements().FirstOrDefault(e => e.Name.LocalName != "extLst");
        var duration = transition?.Attributes().FirstOrDefault(a => a.Name.LocalName == "dur")?.Value;
        var milliseconds = Number(duration, transition?.Attribute("spd")?.Value switch { "slow" => 1000, "med" => 750, _ => 500 });
        var warnings = new JsonArray(); var effects = new JsonArray(); var step = 0; var previousStart = 0d; var previousEnd = 0d;
        var kind = node?.Name.LocalName ?? "none";
        if (kind is not ("none" or "cut" or "fade" or "push" or "wipe" or "split" or "cover" or "pull" or "zoom")) warnings.Add("The '" + kind + "' slide transition is preserved and displayed with a fade fallback.");
        var timing = slide.Root?.Element(P + "timing");
        var effectNodes = timing?.Descendants(P + "cTn").Where(n => n.Attribute("nodeType")?.Value is "clickEffect" or "withEffect" or "afterEffect").ToArray() ?? [];
        if (effectNodes.Length > 1000) throw new DocumentOperationException("ANIMATION_LIMIT", "A slide exceeds the 1,000-effect playback budget.");
        foreach (var effect in effectNodes)
        {
            var trigger = effect.Attribute("nodeType")!.Value; if (trigger == "clickEffect") { step++; previousStart = previousEnd = 0; }
            var delay = Number(effect.Element(P + "stCondLst")?.Element(P + "cond")?.Attribute("delay")?.Value, 0);
            var start = (trigger == "afterEffect" ? previousEnd : trigger == "withEffect" ? previousStart : 0) + delay;
            var category = effect.Attribute("presetClass")?.Value ?? "emph"; var longest = 0d; var recognized = false;
            foreach (var behavior in effect.Descendants().Where(e => e.Name.Namespace == P && e.Name.LocalName is "anim" or "animEffect" or "animMotion" or "animRot" or "animScale" or "animClr" or "set" or "cmd"))
            {
                var common = behavior.Element(P + "cBhvr"); if (common is null) continue;
                var target = common.Element(P + "tgtEl")?.Element(P + "spTgt")?.Attribute("spid")?.Value;
                if (target is null) { warnings.Add("An animation without a supported shape target is retained without playback."); continue; }
                var clock = common.Element(P + "cTn"); var span = Math.Clamp(Number(clock?.Attribute("dur")?.Value, Number(effect.Attribute("dur")?.Value, behavior.Name.LocalName == "cmd" ? 1 : 500)), 1, 600000);
                var behaviorDelay = Number(clock?.Element(P + "stCondLst")?.Element(P + "cond")?.Attribute("delay")?.Value, 0);
                var repeats = Math.Clamp(Number(clock?.Attribute("repeatCount")?.Value, Number(effect.Attribute("repeatCount")?.Value, 1000)) / 1000, 1, 100);
                var autoReverse = True(clock?.Attribute("autoRev")) || True(effect.Attribute("autoRev"));
                var item = new JsonObject { ["id"] = effect.Attribute("id")?.Value + ":" + effects.Count, ["groupId"] = effect.Attribute("id")?.Value ?? effects.Count.ToString(CultureInfo.InvariantCulture), ["targetId"] = target, ["step"] = step, ["startMs"] = start + behaviorDelay, ["durationMs"] = span, ["repeat"] = repeats, ["autoReverse"] = autoReverse, ["category"] = category, ["accelerate"] = Number(clock?.Attribute("accel")?.Value, Number(effect.Attribute("accel")?.Value, 0)) / 100000, ["decelerate"] = Number(clock?.Attribute("decel")?.Value, Number(effect.Attribute("decel")?.Value, 0)) / 100000 };
                var name = behavior.Name.LocalName; var valid = true;
                if (name == "cmd")
                {
                    var command = behavior.Attribute("cmd")?.Value ?? "";
                    var match = Regex.Match(command, @"^playFrom\(([-+]?(?:\d+(?:\.\d*)?|\.\d+))\)$", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);
                    var offset = match.Success ? Number(match.Groups[1].Value, -1) * 1000 : 0;
                    valid = behavior.Attribute("type")?.Value == "call" && (match.Success && offset is >= 0 and <= 86400000 || command is "play" or "pause" or "stop");
                    item["kind"] = "media"; item["action"] = match.Success ? "play" : command; item["offsetMs"] = offset; item["category"] = "media";
                }
                else if (name == "animEffect")
                {
                    var filter = behavior.Attribute("filter")?.Value ?? "fade"; var filterName = filter.Split('(')[0].ToLowerInvariant();
                    item["kind"] = filterName is "wipe" or "strips" ? "wipe" : "fade";
                    item["category"] = behavior.Attribute("transition")?.Value == "out" ? "exit" : category == "exit" ? "exit" : "entr";
                    item["direction"] = Direction(filter);
                    if (filterName is not ("fade" or "wipe" or "strips")) warnings.Add("The '" + filter + "' animation filter uses a fade fallback; its original timing is preserved.");
                }
                else if (name == "set")
                {
                    var attribute = common.Descendants(P + "attrName").FirstOrDefault()?.Value;
                    if (attribute != "style.visibility") continue;
                    item["kind"] = "appear"; item["category"] = behavior.Element(P + "to")?.Element(P + "strVal")?.Attribute("val")?.Value == "hidden" ? "exit" : "entr";
                    // Visibility setters accompanying a gradual entrance establish
                    // visibility at start; the fade behaviour controls its opacity.
                    if (effect.Descendants(P + "animEffect").Any()) continue;
                }
                else if (name == "animMotion")
                {
                    var path = behavior.Attribute("path")?.Value ?? ""; item["kind"] = "motion"; item["path"] = path;
                    valid = TryMotion(path, .5, out _, out _); if (!valid) warnings.Add("An unsupported motion path is preserved without playback.");
                }
                else if (name == "animRot") { item["kind"] = "rotate"; item["from"] = Number(behavior.Attribute("from")?.Value, 0) / 60000; item["to"] = Number(behavior.Attribute("to")?.Value, Number(behavior.Attribute("by")?.Value, 0)) / 60000; }
                else if (name == "animScale")
                {
                    item["kind"] = "scale"; item["fromX"] = Number(behavior.Element(P + "from")?.Attribute("x")?.Value, 100000) / 100000; item["fromY"] = Number(behavior.Element(P + "from")?.Attribute("y")?.Value, 100000) / 100000;
                    item["toX"] = Number((behavior.Element(P + "to") ?? behavior.Element(P + "by"))?.Attribute("x")?.Value, 100000) / 100000; item["toY"] = Number((behavior.Element(P + "to") ?? behavior.Element(P + "by"))?.Attribute("y")?.Value, 100000) / 100000;
                }
                else if (name == "animClr")
                { item["kind"] = "color"; item["fromColor"] = ReadColor(behavior.Element(P + "from")); item["toColor"] = ReadColor(behavior.Element(P + "to")); valid = item["toColor"] is not null; }
                else
                {
                    var attribute = common.Descendants(P + "attrName").FirstOrDefault()?.Value;
                    if (attribute is "style.opacity" or "ppt_x" or "ppt_y")
                    {
                        var from = behavior.Attribute("from")?.Value; var to = behavior.Attribute("to")?.Value;
                        if (from is null || to is null) { var values = behavior.Descendants(P + "tav").Select(v => v.Element(P + "val")?.Elements().FirstOrDefault()?.Attribute("val")?.Value).Where(v => v is not null).ToArray(); from = values.FirstOrDefault(); to = values.LastOrDefault(); }
                        valid = double.TryParse(from, NumberStyles.Float, CultureInfo.InvariantCulture, out var first) && double.TryParse(to, NumberStyles.Float, CultureInfo.InvariantCulture, out _);
                        item["kind"] = attribute == "style.opacity" ? "opacity" : attribute == "ppt_x" ? "x" : "y"; item["from"] = first; item["to"] = Number(to, 0);
                    }
                    else valid = false;
                }
                if (!valid) { warnings.Add("A behaviour of type '" + name + "' requires unsupported expressions or target properties and is preserved without playback."); continue; }
                effects.Add(item); recognized = true; longest = Math.Max(longest, behaviorDelay + span * repeats * (autoReverse ? 2 : 1));
            }
            if (!recognized && effect.Descendants(P + "cBhvr").Any()) warnings.Add("An animation effect has no supported native behaviours.");
            previousStart = start; previousEnd = start + longest;
        }
        if (timing is not null && effectNodes.Length == 0 && timing.Descendants(P + "cBhvr").Any()) warnings.Add("This timing tree has no supported click/with/after sequence; its original XML is retained.");
        var mediaNodes = new JsonArray();
        foreach (var media in timing?.Descendants().Where(e => e.Name == P + "audio" || e.Name == P + "video") ?? [])
        {
            var common = media.Element(P + "cMediaNode"); var target = common?.Element(P + "tgtEl")?.Element(P + "spTgt")?.Attribute("spid")?.Value; if (target is null) continue;
            if (mediaNodes.Count >= 1000) throw new DocumentOperationException("MEDIA_LIMIT", "A slide exceeds the 1,000-media-event budget.");
            var mediaClock = common?.Element(P + "cTn"); var delay = mediaClock?.Element(P + "stCondLst")?.Element(P + "cond");
            var start = 0d; var autoPlay = delay?.Attribute("evt") is null && double.TryParse(delay?.Attribute("delay")?.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out start);
            mediaNodes.Add(new JsonObject { ["targetId"] = target, ["kind"] = media.Name.LocalName, ["narration"] = True(media.Attribute("isNarration")), ["hidden"] = common?.Attribute("showWhenStopped")?.Value is "0" or "false", ["volume"] = Math.Clamp(Number(common?.Attribute("vol")?.Value, 100000) / 1000, 0, 100), ["durationMs"] = Math.Clamp(Number(mediaClock?.Attribute("dur")?.Value, 0), 0, 86400000), ["autoPlay"] = autoPlay, ["startMs"] = autoPlay ? Math.Clamp(start, 0, 86400000) : 0 });
        }
        return new JsonObject { ["media"] = mediaNodes, ["transition"] = new JsonObject { ["type"] = kind, ["direction"] = node?.Attribute("dir")?.Value ?? "l", ["orientation"] = node?.Attribute("orient")?.Value ?? "horz", ["durationMs"] = Math.Clamp(milliseconds, 0, 10000), ["advanceOnClick"] = transition?.Attribute("advClick")?.Value is not ("0" or "false"), ["advanceAfterMs"] = transition?.Attribute("advTm") is { } after ? Math.Clamp(Number(after.Value, 0), 0, 86400000) : null }, ["effects"] = effects, ["steps"] = step, ["warnings"] = new JsonArray(warnings.Select(n => n!.ToString()).Distinct().Take(100).Select(s => (JsonNode?)JsonValue.Create(s)).ToArray()) };
    }
    public static int Steps(JsonObject? playback) => (int)Number(playback?["steps"]?.ToString(), 0);
    public static double StepDuration(JsonObject? playback, int step) => Effects(playback).Where(e => N(e, "step") == step).Select(e => N(e, "startMs") + N(e, "durationMs", 500) * N(e, "repeat", 1) * (B(e, "autoReverse") ? 2 : 1)).DefaultIfEmpty(0).Max();
    public static IReadOnlyDictionary<string, SlideAnimationFrame> Evaluate(JsonObject? playback, double elapsedMs, IReadOnlyDictionary<int, double> stepStartTimes)
    {
        var frames = new Dictionary<string, SlideAnimationFrame>(StringComparer.Ordinal); var activeGroups = new Dictionary<string, string>(StringComparer.Ordinal); var effects = Effects(playback).ToArray();
        foreach (var target in effects.Where(e => S(e, "kind") != "media").GroupBy(e => S(e, "targetId"))) if (S(target.First(), "category") == "entr") frames[target.Key] = new(Opacity: 0);
        foreach (var effect in effects)
        {
            if (S(effect, "kind") == "media") continue;
            var target = S(effect, "targetId"); var step = (int)N(effect, "step");
            if (!stepStartTimes.TryGetValue(step, out var origin)) continue; var local = elapsedMs - origin - N(effect, "startMs"); if (local < 0) continue;
            var duration = Math.Max(1, N(effect, "durationMs", 500)); var reverse = B(effect, "autoReverse"); var cycle = duration * (reverse ? 2 : 1); var total = cycle * N(effect, "repeat", 1);
            var progress = local >= total ? reverse ? 0 : 1 : local % cycle / duration; if (progress > 1) progress = 2 - progress;
            progress = Ease(progress, N(effect, "accelerate"), N(effect, "decelerate")); var exit = S(effect, "category") == "exit";
            var frame = frames.GetValueOrDefault(target, new()); var group = S(effect, "groupId", S(effect, "id")); if (S(effect, "category") == "entr" && activeGroups.GetValueOrDefault(target) != group) frame = frame with { Opacity = 1 }; activeGroups[target] = group;
            var from = N(effect, "from"); var to = N(effect, "to", 1); var value = from + (to - from) * progress;
            frame = S(effect, "kind") switch
            {
                "appear" => frame with { Opacity = exit ? 0 : 1 },
                "fade" => frame with { Opacity = exit ? 1 - progress : progress },
                "wipe" => frame with { Reveal = exit ? 1 - progress : progress, Direction = S(effect, "direction", "left") },
                "opacity" => frame with { Opacity = Math.Clamp(value, 0, 1) },
                "x" => frame with { X = value }, "y" => frame with { Y = value },
                "rotate" => frame with { Rotation = frame.Rotation + value },
                "scale" => frame with { ScaleX = Lerp(N(effect, "fromX", 1), N(effect, "toX", 1), progress), ScaleY = Lerp(N(effect, "fromY", 1), N(effect, "toY", 1), progress) },
                "color" => frame with { Fill = Color(S(effect, "fromColor", "#FFFFFF"), S(effect, "toColor"), progress) }, _ => frame
            };
            if (S(effect, "kind") == "motion" && TryMotion(S(effect, "path"), progress, out var x, out var y)) frame = frame with { X = frame.X + x, Y = frame.Y + y };
            frames[target] = frame;
        }
        return frames;
    }
    private static IEnumerable<JsonObject> Effects(JsonObject? node) => (node?["effects"] as JsonArray)?.OfType<JsonObject>() ?? [];
    private static double Ease(double t, double a, double d)
    {
        a = Math.Clamp(a, 0, 1); d = Math.Clamp(d, 0, 1); if (a + d > 1) { var sum = a + d; a /= sum; d /= sum; } var velocity = 1 / (1 - (a + d) / 2);
        if (a > 0 && t < a) return velocity * t * t / (2 * a); if (d > 0 && t > 1 - d) return 1 - velocity * (1 - t) * (1 - t) / (2 * d); return velocity * (t - a / 2);
    }
    public static bool TryMotion(string path, double progress, out double x, out double y)
    {
        x = y = 0; if (path.Length > 16384) return false;
        var matches = Regex.Matches(path, @"[A-Za-z]|[-+]?(?:\d*\.\d+|\d+\.?\d*)(?:[eE][-+]?\d+)?", RegexOptions.CultureInvariant);
        var end = 0; foreach (Match match in matches) { if (path.AsSpan(end, match.Index - end).IndexOfAnyExcept(" \t\r\n,".AsSpan()) >= 0) return false; end = match.Index + match.Length; }
        if (path.AsSpan(end).IndexOfAnyExcept(" \t\r\n,".AsSpan()) >= 0) return false;
        var tokens = matches.Select(m => m.Value).ToArray(); if (tokens.Length == 0 || tokens[0] != "M" || tokens.Count(t => t == "M") != 1) return false;
        var points = new List<(double X, double Y)>(); var current = (X: 0d, Y: 0d); var first = current;
        try
        {
            for (var i = 0; i < tokens.Length;)
            {
                var command = tokens[i++]; if (command == "E") { if (i != tokens.Length) return false; break; } if (command == "Z") { points.Add(first); current = first; continue; }
                if (command is not ("M" or "L" or "C" or "Q")) return false;
                double Next() { if (i >= tokens.Length || !double.TryParse(tokens[i++], NumberStyles.Float, CultureInfo.InvariantCulture, out var value) || !double.IsFinite(value) || Math.Abs(value) > 100) throw new FormatException(); return value; }
                var a = (X: Next(), Y: Next());
                if (command is "M" or "L") { current = a; points.Add(a); if (command == "M") first = a; }
                else
                {
                    var b = (X: Next(), Y: Next()); var c = command == "C" ? (X: Next(), Y: Next()) : b; var origin = current;
                    for (var n = 1; n <= 32; n++) { var t = n / 32d; var u = 1 - t; points.Add(command == "C" ? (u * u * u * origin.X + 3 * u * u * t * a.X + 3 * u * t * t * b.X + t * t * t * c.X, u * u * u * origin.Y + 3 * u * u * t * a.Y + 3 * u * t * t * b.Y + t * t * t * c.Y) : (u * u * origin.X + 2 * u * t * a.X + t * t * b.X, u * u * origin.Y + 2 * u * t * a.Y + t * t * b.Y)); }
                    current = c;
                }
                if (points.Count > 10000) return false;
            }
        }
        catch (FormatException) { return false; }
        if (points.Count == 0) return false; if (points.Count == 1) { (x, y) = points[0]; return true; }
        var distances = points.Zip(points.Skip(1), (a, b) => Math.Sqrt((b.X - a.X) * (b.X - a.X) + (b.Y - a.Y) * (b.Y - a.Y))).ToArray(); var total = distances.Sum(); var target = Math.Clamp(progress, 0, 1) * total;
        for (var i = 0; i < distances.Length; i++) { if (target <= distances[i] || i == distances.Length - 1) { var amount = distances[i] == 0 ? 1 : target / distances[i]; x = Lerp(points[i].X, points[i + 1].X, amount); y = Lerp(points[i].Y, points[i + 1].Y, amount); return true; } target -= distances[i]; }
        return false;
    }
    private static string Direction(string filter) => filter.Contains("right", StringComparison.OrdinalIgnoreCase) ? "right" : filter.Contains("down", StringComparison.OrdinalIgnoreCase) ? "down" : filter.Contains("up", StringComparison.OrdinalIgnoreCase) ? "up" : "left";
    private static string? ReadColor(XElement? node) => node?.Element(A + "srgbClr")?.Attribute("val") is { } value ? "#" + value.Value : null;
    private static string Color(string from, string to, double progress)
    {
        if (!uint.TryParse(from.TrimStart('#'), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var a) || !uint.TryParse(to.TrimStart('#'), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var b)) return to;
        return "#" + ((int)Lerp((a >> 16) & 255, (b >> 16) & 255, progress)).ToString("X2", CultureInfo.InvariantCulture) + ((int)Lerp((a >> 8) & 255, (b >> 8) & 255, progress)).ToString("X2", CultureInfo.InvariantCulture) + ((int)Lerp(a & 255, b & 255, progress)).ToString("X2", CultureInfo.InvariantCulture);
    }
    private static double Lerp(double a, double b, double t) => a + (b - a) * t;
    private static double Number(string? value, double fallback) => double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var result) && double.IsFinite(result) ? result : fallback;
    private static bool True(XAttribute? value) => value?.Value is "1" or "true";
    private static double N(JsonObject node, string key, double fallback = 0) => Number(node[key]?.ToString(), fallback);
    private static string S(JsonObject node, string key, string fallback = "") => node[key]?.ToString() ?? fallback;
    private static bool B(JsonObject node, string key) => node[key]?.ToString() == "true";
}
