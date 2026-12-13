using System.Globalization;
using ProEdit.Primitives;

namespace Nawa.Documents;

public sealed record OfficeThemePreset(string Id, string Name, string HeadingFont, string BodyFont, string EastAsianFont, IReadOnlyDictionary<string, string> Colors);

/// <summary>Managed Office theme presets shared by Word and presentation authoring.</summary>
public static class OfficeThemePresets
{
    public static IReadOnlyList<OfficeThemePreset> All { get; } = [
        Create("office", "Office", "Calibri Light", "Calibri", "Yu Gothic", ["44546A", "E7E6E6", "4472C4", "ED7D31", "A5A5A5", "FFC000", "5B9BD5", "70AD47"]),
        Create("facet", "Facet", "Trebuchet MS", "Trebuchet MS", "Yu Gothic", ["3E3D2D", "E1DFDD", "90C226", "54A021", "E6B91E", "E76618", "C42F1A", "918655"]),
        Create("ion", "Ion", "Century Gothic", "Century Gothic", "Yu Gothic", ["1B587C", "DBEFF9", "4E8542", "604878", "C19859", "CA7B4F", "415D6B", "8EA5AF"]),
        Create("retrospect", "Retrospect", "Calibri Light", "Calibri", "Yu Gothic", ["637052", "CCDDEA", "E48312", "BD582C", "865640", "9B8357", "C2BC80", "94A088"])
    ];
    public static OfficeThemePreset Get(string id) => All.FirstOrDefault(theme => theme.Id == id) ?? throw new ArgumentException("Choose an available Office theme.");
    public static DocColor Color(string value)
    {
        var hex = value.Trim().TrimStart('#');
        if (hex.Length != 6 || !uint.TryParse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var number)) throw new ArgumentException("Enter a six-digit RGB color, such as #2563EB.");
        return new((byte)(number >> 16), (byte)(number >> 8), (byte)number);
    }
    private static OfficeThemePreset Create(string id, string name, string major, string minor, string eastAsia, string[] palette)
    {
        var colors = new Dictionary<string, string>(StringComparer.Ordinal) { ["dk1"] = "000000", ["lt1"] = "FFFFFF", ["hlink"] = "0563C1", ["folHlink"] = "954F72" };
        foreach (var (key, index) in new[] { "dk2", "lt2", "accent1", "accent2", "accent3", "accent4", "accent5", "accent6" }.Select((key, index) => (key, index))) colors[key] = palette[index];
        return new(id, name, major, minor, eastAsia, colors);
    }
}
