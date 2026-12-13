using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using HtmlAgilityPack;

namespace Nawa.Documents;

/// <summary>Bounded HTML table interchange; formulas are only trusted from the native cell payload.</summary>
public static class SpreadsheetClipboardCodec
{
    public static JsonObject? FromHtml(string html)
    {
        if (html.Length > 8_000_000) throw new ArgumentException("Clipboard HTML exceeds 8 MB.");
        var document = new HtmlDocument(); document.LoadHtml(html);
        var table = document.DocumentNode.SelectSingleNode("//table"); if (table is null) return null;
        var classes = ReadStyles(document);
        var cells = new JsonArray(); var merges = new JsonArray(); var occupied = new HashSet<(int Row, int Column)>(); var row = 0; var columns = 0;
        foreach (var tr in table.Descendants("tr").Where(tr => tr.Ancestors("table").FirstOrDefault() == table))
        {
            var column = 0;
            foreach (var node in tr.ChildNodes.Where(n => n.Name is "td" or "th"))
            {
                while (occupied.Contains((row, column))) column++;
                var rowSpan = Math.Clamp(node.GetAttributeValue("rowspan", 1), 1, 10000); var colSpan = Math.Clamp(node.GetAttributeValue("colspan", 1), 1, 10000);
                if ((long)(row + rowSpan) * (column + colSpan) > 10000) throw new ArgumentException("Paste up to 10000 cells at once.");
                var clone = node.CloneNode(true);
                foreach (var unsafeNode in clone.Descendants().Where(n => n.Name is "script" or "style" or "iframe" or "object").ToArray()) unsafeNode.Remove();
                foreach (var br in clone.Descendants("br").ToArray()) br.ParentNode.ReplaceChild(HtmlNode.CreateNode("<span>\n</span>"), br);
                var text = HtmlEntity.DeEntitize(clone.InnerText).Replace('\u00a0', ' ').Trim('\r', '\n');
                var format = Format(node, classes); var value = SpreadsheetDelimited.Typed(text);
                if (double.TryParse(node.GetAttributeValue("x:num", ""), NumberStyles.Float, CultureInfo.InvariantCulture, out var numeric) && double.IsFinite(numeric)) value = JsonValue.Create(numeric)!;
                cells.Add(new JsonObject { ["row"] = row, ["column"] = column, ["value"] = value, ["format"] = format });
                for (var r = row; r < row + rowSpan; r++) for (var c = column; c < column + colSpan; c++)
                {
                    occupied.Add((r, c));
                    if (r != row || c != column) cells.Add(new JsonObject { ["row"] = r, ["column"] = c, ["value"] = null, ["format"] = format.DeepClone() });
                }
                if (rowSpan > 1 || colSpan > 1) merges.Add(new JsonObject { ["row"] = row, ["column"] = column, ["rowSpan"] = rowSpan, ["columnSpan"] = colSpan });
                column += colSpan; columns = Math.Max(columns, column);
            }
            row++; if (row > 10000) throw new ArgumentException("Paste up to 10000 rows.");
        }
        if (cells.Count == 0) return null;
        var rows = Math.Max(row, occupied.Count == 0 ? 0 : occupied.Max(c => c.Row) + 1);
        if ((long)rows * columns > 10000) throw new ArgumentException("Paste up to 10000 cells at once.");
        for (var r = 0; r < rows; r++) for (var c = 0; c < columns; c++) if (!occupied.Contains((r, c))) cells.Add(new JsonObject { ["row"] = r, ["column"] = c, ["value"] = null, ["format"] = new JsonObject() });
        return new JsonObject { ["version"] = 1, ["rows"] = rows, ["columns"] = columns, ["cells"] = cells, ["merges"] = merges };
    }
    private static Dictionary<string, string> ReadStyles(HtmlDocument document)
    {
        var rules = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var style in document.DocumentNode.Descendants("style"))
        {
            var css = style.InnerText.Replace("<!--", "", StringComparison.Ordinal).Replace("-->", "", StringComparison.Ordinal);
            foreach (Match rule in Regex.Matches(css, @"([^{}]+)\{([^{}]*)\}", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1)))
                foreach (var name in rule.Groups[1].Value.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
                    if (name.Length <= 100 && Regex.IsMatch(name, @"^(?:[a-zA-Z]+)?(?:\.[a-zA-Z_][\w-]*)?$", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1)))
                    { if (rules.Count > 2000) throw new ArgumentException("Clipboard HTML contains too many style rules."); rules[name] = rules.GetValueOrDefault(name, "") + ";" + rule.Groups[2].Value; }
        }
        return rules;
    }
    private static JsonObject Format(HtmlNode node, IReadOnlyDictionary<string, string> classes)
    {
        var styles = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        void Apply(string css)
        {
            foreach (var declaration in css.Split(';')) { var split = declaration.IndexOf(':'); if (split > 0) styles[declaration[..split].Trim()] = declaration[(split + 1)..].Trim(); }
        }
        foreach (var ancestor in node.Ancestors().Reverse().Append(node))
        {
            if (classes.TryGetValue(ancestor.Name, out var element)) Apply(element);
            foreach (var name in ancestor.GetAttributeValue("class", "").Split(' ', StringSplitOptions.RemoveEmptyEntries))
            { if (classes.TryGetValue("." + name, out var shared)) Apply(shared); if (classes.TryGetValue(ancestor.Name + "." + name, out var specific)) Apply(specific); }
            Apply(ancestor.GetAttributeValue("style", ""));
        }
        var format = new JsonObject();
        if (node.Name == "th" || node.Descendants("b").Any() || node.Descendants("strong").Any() || styles.GetValueOrDefault("font-weight") is "bold" or "bolder" || int.TryParse(styles.GetValueOrDefault("font-weight"), out var weight) && weight >= 600) format["bold"] = true;
        if (node.Descendants("i").Any() || node.Descendants("em").Any() || styles.GetValueOrDefault("font-style") == "italic") format["italic"] = true;
        if (node.Descendants("u").Any() || styles.GetValueOrDefault("text-decoration")?.Contains("underline", StringComparison.OrdinalIgnoreCase) == true) format["underline"] = true;
        if (node.Descendants("s").Any() || styles.GetValueOrDefault("text-decoration")?.Contains("line-through", StringComparison.OrdinalIgnoreCase) == true) format["strike"] = true;
        if (styles.TryGetValue("font-family", out var family) && family.Split(',')[0].Trim().Trim('\'', '"') is { Length: > 0 and <= 100 } font) format["fontFamily"] = font;
        if (styles.TryGetValue("font-size", out var rawSize))
        {
            var match = Regex.Match(rawSize, @"^([0-9.]+)(px|pt)?$", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
            if (match.Success && double.TryParse(match.Groups[1].Value, CultureInfo.InvariantCulture, out var size)) format["fontSize"] = Math.Clamp(size * (match.Groups[2].Value == "px" ? .75 : 1), 1, 409);
        }
        if (CssColor(styles.GetValueOrDefault("color")) is { } ink) format["foreground"] = ink;
        if (CssColor(styles.GetValueOrDefault("background-color") ?? node.GetAttributeValue("bgcolor", "")) is { } fill) format["background"] = fill;
        var alignment = styles.GetValueOrDefault("text-align") ?? node.GetAttributeValue("align", "");
        if (alignment is "left" or "center" or "right" or "justify") format["horizontalAlignment"] = alignment;
        var vertical = styles.GetValueOrDefault("vertical-align"); if (vertical is "top" or "middle" or "bottom") format["verticalAlignment"] = vertical == "middle" ? "center" : vertical;
        if (styles.GetValueOrDefault("white-space") is "normal" or "pre-wrap") format["wrapText"] = true;
        if (styles.GetValueOrDefault("mso-number-format") is { Length: > 0 and <= 255 } number) format["numberFormat"] = number.Trim('"', '\'').Replace("\\", "", StringComparison.Ordinal);
        var borders = new JsonObject();
        foreach (var edge in new[] { "left", "right", "top", "bottom" })
        {
            var css = styles.GetValueOrDefault("border-" + edge) ?? styles.GetValueOrDefault("border"); if (string.IsNullOrEmpty(css)) continue;
            var type = css.Contains("double", StringComparison.OrdinalIgnoreCase) ? "double" : css.Contains("dashed", StringComparison.OrdinalIgnoreCase) ? "dashed" : css.Contains("dotted", StringComparison.OrdinalIgnoreCase) ? "dotted" : css.Contains("none", StringComparison.OrdinalIgnoreCase) ? "none" : "thin";
            var color = Regex.Match(css, @"#[0-9a-fA-F]{3,6}\b|rgb\([^)]*\)|\b(?:black|white|red|green|blue|yellow)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
            borders[edge] = new JsonObject { ["style"] = type, ["color"] = CssColor(color.Value) ?? "#808080" };
        }
        if (borders.Count > 0) format["borders"] = borders;
        return format;
    }
    private static string? CssColor(string? color)
    {
        if (string.IsNullOrWhiteSpace(color)) return null; color = color.Trim();
        if (Regex.IsMatch(color, "^#[0-9a-fA-F]{6}$", RegexOptions.CultureInvariant)) return color.ToUpperInvariant();
        if (Regex.IsMatch(color, "^#[0-9a-fA-F]{3}$", RegexOptions.CultureInvariant)) return "#" + string.Concat(color[1..].Select(c => new string(c, 2))).ToUpperInvariant();
        var match = Regex.Match(color, @"^rgb\(\s*([0-9]{1,3})\s*,\s*([0-9]{1,3})\s*,\s*([0-9]{1,3})\s*\)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
        if (match.Success) return "#" + string.Concat(Enumerable.Range(1, 3).Select(i => Math.Clamp(int.Parse(match.Groups[i].Value, CultureInfo.InvariantCulture), 0, 255).ToString("X2", CultureInfo.InvariantCulture)));
        return color.ToLowerInvariant() switch { "black" => "#000000", "white" => "#FFFFFF", "red" => "#FF0000", "green" => "#008000", "blue" => "#0000FF", "yellow" => "#FFFF00", _ => null };
    }
    public static string ToHtml(JsonObject payload)
    {
        var rows = payload["rows"]?.GetValue<int>() ?? 0; var columns = payload["columns"]?.GetValue<int>() ?? 0;
        if (rows < 1 || columns < 1 || (long)rows * columns > 100000) throw new ArgumentException("The clipboard range is too large.");
        var map = (payload["cells"] as JsonArray ?? []).OfType<JsonObject>().ToDictionary(c => (c["row"]!.GetValue<int>(), c["column"]!.GetValue<int>()));
        var merges = new Dictionary<(int Row, int Column), (int Rows, int Columns)>(); var covered = new HashSet<(int Row, int Column)>();
        foreach (var merge in (payload["merges"] as JsonArray ?? []).OfType<JsonObject>())
        {
            var row = merge["row"]!.GetValue<int>(); var column = merge["column"]!.GetValue<int>(); var height = merge["rowSpan"]!.GetValue<int>(); var width = merge["columnSpan"]!.GetValue<int>();
            if (row < 0 || column < 0 || height < 1 || width < 1 || row + (long)height > rows || column + (long)width > columns) throw new ArgumentException("Invalid merged clipboard range.");
            merges[(row, column)] = (height, width);
            for (var r = row; r < row + height; r++) for (var c = column; c < column + width; c++) if (r != row || c != column) covered.Add((r, c));
        }
        var html = new StringBuilder("<table>");
        for (var r = 0; r < rows; r++)
        {
            html.Append("<tr>");
            for (var c = 0; c < columns; c++)
            {
                if (covered.Contains((r, c))) continue;
                var value = map.GetValueOrDefault((r, c)); var format = value?["format"] as JsonObject; var css = new StringBuilder();
                foreach (var pair in new[] { ("fontFamily", "font-family"), ("foreground", "color"), ("background", "background-color"), ("horizontalAlignment", "text-align") }) if (format?[pair.Item1] is { } text) css.Append(pair.Item2).Append(':').Append(text.ToString().Replace(";", "", StringComparison.Ordinal)).Append(';');
                if (format?["fontSize"] is { } size) css.Append("font-size:").Append(size).Append("pt;");
                if (format?["bold"]?.ToString() == "true") css.Append("font-weight:bold;");
                if (format?["italic"]?.ToString() == "true") css.Append("font-style:italic;");
                if (format?["underline"]?.ToString() == "true") css.Append("text-decoration:underline;");
                html.Append("<td"); if (merges.TryGetValue((r, c), out var merge)) html.Append(" rowspan=\"").Append(merge.Rows).Append("\" colspan=\"").Append(merge.Columns).Append('"');
                html.Append(" style=\"").Append(WebUtility.HtmlEncode(css.ToString())).Append("\">")
                    .Append(WebUtility.HtmlEncode(value?["display"]?.ToString() ?? value?["value"]?.ToString() ?? "").Replace("\n", "<br>", StringComparison.Ordinal)).Append("</td>");
            }
            html.Append("</tr>");
        }
        return html.Append("</table>").ToString();
    }
}
