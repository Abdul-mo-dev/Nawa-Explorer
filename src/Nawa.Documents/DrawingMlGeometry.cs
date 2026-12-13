using System.Globalization;
using System.Reflection;
using System.Text;
using System.Text.Json.Nodes;
using System.Xml;
using System.Xml.Linq;

namespace Nawa.Documents;

/// <summary>Native DrawingML guide/path evaluation for the normative preset catalog and imported custom geometry.</summary>
/// <remarks>Definitions: ECMA-376 via Apache POI (Apache-2.0). Elliptical ray-angle treatment follows GenOffice custgeom.ts (Apache-2.0); see content/licenses and DrawingML/source.json.</remarks>
public static class DrawingMlGeometry
{
    private static readonly XNamespace A = "http://schemas.openxmlformats.org/drawingml/2006/main";
    private static readonly Lazy<IReadOnlyDictionary<string, XElement>> Definitions = new(LoadDefinitions);
    public static IReadOnlyList<string> PresetNames => Definitions.Value.Keys.Order(StringComparer.Ordinal).ToArray();

    /// <summary>Returns local pixel-space SVG paths. Each path retains its own fill mode and stroke flag.</summary>
    public static JsonArray Read(XElement geometry, double widthPixels, double heightPixels)
    {
        if (!double.IsFinite(widthPixels + heightPixels) || widthPixels <= 0 || heightPixels <= 0 || Math.Max(widthPixels, heightPixels) > 1_000_000) throw new ArgumentException("Shape dimensions must be positive, finite and bounded.");
        var preset = geometry.Name.LocalName == "prstGeom";
        XElement definition;
        if (preset)
        {
            var name = geometry.Attribute("prst")?.Value ?? "";
            if (!Definitions.Value.TryGetValue(name, out definition!)) throw new NotSupportedException("Unknown DrawingML preset: " + name);
        }
        else if (geometry.Name.LocalName == "custGeom") definition = geometry;
        else throw new ArgumentException("Supply DrawingML prstGeom or custGeom.");
        if (geometry.Descendants().Take(40_001).Count() > 40_000) throw new InvalidDataException("The custom shape contains too many elements.");
        var values = new Dictionary<string, double>(StringComparer.Ordinal) { ["w"] = widthPixels, ["h"] = heightPixels, ["l"] = 0, ["t"] = 0, ["r"] = widthPixels, ["b"] = heightPixels, ["hc"] = widthPixels / 2, ["vc"] = heightPixels / 2, ["ss"] = Math.Min(widthPixels, heightPixels), ["ls"] = Math.Max(widthPixels, heightPixels) };
        foreach (var denominator in new[] { 2, 3, 4, 5, 6, 8, 10, 12, 16, 32 })
        { values["wd" + denominator] = widthPixels / denominator; values["hd" + denominator] = heightPixels / denominator; values["ssd" + denominator] = Math.Min(widthPixels, heightPixels) / denominator; }
        double Resolve(string? token)
        {
            if (token is null || token.Length > 128) throw new InvalidDataException("Invalid DrawingML guide operand.");
            if (double.TryParse(token, NumberStyles.Float, CultureInfo.InvariantCulture, out var literal)) return Finite(literal);
            if (values.TryGetValue(token, out var value)) return value;
            var index = token.IndexOf("cd", StringComparison.Ordinal);
            if (index >= 0 && int.TryParse(token[(index + 2)..], out var denominator) && denominator > 0 && (index == 0 || int.TryParse(token[..index], out _)))
                return 21_600_000d * (index == 0 ? 1 : int.Parse(token[..index], CultureInfo.InvariantCulture)) / denominator;
            throw new InvalidDataException("Unknown DrawingML guide: " + token);
        }
        void Guides(XElement? list)
        {
            if (list is null) return;
            foreach (var guide in list.Elements(A + "gd"))
            {
                var name = guide.Attribute("name")?.Value ?? throw new InvalidDataException("Unnamed DrawingML guide.");
                if (name.Length > 128 || values.Count > 4096) throw new InvalidDataException("Too many DrawingML guides.");
                var formula = guide.Attribute("fmla")?.Value ?? "";
                if (formula.Length > 1024) throw new InvalidDataException("A DrawingML formula is too long.");
                var tokens = formula.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
                // The pinned normative circular-arrow definitions contain a redundant fourth
                // zero operand on a few '+-' guides. POI consumes the first three operands.
                // Accept that exact catalog quirk without relaxing imported custom formulas.
                if (preset && tokens.Length == 5 && tokens[0] == "+-" && tokens[4] == "0") tokens = tokens[..4];
                if (tokens.Length is < 2 or > 4) throw new InvalidDataException("Invalid DrawingML formula.");
                double V(int i) => i < tokens.Length ? Resolve(tokens[i]) : throw new InvalidDataException("Missing DrawingML operand.");
                double Angle(int i) => V(i) * Math.PI / 10_800_000;
                var result = tokens[0] switch
                {
                    "val" => V(1), "*/" => V(3) == 0 ? 0 : V(1) * V(2) / V(3), "+-" => V(1) + V(2) - V(3), "+/" => V(3) == 0 ? 0 : (V(1) + V(2)) / V(3),
                    "?:" => V(1) > 0 ? V(2) : V(3), "abs" => Math.Abs(V(1)), "min" => Math.Min(V(1), V(2)), "max" => Math.Max(V(1), V(2)),
                    "pin" => Math.Max(V(1), Math.Min(V(2), V(3))), "sqrt" => Math.Sqrt(Math.Max(0, V(1))), "mod" => Math.Sqrt(V(1) * V(1) + V(2) * V(2) + V(3) * V(3)),
                    "at2" => Math.Atan2(V(2), V(1)) * 10_800_000 / Math.PI, "sin" => V(1) * Math.Sin(Angle(2)), "cos" => V(1) * Math.Cos(Angle(2)), "tan" => V(1) * Math.Tan(Angle(2)),
                    "cat2" => V(1) * Math.Cos(Math.Atan2(V(3), V(2))), "sat2" => V(1) * Math.Sin(Math.Atan2(V(3), V(2))),
                    _ => throw new NotSupportedException("Unknown DrawingML formula operator: " + tokens[0])
                };
                values[name] = Finite(result);
            }
        }
        Guides(definition.Element(A + "avLst")); if (preset) Guides(geometry.Element(A + "avLst")); Guides(definition.Element(A + "gdLst"));
        var result = new JsonArray(); var budget = 0;
        foreach (var path in definition.Element(A + "pathLst")?.Elements(A + "path") ?? [])
        {
            if (result.Count >= 256) throw new InvalidDataException("Too many paths in this shape.");
            var coordinateWidth = path.Attribute("w") is { } w ? Resolve(w.Value) : widthPixels;
            var coordinateHeight = path.Attribute("h") is { } h ? Resolve(h.Value) : heightPixels;
            if (coordinateWidth <= 0 || coordinateHeight <= 0) throw new InvalidDataException("DrawingML path coordinates must have a positive extent.");
            var scaleX = widthPixels / coordinateWidth; var scaleY = heightPixels / coordinateHeight;
            var data = new StringBuilder(); double x = 0, y = 0, startX = 0, startY = 0;
            void Emit(char command, params double[] points)
            {
                if (++budget > 32_768) throw new InvalidDataException("The shape has too many drawing commands.");
                data.Append(command);
                for (var i = 0; i < points.Length; i++) { if (i > 0) data.Append(' '); data.Append(Finite(points[i] * (i % 2 == 0 ? scaleX : scaleY)).ToString("0.#####", CultureInfo.InvariantCulture)); }
                data.Append(' ');
                if (points.Length > 0) { x = points[^2]; y = points[^1]; }
                if (command == 'M') { startX = x; startY = y; }
                if (command == 'Z') { x = startX; y = startY; }
            }
            foreach (var command in path.Elements())
            {
                if (command.Name.LocalName == "close") { Emit('Z'); continue; }
                if (command.Name.LocalName == "arcTo")
                {
                    var rx = Math.Abs(Resolve(command.Attribute("wR")?.Value)); var ry = Math.Abs(Resolve(command.Attribute("hR")?.Value));
                    var ray = Resolve(command.Attribute("stAng")?.Value) * Math.PI / 10_800_000;
                    var sweepRay = Resolve(command.Attribute("swAng")?.Value) * Math.PI / 10_800_000;
                    if (rx == 0 || ry == 0 || sweepRay == 0) continue;
                    static double Parametric(double angle, double rx, double ry)
                    { var value = Math.Atan2(Math.Sin(angle) * rx, Math.Cos(angle) * ry); return value + Math.Tau * Math.Round((angle - value) / Math.Tau); }
                    var start = Parametric(ray, rx, ry); var sweep = Parametric(ray + sweepRay, rx, ry) - start;
                    sweep += Math.Tau * Math.Round((sweepRay - sweep) / Math.Tau);
                    if (Math.Abs(sweep) > Math.Tau) sweep = Math.Sign(sweep) * (Math.Tau + Math.Abs(sweep) % Math.Tau);
                    var centerX = x - rx * Math.Cos(start); var centerY = y - ry * Math.Sin(start);
                    var segments = Math.Max(1, (int)Math.Ceiling(Math.Abs(sweep) / (Math.PI / 2))); var step = sweep / segments; var k = 4d / 3 * Math.Tan(step / 4);
                    for (var i = 0; i < segments; i++)
                    {
                        var first = start + i * step; var last = first + step;
                        var x1 = centerX + rx * Math.Cos(first); var y1 = centerY + ry * Math.Sin(first); var x2 = centerX + rx * Math.Cos(last); var y2 = centerY + ry * Math.Sin(last);
                        Emit('C', x1 - k * rx * Math.Sin(first), y1 + k * ry * Math.Cos(first), x2 + k * rx * Math.Sin(last), y2 - k * ry * Math.Cos(last), x2, y2);
                    }
                    continue;
                }
                var points = command.Elements(A + "pt").SelectMany(point => new[] { Resolve(point.Attribute("x")?.Value), Resolve(point.Attribute("y")?.Value) }).ToArray();
                var (symbol, count) = command.Name.LocalName switch { "moveTo" => ('M', 2), "lnTo" => ('L', 2), "quadBezTo" => ('Q', 4), "cubicBezTo" => ('C', 6), _ => throw new NotSupportedException("Unsupported DrawingML path command: " + command.Name.LocalName) };
                if (points.Length != count) throw new InvalidDataException("Invalid point count for DrawingML path command."); Emit(symbol, points);
            }
            if (data.Length > 0) result.Add(new JsonObject { ["data"] = data.ToString().TrimEnd(), ["fill"] = path.Attribute("fill")?.Value ?? "norm", ["stroke"] = path.Attribute("stroke")?.Value is not ("0" or "false"), ["width"] = widthPixels, ["height"] = heightPixels });
        }
        return result;
    }
    private static double Finite(double value) => double.IsFinite(value) && Math.Abs(value) <= 1e14 ? value : throw new InvalidDataException("DrawingML geometry exceeds its numeric bounds.");
    private static IReadOnlyDictionary<string, XElement> LoadDefinitions()
    {
        using var source = Assembly.GetExecutingAssembly().GetManifestResourceStream("Nawa.Documents.DrawingML.presetShapeDefinitions.xml") ?? throw new InvalidDataException("The native DrawingML preset catalog is missing.");
        using var reader = XmlReader.Create(source, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = 2_000_000 });
        var root = XDocument.Load(reader).Root ?? throw new InvalidDataException("Empty DrawingML catalog.");
        return root.Elements().ToDictionary(element => element.Name.LocalName, element => element, StringComparer.Ordinal);
    }
}
