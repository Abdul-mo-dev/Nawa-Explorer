using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace Nawa.Documents;

/// <summary>Native chart authoring writes ordinary DrawingML parts, preserving all unrelated package payloads.</summary>
internal static partial class SpreadsheetCharts
{
    private static readonly XNamespace S = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
    private static readonly XNamespace C = "http://schemas.openxmlformats.org/drawingml/2006/chart";
    private static readonly XNamespace A = "http://schemas.openxmlformats.org/drawingml/2006/main";
    private static readonly XNamespace D = "http://schemas.openxmlformats.org/drawingml/2006/spreadsheetDrawing";
    private static readonly XNamespace R = ArchivePackage.RelationshipIds;
    internal static void Create(ArchivePackage package, string main, XDocument workbook, XElement sheet, JsonObject args)
    {
        var type = args.Text("type", "column"); if (!OfficeChartWriter.Types.Contains(type, StringComparer.Ordinal)) throw new ArgumentException("Choose a supported Office chart type.");
        var bounds = Bounds(args.Required("range", 50)); var headers = args.Flag("headers", true); var start = bounds.R1 + (headers ? 1 : 0);
        if (bounds.C2 <= bounds.C1 || bounds.R2 < start || bounds.R2 - start + 1 > 10000 || bounds.C2 - bounds.C1 > 20) throw new ArgumentException("A chart needs a category/X column and 1–20 numeric columns, with up to 10000 data rows.");
        if (type == "bubble" && (bounds.C2 - bounds.C1) % 2 != 0) throw new ArgumentException("A bubble chart uses an X column followed by Y/size column pairs.");
        var name = sheet.Attribute("name")!.Value; var prefix = SpreadsheetReferences.QuoteSheet(name) + "!"; var folder = main[..(main.LastIndexOf('/') + 1)];
        string Range(int column, int first, int last) => prefix + "$" + SpreadsheetDocumentFormat.ColumnName(column) + "$" + first + (first == last ? "" : ":$" + SpreadsheetDocumentFormat.ColumnName(column) + "$" + last);
        var input = (JsonObject)args.DeepClone(); input["date1904"] = workbook.Root?.Element(S + "workbookPr")?.Attribute("date1904")?.Value is "1" or "true";
        input["categories"] = new JsonArray(Enumerable.Range(0, bounds.R2 - start + 1).Select(i => (JsonNode?)JsonValue.Create(i + 1)).ToArray());
        var rows = new JsonArray();
        for (var column = bounds.C1 + 1; column <= (type == "pie" ? bounds.C1 + 1 : bounds.C2); column += type == "bubble" ? 2 : 1)
            rows.Add(new JsonObject { ["name"] = SpreadsheetDocumentFormat.ColumnName(column), ["nameFormula"] = headers ? Range(column, bounds.R1, bounds.R1) : "", ["categoryFormula"] = Range(bounds.C1, start, bounds.R2), ["formula"] = Range(column, start, bounds.R2), ["bubbleSizeFormula"] = type == "bubble" ? Range(column + 1, start, bounds.R2) : "", ["type"] = type == "combo" ? column == bounds.C1 + 1 ? "column" : "line" : type });
        input["series"] = rows; var chart = OfficeChartWriter.Create(input); var title = args.Text("title", "Chart");
        var chartPart = folder + "charts/nawa-" + Guid.NewGuid().ToString("N") + ".xml"; package.SetXml(chartPart, chart); package.AddContentType(chartPart, "application/vnd.openxmlformats-officedocument.drawingml.chart+xml");
        var sheetPart = package.RelatedPart(main, sheet.Attribute(R + "id")!.Value); var xml = package.Xml(sheetPart); var drawingReference = xml.Root!.Element(S + "drawing"); string drawingPart; XDocument drawing;
        if (drawingReference is null)
        {
            drawingPart = folder + "drawings/nawa-" + Guid.NewGuid().ToString("N") + ".xml"; drawing = new XDocument(new XElement(D + "wsDr", new XAttribute(XNamespace.Xmlns + "xdr", D), new XAttribute(XNamespace.Xmlns + "a", A)));
            var rid = "rNawaDrawing" + Guid.NewGuid().ToString("N"); package.AddRelationship(sheetPart, rid, R.NamespaceName + "/drawing", "/" + drawingPart);
            drawingReference = new XElement(S + "drawing", new XAttribute(R + "id", rid)); var next = xml.Root.Elements().FirstOrDefault(x => x.Name.LocalName is "legacyDrawing" or "legacyDrawingHF" or "picture" or "oleObjects" or "controls" or "webPublishItems" or "tableParts" or "extLst"); if (next is null) xml.Root.Add(drawingReference); else next.AddBeforeSelf(drawingReference);
            package.AddContentType(drawingPart, "application/vnd.openxmlformats-officedocument.drawing+xml");
        }
        else { drawingPart = package.RelatedPart(sheetPart, drawingReference.Attribute(R + "id")!.Value); drawing = package.Xml(drawingPart); }
        var chartRid = "rNawaChart" + Guid.NewGuid().ToString("N"); package.AddRelationship(drawingPart, chartRid, R.NamespaceName + "/chart", "/" + chartPart);
        var anchor = args.Text("anchor", SpreadsheetDocumentFormat.ColumnName(Math.Min(16376, bounds.C2 + 2)) + bounds.R1); var position = SpreadsheetDocumentFormat.ParseAddress(anchor.ToUpperInvariant());
        var frameId = drawing.Descendants().Where(x => x.Name.LocalName == "cNvPr").Select(x => (uint?)x.Attribute("id") ?? 0).DefaultIfEmpty(0u).Max() + 1;
        XElement Marker(string which, int col, int row) => new(D + which, new XElement(D + "col", col), new XElement(D + "colOff", 0), new XElement(D + "row", row), new XElement(D + "rowOff", 0));
        drawing.Root!.Add(new XElement(D + "twoCellAnchor", Marker("from", position.Column - 1, (int)position.Row - 1), Marker("to", Math.Min(16383, position.Column + 7), Math.Min(1048575, (int)position.Row + 14)),
            new XElement(D + "graphicFrame", new XAttribute("macro", ""), new XElement(D + "nvGraphicFramePr", new XElement(D + "cNvPr", new XAttribute("id", frameId), new XAttribute("name", title)), new XElement(D + "cNvGraphicFramePr")), new XElement(D + "xfrm", new XElement(A + "off", new XAttribute("x", 0), new XAttribute("y", 0)), new XElement(A + "ext", new XAttribute("cx", 0), new XAttribute("cy", 0))), new XElement(A + "graphic", new XElement(A + "graphicData", new XAttribute("uri", C), new XElement(C + "chart", new XAttribute(R + "id", chartRid))))), new XElement(D + "clientData")));
        package.SetXml(drawingPart, drawing); package.SetXml(sheetPart, xml);
    }
    internal static void Delete(ArchivePackage package, string worksheet, string chartId)
    {
        var sheet = package.Xml(worksheet); var reference = sheet.Root?.Element(S + "drawing"); if (reference is null) throw new ArgumentException("This sheet has no charts.");
        var drawingPart = package.RelatedPart(worksheet, reference.Attribute(R + "id")!.Value); var drawing = package.Xml(drawingPart);
        var relation = package.Xml(ArchivePackage.RelationshipsPart(drawingPart)); var target = relation.Root!.Elements().FirstOrDefault(x => x.Attribute("Type")?.Value.EndsWith("/chart", StringComparison.Ordinal) == true && ArchivePackage.ResolvePart(drawingPart, x.Attribute("Target")!.Value) == chartId) ?? throw new ArgumentException("Choose an existing chart ID.");
        var rid = target.Attribute("Id")!.Value; var node = drawing.Descendants(C + "chart").FirstOrDefault(x => x.Attribute(R + "id")?.Value == rid) ?? throw new InvalidDataException("The chart anchor is missing.");
        var anchor = node.Ancestors().First(x => x.Name.Namespace == D && x.Name.LocalName.EndsWith("Anchor", StringComparison.Ordinal));
        if (anchor.Descendants(D + "grpSp").Any() || anchor.Descendants(D + "graphicFrame").Count() != 1) throw new DocumentOperationException("GROUPED_DRAWING", "Separate this chart from its grouped drawing before deleting it, so other objects are retained.");
        anchor.Remove(); target.Remove();
        package.Remove(chartId); package.Remove(ArchivePackage.RelationshipsPart(chartId)); var types = package.Xml("[Content_Types].xml"); types.Root!.Elements().Where(x => x.Attribute("PartName")?.Value == "/" + chartId).Remove(); package.SetXml("[Content_Types].xml", types);
        package.SetXml(drawingPart, drawing); package.SetXml(ArchivePackage.RelationshipsPart(drawingPart), relation);
    }
    internal static JsonArray Read(ArchivePackage package, string worksheet)
    {
        var result = new JsonArray(); var sheet = package.Xml(worksheet); var reference = sheet.Root?.Element(S + "drawing"); if (reference is null) return result;
        var drawingPart = package.RelatedPart(worksheet, reference.Attribute(R + "id")!.Value); var drawing = package.Xml(drawingPart);
        foreach (var node in drawing.Descendants().Where(n => n.Name.LocalName == "chart" && n.Attribute(R + "id") is not null))
        {
            var part = package.RelatedPart(drawingPart, node.Attribute(R + "id")!.Value);
            var model = OfficeChartReader.Read(package.Xml(part), SpreadsheetTheme.Read(package, package.MainPart()), hiddenPoints: formula => HiddenSourcePoints(package, formula)); model["id"] = part;
            var anchor = node.Ancestors().FirstOrDefault(n => n.Name.Namespace == D && n.Name.LocalName.EndsWith("Anchor", StringComparison.Ordinal));
            if (anchor is not null) model["anchor"] = new JsonObject { ["column"] = (int?)anchor.Element(D + "from")?.Element(D + "col") ?? 0, ["row"] = (int?)anchor.Element(D + "from")?.Element(D + "row") ?? 0 };
            if (anchor is not null) { SpreadsheetDrawingGeometry.Read(anchor, model); model["positionEditable"] = !anchor.Descendants(D + "grpSp").Any() && anchor.Descendants(D + "graphicFrame").Count() == 1; }
            result.Add(model);
        }
        return result;
    }
    private static IEnumerable<int> HiddenSourcePoints(ArchivePackage package, string formula)
    {
        var match = SourceReference().Match(formula); if (!match.Success) yield break;
        var main = package.MainPart(); var name = SpreadsheetReferences.SheetName(match.Groups["sheet"].Value);
        var sheet = package.Xml(main).Descendants(S + "sheet").FirstOrDefault(s => string.Equals(s.Attribute("name")?.Value, name, StringComparison.OrdinalIgnoreCase)); if (sheet is null) yield break;
        var bounds = Bounds(match.Groups["range"].Value); if ((long)(bounds.R2 - bounds.R1 + 1) * (bounds.C2 - bounds.C1 + 1) > 10000) yield break;
        var xml = package.Xml(package.RelatedPart(main, sheet.Attribute(R + "id")!.Value));
        var hiddenRows = xml.Descendants(S + "row").Where(r => r.Attribute("hidden")?.Value is "1" or "true").Select(r => (int?)r.Attribute("r") ?? 0).ToHashSet();
        var hiddenColumns = xml.Descendants(S + "col").Where(c => c.Attribute("hidden")?.Value is "1" or "true").Select(c => (First: (int?)c.Attribute("min") ?? 0, Last: (int?)c.Attribute("max") ?? 0)).ToArray();
        var index = 0; for (var row = bounds.R1; row <= bounds.R2; row++) for (var column = bounds.C1; column <= bounds.C2; column++, index++) if (hiddenRows.Contains(row) || hiddenColumns.Any(c => column >= c.First && column <= c.Last)) yield return index;
    }
    private static string?[] CachedPoints(XElement? source)
    {
        if (source is null) return [];
        var points = source.Descendants(C + "pt").Where(p => (int?)p.Attribute("idx") is >= 0 and < 10000).ToArray();
        var count = Math.Clamp(Math.Max((int?)source.Descendants(C + "ptCount").FirstOrDefault()?.Attribute("val") ?? 0, points.Select(p => (int?)p.Attribute("idx") ?? 0).DefaultIfEmpty(-1).Max() + 1), 0, 10000);
        var result = new string?[count]; foreach (var point in points) result[(int)point.Attribute("idx")!] = point.Element(C + "v")?.Value; return result;
    }
    internal static void RefreshCaches(ArchivePackage package, string main, XDocument workbook, SpreadsheetCalculation.Result calculation)
    {
        var chartParts = package.Names.Where(x => x.Contains("/charts/", StringComparison.Ordinal) && x.EndsWith(".xml", StringComparison.Ordinal)).ToArray();
        if (chartParts.Length == 0) return;
        var sheets = workbook.Descendants(S + "sheet").ToDictionary(x => x.Attribute("name")!.Value, x => x.Attribute("sheetId")!.Value, StringComparer.OrdinalIgnoreCase);
        var styles = new SpreadsheetStyles(package, main);
        var sourceStyles = workbook.Descendants(S + "sheet").ToDictionary(s => s.Attribute("sheetId")!.Value,
            s => package.Xml(package.RelatedPart(main, s.Attribute(R + "id")!.Value)).Descendants(S + "c").ToDictionary(c => c.Attribute("r")!.Value, c => (int?)c.Attribute("s") ?? 0, StringComparer.OrdinalIgnoreCase));
        var date1904 = workbook.Root?.Element(S + "workbookPr")?.Attribute("date1904")?.Value is "1" or "true";
        foreach (var part in chartParts)
        {
            var xml = package.Xml(part); var changed = false;
            foreach (var reference in xml.Descendants().Where(x => x.Name == C + "strRef" || x.Name == C + "numRef").ToArray())
            {
                var formula = reference.Element(C + "f")?.Value; if (formula is null) continue; var match = SourceReference().Match(formula); if (!match.Success) continue;
                var name = SpreadsheetReferences.SheetName(match.Groups["sheet"].Value); if (!sheets.TryGetValue(name, out var id)) continue;
                var bounds = Bounds(match.Groups["range"].Value); if ((long)(bounds.R2 - bounds.R1 + 1) * (bounds.C2 - bounds.C1 + 1) > 10000) continue;
                var numeric = reference.Name == C + "numRef"; var cacheName = C + (numeric ? "numCache" : "strCache"); var numberFormat = reference.Element(cacheName)?.Element(C + "formatCode")?.Value ?? "General"; reference.Element(cacheName)?.Remove(); var cache = new XElement(cacheName); if (numeric) cache.Add(new XElement(C + "formatCode", numberFormat));
                var points = new List<XElement>(); var index = 0;
                for (var row = bounds.R1; row <= bounds.R2; row++) for (var col = bounds.C1; col <= bounds.C2; col++, index++)
                {
                    var value = calculation.Cells.GetValueOrDefault((id, SpreadsheetDocumentFormat.ColumnName(col) + row))?.Value;
                    if (numeric && !double.TryParse(value?.ToString(), NumberStyles.Float, CultureInfo.InvariantCulture, out _)) continue;
                    var address = SpreadsheetDocumentFormat.ColumnName(col) + row;
                    var cell = calculation.Cells.GetValueOrDefault((id, address));
                    var cellFormat = styles.NumberFormat(sourceStyles[id].GetValueOrDefault(address));
                    if (numeric && numberFormat == "General" && cellFormat != "General") { numberFormat = cellFormat; cache.Element(C + "formatCode")!.Value = numberFormat; }
                    var label = numeric ? value?.ToString() ?? "" : cell?.Formatted ?? "";
                    if (!numeric && cell?.Type == "n" && double.TryParse(value?.ToString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var number))
                    {
                        var format = new ExcelNumberFormat.NumberFormat(cellFormat);
                        label = format.Format(number + (date1904 && format.IsDateTimeFormat ? 1462 : 0), CultureInfo.InvariantCulture);
                    }
                    points.Add(new XElement(C + "pt", new XAttribute("idx", index), new XElement(C + "v", label)));
                }
                cache.Add(new XElement(C + "ptCount", new XAttribute("val", index))); cache.Add(points); reference.Add(cache); changed = true;
            }
            if (changed)
            {
                var date = xml.Root?.Element(C + "date1904");
                if (date is null && xml.Root?.Name.Namespace == C) { date = new XElement(C + "date1904"); xml.Root.AddFirst(date); }
                date?.SetAttributeValue("val", date1904 ? "1" : "0"); package.SetXml(part, xml);
            }
        }
    }
    [GeneratedRegex(@"^(?<sheet>'(?:[^']|'')+'|[^!]+)!(?<range>\$?[A-Za-z]{1,3}\$?[1-9][0-9]*(?::\$?[A-Za-z]{1,3}\$?[1-9][0-9]*)?)$", RegexOptions.CultureInvariant)] private static partial Regex SourceReference();
    private static (int C1, int R1, int C2, int R2) Bounds(string range)
    {
        var ends = range.Replace("$", "", StringComparison.Ordinal).ToUpperInvariant().Split(':'); if (ends.Length is < 1 or > 2) throw new ArgumentException("Use an A1 range.");
        var a = SpreadsheetDocumentFormat.ParseAddress(ends[0]); var b = SpreadsheetDocumentFormat.ParseAddress(ends[^1]); if (a.Column > b.Column || a.Row > b.Row) throw new ArgumentException("Use an ordered rectangular range."); return (a.Column, (int)a.Row, b.Column, (int)b.Row);
    }
}
