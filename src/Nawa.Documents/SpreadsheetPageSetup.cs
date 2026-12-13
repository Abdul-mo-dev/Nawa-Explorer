using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace Nawa.Documents;

internal sealed partial class SpreadsheetDocumentFormat
{
    private static JsonObject? ReadPrintSettings(XDocument workbook, XElement sheet, XDocument xml)
    {
        var index = Sheets(workbook).ToList().IndexOf(sheet); var name = sheet.Attribute("name")!.Value;
        var definitions = workbook.Descendants(Sn + "definedName").Where(n => (int?)n.Attribute("localSheetId") == index).ToArray();
        var area = definitions.FirstOrDefault(n => n.Attribute("name")?.Value == "_xlnm.Print_Area")?.Value;
        var titles = definitions.FirstOrDefault(n => n.Attribute("name")?.Value == "_xlnm.Print_Titles")?.Value;
        var setup = xml.Root!.Element(Sn + "pageSetup"); var margins = xml.Root.Element(Sn + "pageMargins"); var print = xml.Root.Element(Sn + "printOptions"); var header = xml.Root.Element(Sn + "headerFooter");
        if (area is null && titles is null && setup is null && margins is null && print is null && header is null) return null;
        var warnings = new JsonArray(); var ranges = new JsonArray(); var unsupportedAreas = false; string? repeatedRows = null, repeatedColumns = null;
        foreach (var reference in SplitPrintReferences(area))
        {
            try { var local = LocalPrintReference(reference, name); _ = SpreadsheetPrintLayout.ParseRange(local); ranges.Add(local); }
            catch (Exception error) when (error is ArgumentException or DocumentOperationException) { unsupportedAreas = true; warnings.Add("An unsupported print-area expression is preserved: " + reference); }
        }
        foreach (var reference in SplitPrintReferences(titles))
        {
            try
            {
                var local = LocalPrintReference(reference, name).Replace("$", "", StringComparison.Ordinal);
                if (Regex.IsMatch(local, @"^[1-9][0-9]*:[1-9][0-9]*$", RegexOptions.CultureInvariant)) repeatedRows = local;
                else if (Regex.IsMatch(local, @"^[A-Za-z]{1,3}:[A-Za-z]{1,3}$", RegexOptions.CultureInvariant)) repeatedColumns = local.ToUpperInvariant();
                else warnings.Add("An unsupported print-title expression is preserved: " + reference);
            }
            catch (DocumentOperationException) { warnings.Add("An external print-title expression is not loaded."); }
        }
        var fit = xml.Root.Element(Sn + "sheetPr")?.Element(Sn + "pageSetUpPr")?.Attribute("fitToPage")?.Value is "1" or "true";
        double Margin(string attribute, double fallback) => (double?)margins?.Attribute(attribute) is { } value && double.IsFinite(value) && value is >= 0 and <= 10 ? value * 72 : fallback;
        var result = new JsonObject
        {
            ["paperSize"] = (int?)setup?.Attribute("paperSize") ?? 9, ["landscape"] = setup?.Attribute("orientation")?.Value == "landscape",
            ["scale"] = ((double?)setup?.Attribute("scale") ?? 100) / 100, ["fitToPage"] = fit, ["fitWidth"] = (int?)setup?.Attribute("fitToWidth") ?? 1, ["fitHeight"] = (int?)setup?.Attribute("fitToHeight") ?? 1,
            ["areas"] = ranges, ["unsupportedAreas"] = unsupportedAreas, ["repeatRows"] = repeatedRows, ["repeatColumns"] = repeatedColumns,
            ["left"] = Margin("left", 50.4), ["right"] = Margin("right", 50.4), ["top"] = Margin("top", 54), ["bottom"] = Margin("bottom", 54), ["headerMargin"] = Margin("header", 21.6), ["footerMargin"] = Margin("footer", 21.6),
            ["gridlines"] = IsTrue(print?.Attribute("gridLines")), ["headings"] = IsTrue(print?.Attribute("headings")), ["centerHorizontal"] = IsTrue(print?.Attribute("horizontalCentered")), ["centerVertical"] = IsTrue(print?.Attribute("verticalCentered")),
            ["pageOrder"] = setup?.Attribute("pageOrder")?.Value ?? "downThenOver", ["firstPageNumber"] = IsTrue(setup?.Attribute("useFirstPageNumber")) ? (int?)setup?.Attribute("firstPageNumber") ?? 1 : 1,
            ["rowBreaks"] = new JsonArray(xml.Root.Element(Sn + "rowBreaks")?.Elements(Sn + "brk").Where(b => IsTrue(b.Attribute("man"))).Select(b => (JsonNode?)JsonValue.Create((int?)b.Attribute("id") ?? 0)).ToArray() ?? []),
            ["columnBreaks"] = new JsonArray(xml.Root.Element(Sn + "colBreaks")?.Elements(Sn + "brk").Where(b => IsTrue(b.Attribute("man"))).Select(b => (JsonNode?)JsonValue.Create((int?)b.Attribute("id") ?? 0)).ToArray() ?? []),
            ["headers"] = new JsonObject { ["odd"] = header?.Element(Sn + "oddHeader")?.Value ?? "", ["even"] = header?.Element(Sn + "evenHeader")?.Value ?? "", ["first"] = header?.Element(Sn + "firstHeader")?.Value ?? "" },
            ["footers"] = new JsonObject { ["odd"] = header?.Element(Sn + "oddFooter")?.Value ?? "", ["even"] = header?.Element(Sn + "evenFooter")?.Value ?? "", ["first"] = header?.Element(Sn + "firstFooter")?.Value ?? "" },
            ["differentOddEven"] = IsTrue(header?.Attribute("differentOddEven")), ["differentFirst"] = IsTrue(header?.Attribute("differentFirst")), ["warnings"] = warnings
        };
        if (setup?.Attribute("paperWidth") is { } width && setup.Attribute("paperHeight") is { } height)
        { result["paperWidth"] = width.Value; result["paperHeight"] = height.Value; }
        if (header?.Value.Contains("&G", StringComparison.Ordinal) == true) warnings.Add("Header/footer pictures remain in the workbook; only their surrounding text is printed.");
        return result;
    }

    private static IEnumerable<string> SplitPrintReferences(string? formula)
    {
        if (string.IsNullOrWhiteSpace(formula)) yield break;
        var start = 0; var quoted = false;
        for (var i = 0; i < formula.Length; i++)
        {
            if (formula[i] == '\'') { if (quoted && i + 1 < formula.Length && formula[i + 1] == '\'') i++; else quoted = !quoted; }
            else if (formula[i] == ',' && !quoted) { yield return formula[start..i].Trim(); start = i + 1; }
        }
        yield return formula[start..].Trim();
    }
    private static string LocalPrintReference(string expression, string sheet)
    {
        var separator = expression.LastIndexOf('!');
        if (separator >= 0)
        {
            if (!string.Equals(SpreadsheetReferences.SheetName(expression[..separator]), sheet, StringComparison.OrdinalIgnoreCase))
                throw new DocumentOperationException("PRINT_REFERENCE", "Print areas must refer to their own worksheet.");
            expression = expression[(separator + 1)..];
        }
        return expression;
    }

    private static int? ApplyPrintSetup(ArchivePackage package, string main, XDocument workbook, XElement sheet, XDocument xml, string part, string operation, JsonObject args)
    {
        if (operation != "set_print_setup") return null;
        var settings = args["settings"] as JsonObject ?? args;
        var paper = settings.Text("paper", "A4"); var paperId = paper switch { "Letter" => 1, "Legal" => 5, "Tabloid" => 3, "A3" => 8, "A4" => 9, "A5" => 11, "B5" => 13, _ => throw new ArgumentException("Choose Letter, Legal, Tabloid, A3, A4, A5 or B5 paper.") };
        var scale = settings.Number("scale", 1); if (scale is < .1 or > 4) throw new ArgumentException("Print scale must be 10–400 percent.");
        var fitWidth = settings.Int("fitWidth", settings.Flag("fitColumns") ? 1 : 0); var fitHeight = settings.Int("fitHeight", 0);
        if (fitWidth is < 0 or > 100 || fitHeight is < 0 or > 100) throw new ArgumentException("Fit dimensions must be between zero and 100 pages.");
        var setup = xml.Root!.Element(Sn + "pageSetup"); if (setup is null) { setup = new XElement(Sn + "pageSetup"); InsertWorksheetElement(xml, setup); }
        setup.SetAttributeValue("paperSize", paperId); setup.SetAttributeValue("orientation", settings.Flag("landscape") ? "landscape" : "portrait"); setup.SetAttributeValue("scale", (int)Math.Round(scale * 100)); setup.SetAttributeValue("fitToWidth", fitWidth); setup.SetAttributeValue("fitToHeight", fitHeight);
        var order = settings.Text("pageOrder", "downThenOver"); if (order is not ("downThenOver" or "overThenDown")) throw new ArgumentException("Choose downThenOver or overThenDown page order."); setup.SetAttributeValue("pageOrder", order);
        var first = settings.Int("firstPageNumber", 1); if (first is < 1 or > 32767) throw new ArgumentException("The first printed page number must be between 1 and 32767."); setup.SetAttributeValue("firstPageNumber", first); setup.SetAttributeValue("useFirstPageNumber", "1");
        var properties = xml.Root.Element(Sn + "sheetPr"); if (properties is null) { properties = new XElement(Sn + "sheetPr"); InsertWorksheetElement(xml, properties); }
        var fit = properties.Element(Sn + "pageSetUpPr"); if (fit is null) { fit = new XElement(Sn + "pageSetUpPr"); properties.Add(fit); } fit.SetAttributeValue("fitToPage", fitWidth > 0 || fitHeight > 0 ? "1" : "0");
        var margins = xml.Root.Element(Sn + "pageMargins"); if (margins is null) { margins = new XElement(Sn + "pageMargins"); InsertWorksheetElement(xml, margins); }
        foreach (var key in new[] { "left", "right", "top", "bottom", "header", "footer" })
        {
            var value = (settings["margins"] as JsonObject)?.Number(key, key is "header" or "footer" ? .3 : .7) ?? (key is "header" or "footer" ? .3 : .7);
            if (value is < 0 or > 5) throw new ArgumentException("Print margins must be 0–5 inches."); margins.SetAttributeValue(key, value.ToString(CultureInfo.InvariantCulture));
        }
        var print = xml.Root.Element(Sn + "printOptions"); if (print is null) { print = new XElement(Sn + "printOptions"); InsertWorksheetElement(xml, print); }
        foreach (var (json, attribute) in new[] { ("gridlines", "gridLines"), ("headings", "headings"), ("centerHorizontal", "horizontalCentered"), ("centerVertical", "verticalCentered") }) print.SetAttributeValue(attribute, settings.Flag(json) ? "1" : "0");
        var index = Sheets(workbook).ToList().IndexOf(sheet); var name = SpreadsheetReferences.QuoteSheet(sheet.Attribute("name")!.Value) + "!";
        void Name(string key, string value)
        {
            var definitions = workbook.Root!.Element(Sn + "definedNames");
            definitions?.Elements(Sn + "definedName").Where(n => n.Attribute("name")?.Value == key && (int?)n.Attribute("localSheetId") == index).Remove();
            if (value.Length == 0) return;
            if (definitions is null) { definitions = new XElement(Sn + "definedNames"); var next = workbook.Root.Elements().FirstOrDefault(e => e.Name.LocalName is "calcPr" or "oleSize" or "customWorkbookViews" or "pivotCaches" or "extLst"); if (next is null) workbook.Root.Add(definitions); else next.AddBeforeSelf(definitions); }
            definitions.Add(new XElement(Sn + "definedName", new XAttribute("name", key), new XAttribute("localSheetId", index), value));
        }
        var areas = settings["areas"] is JsonArray array ? array.Select(v => v?.ToString() ?? "").ToArray() : settings.Text("range") is { Length: > 0 } range ? [range] : [];
        foreach (var area in areas) _ = Range(area, SpreadsheetPrintLayout.MaximumPrintedCells);
        Name("_xlnm.Print_Area", string.Join(',', areas.Select(area => name + area.ToUpperInvariant())));
        var titles = new List<string>();
        if (settings.Text("repeatRows") is { Length: > 0 } rows) { var parsed = SpreadsheetPrintLayout.ParseRange("A" + rows.Replace(":", ":A", StringComparison.Ordinal).Replace("$", "", StringComparison.Ordinal)); if (parsed.R2 - parsed.R1 >= 100) throw new ArgumentException("Repeat at most 100 rows."); titles.Add(name + "$" + parsed.R1 + ":$" + parsed.R2); }
        if (settings.Text("repeatColumns") is { Length: > 0 } columns) { var parts = columns.Replace("$", "", StringComparison.Ordinal).Split(':'); if (parts.Length != 2) throw new ArgumentException("Use a repeated column range such as A:B."); var parsed = Range(parts[0] + "1:" + parts[1] + "1"); if (parsed.C2 - parsed.C1 >= 100) throw new ArgumentException("Repeat at most 100 columns."); titles.Add(name + "$" + ColumnName(parsed.C1) + ":$" + ColumnName(parsed.C2)); }
        Name("_xlnm.Print_Titles", string.Join(',', titles));
        var header = xml.Root.Element(Sn + "headerFooter"); if (header is null) { header = new XElement(Sn + "headerFooter"); InsertWorksheetElement(xml, header); }
        foreach (var (key, element) in new[] { ("header", "oddHeader"), ("footer", "oddFooter") }) { var text = settings.Text(key); if (text.Length > 255) throw new ArgumentException("Header/footer text is limited to 255 characters."); header.Element(Sn + element)?.Remove(); if (text.Length > 0) header.Add(new XElement(Sn + element, text)); }
        var headerOrder = new[] { "oddHeader", "oddFooter", "evenHeader", "evenFooter", "firstHeader", "firstFooter" };
        var children = header.Elements().OrderBy(e => Array.IndexOf(headerOrder, e.Name.LocalName)).ToArray(); children.Remove(); header.Add(children);
        package.SetXml(part, xml); package.SetXml(main, workbook); return 1;
    }
}
