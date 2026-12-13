using System.Xml.Linq;

namespace Nawa.Documents;

internal static class SpreadsheetTheme
{
    private static readonly XNamespace A = "http://schemas.openxmlformats.org/drawingml/2006/main";
    internal static IReadOnlyDictionary<string, string> Read(ArchivePackage package, string main)
    {
        var colors = new Dictionary<string, string>(StringComparer.Ordinal)
        { ["lt1"] = "#FFFFFF", ["dk1"] = "#000000", ["lt2"] = "#EEECE1", ["dk2"] = "#1F497D", ["accent1"] = "#4F81BD", ["accent2"] = "#C0504D", ["accent3"] = "#9BBB59", ["accent4"] = "#8064A2", ["accent5"] = "#4BACC6", ["accent6"] = "#F79646", ["hlink"] = "#0000FF", ["folHlink"] = "#800080" };
        var relationship = package.OptionalXml(ArchivePackage.RelationshipsPart(main))?.Root?.Elements().FirstOrDefault(r => r.Attribute("Type")?.Value.EndsWith("/theme", StringComparison.Ordinal) == true);
        if (relationship?.Attribute("Id")?.Value is not { } id || relationship.Attribute("TargetMode")?.Value == "External") return colors;
        var theme = package.Xml(package.RelatedPart(main, id));
        foreach (var entry in theme.Descendants(A + "clrScheme").Elements())
        {
            var color = entry.Elements().FirstOrDefault(); var value = color?.Attribute("lastClr")?.Value ?? color?.Attribute("val")?.Value;
            if (value is { Length: 6 } && value.All(Uri.IsHexDigit)) colors[entry.Name.LocalName] = "#" + value;
        }
        return colors;
    }
}
