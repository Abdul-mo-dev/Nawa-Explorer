using System.Globalization;
using System.Xml.Linq;

namespace Nawa.Documents;

// Format catalog and region color rules ported from GenOffice f444c55, table-style.ts.
// See content/licenses/GenOffice and docs/GENOFFICE_SHEETS_SLIDES_REVIEW.md.
internal static partial class PresentationScene
{
    private static readonly Dictionary<string, (string Family, string Accent)> BuiltinTables = new(StringComparer.OrdinalIgnoreCase)
    {
        ["{2D5ABB26-0587-4C30-8999-92F81FD0307C}"] = ("themed1", ""),
        ["{3C2FFA5D-87B4-456A-9821-1D502468CF0F}"] = ("themed1", "accent1"),
        ["{284E427A-3D55-4303-BF80-6455036E1DE7}"] = ("themed1", "accent2"),
        ["{69C7853C-536D-4A76-A0AE-DD22124D55A5}"] = ("themed1", "accent3"),
        ["{775DCB02-9BB8-47FD-8907-85C794F793BA}"] = ("themed1", "accent4"),
        ["{35758FB7-9AC5-4552-8A53-C91805E547FA}"] = ("themed1", "accent5"),
        ["{08FB837D-C827-4EFA-A057-4D05807E0F7C}"] = ("themed1", "accent6"),
        ["{5940675A-B579-460E-94D1-54222C63F5DA}"] = ("themed2", ""),
        ["{D113A9D2-9D6B-4929-AA2D-F23B5EE8CBE7}"] = ("themed2", "accent1"),
        ["{18603FDC-E32A-4AB5-989C-0864C3EAD2B8}"] = ("themed2", "accent2"),
        ["{306799F8-075E-4A3A-A7F6-7FBC6576F1A4}"] = ("themed2", "accent3"),
        ["{E269D01E-BC32-4049-B463-5C60D7B0CCD2}"] = ("themed2", "accent4"),
        ["{327F97BB-C833-4FB7-BDE5-3F7075034690}"] = ("themed2", "accent5"),
        ["{638B1855-1B75-4FBE-930C-398BA8C253C6}"] = ("themed2", "accent6"),
        ["{9D7B26C5-4107-4FEC-AEDC-1716B250A1EF}"] = ("light1", ""),
        ["{3B4B98B0-60AC-42C2-AFA5-B58CD77FA1E5}"] = ("light1", "accent1"),
        ["{0E3FDE45-AF77-4B5C-9715-49D594BDF05E}"] = ("light1", "accent2"),
        ["{C083E6E3-FA7D-4D7B-A595-EF9225AFEA82}"] = ("light1", "accent3"),
        ["{D27102A9-8310-4765-A935-A1911B00CA55}"] = ("light1", "accent4"),
        ["{5FD0F851-EC5A-4D38-B0AD-8093EC10F338}"] = ("light1", "accent5"),
        ["{68D230F3-CF80-4859-8CE7-A43EE81993B5}"] = ("light1", "accent6"),
        ["{7E9639D4-E3E2-4D34-9284-5A2195B3D0D7}"] = ("light2", ""),
        ["{69012ECD-51FC-41F1-AA8D-1B2483CD663E}"] = ("light2", "accent1"),
        ["{72833802-FEF1-4C79-8D5D-14CF1EAF98D9}"] = ("light2", "accent2"),
        ["{F2DE63D5-997A-4646-A377-4702673A728D}"] = ("light2", "accent3"),
        ["{17292A2E-F333-43FB-9621-5CBBE7FDCDCB}"] = ("light2", "accent4"),
        ["{5A111915-BE36-4E01-A7E5-04B1672EAD32}"] = ("light2", "accent5"),
        ["{912C8C85-51F0-491E-9774-3900AFEF0FD7}"] = ("light2", "accent6"),
        ["{616DA210-FB5B-4158-B5E0-FEB733F419BA}"] = ("light3", ""),
        ["{BC89EF96-8CEA-46FF-86C4-4CE0E7609802}"] = ("light3", "accent1"),
        ["{5DA37D80-6434-44D0-A028-1B22A696006F}"] = ("light3", "accent2"),
        ["{8799B23B-EC83-4686-B30A-512413B5E67A}"] = ("light3", "accent3"),
        ["{ED083AE6-46FA-4A59-8FB0-9F97EB10719F}"] = ("light3", "accent4"),
        ["{BDBED569-4797-4DF1-A0F4-6AAB3CD982D8}"] = ("light3", "accent5"),
        ["{E8B1032C-EA38-4F05-BA0D-38AFFFC7BED3}"] = ("light3", "accent6"),
        ["{793D81CF-94F2-401A-BA57-92F5A7B2D0C5}"] = ("medium1", ""),
        ["{B301B821-A1FF-4177-AEE7-76D212191A09}"] = ("medium1", "accent1"),
        ["{9DCAF9ED-07DC-4A11-8D7F-57B35C25682E}"] = ("medium1", "accent2"),
        ["{1FECB4D8-DB02-4DC6-A0A2-4F2EBAE1DC90}"] = ("medium1", "accent3"),
        ["{1E171933-4619-4E11-9A3F-F7608DF75F80}"] = ("medium1", "accent4"),
        ["{FABFCF23-3B69-468F-B69F-88F6DE6A72F2}"] = ("medium1", "accent5"),
        ["{10A1B5D5-9B99-4C35-A422-299274C87663}"] = ("medium1", "accent6"),
        ["{073A0DAA-6AF3-43AB-8588-CEC1D06C72B9}"] = ("medium2", ""),
        ["{5C22544A-7EE6-4342-B048-85BDC9FD1C3A}"] = ("medium2", "accent1"),
        ["{21E4AEA4-8DFA-4A89-87EB-49C32662AFE0}"] = ("medium2", "accent2"),
        ["{F5AB1C69-6EDB-4FF4-983F-18BD219EF322}"] = ("medium2", "accent3"),
        ["{00A15C55-8517-42AA-B614-E9B94910E393}"] = ("medium2", "accent4"),
        ["{7DF18680-E054-41AD-8BC1-D1AEF772440D}"] = ("medium2", "accent5"),
        ["{93296810-A885-4BE3-A3E7-6D5BEEA58F35}"] = ("medium2", "accent6"),
        ["{8EC20E35-A176-4012-BC5E-935CFFF8708E}"] = ("medium3", ""),
        ["{6E25E649-3F16-4E02-A733-19D2CDBF48F0}"] = ("medium3", "accent1"),
        ["{85BE263C-DBD7-4A20-BB59-AAB30ACAA65A}"] = ("medium3", "accent2"),
        ["{EB344D84-9AFB-497E-A393-DC336BA19D2E}"] = ("medium3", "accent3"),
        ["{EB9631B5-78F2-41C9-869B-9F39066F8104}"] = ("medium3", "accent4"),
        ["{74C1A8A3-306A-4EB7-A6B1-4F7E0EB9C5D6}"] = ("medium3", "accent5"),
        ["{2A488322-F2BA-4B5B-9748-0D474271808F}"] = ("medium3", "accent6"),
        ["{D7AC3CCA-C797-4891-BE02-D94E43425B78}"] = ("medium4", ""),
        ["{69CF1AB2-1976-4502-BF36-3FF5EA218861}"] = ("medium4", "accent1"),
        ["{8A107856-5554-42FB-B03E-39F5DBC370BA}"] = ("medium4", "accent2"),
        ["{0505E3EF-67EA-436B-97B2-0124C06EBD24}"] = ("medium4", "accent3"),
        ["{C4B1156A-380E-4F78-BDF5-A606A8083BF9}"] = ("medium4", "accent4"),
        ["{22838BEF-8BB2-4498-84A7-C5851F593DF1}"] = ("medium4", "accent5"),
        ["{16D9F66E-5EB9-4882-86FB-DCBF35E3C3E4}"] = ("medium4", "accent6"),
        ["{E8034E78-7F5D-4C2E-B375-FC64B27BC917}"] = ("dark1", ""),
        ["{125E5076-3810-47DD-B79F-674D7AD40C01}"] = ("dark1", "accent1"),
        ["{37CE84F3-28C3-443E-9E96-99CF82512B78}"] = ("dark1", "accent2"),
        ["{D03447BB-5D67-496B-8E87-E561075AD55C}"] = ("dark1", "accent3"),
        ["{E929F9F4-4A8F-4326-A1B4-22849713DDAB}"] = ("dark1", "accent4"),
        ["{8FD4443E-F989-4FC4-A0C8-D5A2AF1F390B}"] = ("dark1", "accent5"),
        ["{AF606853-7671-496A-8E4F-DF71F8EC918B}"] = ("dark1", "accent6"),
        ["{5202B0CA-FC54-4496-8BCA-5EF66A818D29}"] = ("dark2", ""),
        ["{0660B408-B3CF-4A94-85FC-2B1E0A45F4A2}"] = ("dark2", "accent1"),
        ["{91EBBBCC-DAD2-459C-BE2E-F6DE35CF9A28}"] = ("dark2", "accent3"),
        ["{46F890A9-2807-4EBB-B81D-B2AA78EC7F39}"] = ("dark2", "accent5"),
    };
    private static XElement? BuiltinTableStyle(string id, Dictionary<string, string> colors)
    {
        if (!BuiltinTables.TryGetValue(id, out var definition)) return null;
        var (family, accentName) = definition; var light = colors.GetValueOrDefault("lt1", "#FFFFFF"); var dark = colors.GetValueOrDefault("dk1", "#000000");
        var accent = accentName.Length == 0 ? null : colors.GetValueOrDefault(accentName, "#4472C4"); var a = accent ?? dark;
        string Blend(string foreground, double amount, string background)
        {
            if (foreground.Length != 7 || background.Length != 7) return foreground;
            string Channel(int index) => Math.Clamp((int)Math.Round(int.Parse(foreground.AsSpan(index, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture) * amount + int.Parse(background.AsSpan(index, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture) * (1 - amount)), 0, 255).ToString("X2", CultureInfo.InvariantCulture);
            return "#" + Channel(1) + Channel(3) + Channel(5);
        }
        string Tint(string color, double amount) => Blend(color, amount, "#FFFFFF");
        string Shade(string color, double amount) => Blend(color, amount, "#000000");
        var style = new XElement(A + "tblStyle", new XAttribute("styleId", id), new XAttribute("styleName", family));
        XElement Region(string name)
        { var part = style.Element(A + name); if (part is null) { part = new XElement(A + name); style.Add(part); } return part; }
        XElement Fill(string color) => new(A + "solidFill", new XElement(A + "srgbClr", new XAttribute("val", color.TrimStart('#'))));
        void Part(string name, string? fill = null, string? text = null, bool bold = false)
        {
            var region = Region(name); var tx = new XElement(A + "tcTxStyle");
            if (bold) tx.SetAttributeValue("b", "on"); if (text is not null) tx.Add(new XElement(A + "srgbClr", new XAttribute("val", text.TrimStart('#'))));
            if (name == "wholeTbl") tx.Add(new XElement(A + "fontRef", new XAttribute("idx", "minor"), new XElement(A + "srgbClr", new XAttribute("val", (text ?? dark).TrimStart('#')))));
            if (tx.HasElements || tx.HasAttributes) region.Add(tx);
            if (fill is not null) region.Add(new XElement(A + "tcStyle", new XElement(A + "fill", Fill(fill))));
        }
        void Border(string regionName, string side, string color)
        {
            var region = Region(regionName); var cell = region.Element(A + "tcStyle"); if (cell is null) { cell = new XElement(A + "tcStyle"); region.Add(cell); }
            var borders = cell.Element(A + "tcBdr"); if (borders is null) { borders = new XElement(A + "tcBdr"); cell.AddFirst(borders); }
            borders.Add(new XElement(A + side, new XElement(A + "ln", new XAttribute("w", 12700), Fill(color))));
        }
        void Outer(string color, params string[] edges) { foreach (var side in edges.Length == 0 ? new[] { "left", "right", "top", "bottom" } : edges) Border("wholeTbl", side, color); }
        void Inside(string color, bool horizontal = true, bool vertical = true) { if (horizontal) Border("wholeTbl", "insideH", color); if (vertical) Border("wholeTbl", "insideV", color); }
        void Band(string color) { Part("band1H", color); Part("band1V", color); }
        void Header(string? fill, string? text, bool bold = true) => Part("firstRow", fill, text, bold);
        void Separators(string color) { Border("firstRow", "bottom", color); Border("lastRow", "top", color); }
        switch (family)
        {
            case "themed1": Part("wholeTbl", text: dark); if (accent is not null) { Header(a, light, false); Band(Blend(a, .4, light)); Inside(a); Outer(a); Border("firstRow", "bottom", light); } break;
            case "themed2":
                if (accent is null) { Part("wholeTbl", text: dark); Inside(dark); Outer(dark); }
                else { Part("wholeTbl", a, light); Band(Blend(light, .2, a)); Outer(Tint(a, .5)); Separators(light); } break;
            case "light1": Part("wholeTbl", text: dark); Header(null, dark); Part("firstCol", bold: true); Part("lastCol", text: dark, bold: true); Band(Blend(a, .2, light)); Outer(a, "top", "bottom"); Separators(a); break;
            case "light2": Part("wholeTbl", text: dark); Header(a, light); Outer(a); Border("lastRow", "top", a); break;
            case "light3": Part("wholeTbl", text: dark); Header(null, a); Band(Blend(a, .2, light)); Inside(a); Outer(a); Separators(a); break;
            case "medium1": Part("wholeTbl", light, dark); Header(a, light); Part("lastRow", light, bold: true); Band(Tint(a, .2)); Inside(a, vertical: false); Outer(a); Border("lastRow", "top", a); break;
            case "medium2":
                Part("wholeTbl", Tint(a, .2), dark); Band(Tint(a, .4)); Header(a, light); foreach (var region in new[] { "lastRow", "firstCol", "lastCol" }) Part(region, a, light, true); Inside(light); Outer(light); Separators(light); break;
            case "medium3": Part("wholeTbl", light, dark); Header(a, light); Part("lastRow", light, bold: true); Part("firstCol", a, light); Part("lastCol", a, light); Band(Tint(dark, .2)); Outer(dark, "top", "bottom"); Separators(dark); break;
            case "medium4": Part("wholeTbl", Tint(a, .2), dark); Header(Tint(a, .2), a); Part("lastRow", Tint(dark, .2)); Band(Tint(a, .4)); Inside(a); Outer(a); Border("lastRow", "top", dark); break;
            case "dark1":
                string Tone(double amount) => accent is null ? Tint(a, amount) : Shade(a, amount);
                Part("wholeTbl", Tone(.2), accent is null ? dark : light); Header(dark, light); Part("lastRow", Tone(.2), accent is null ? dark : light, true); Part("firstCol", Tone(.6)); Part("lastCol", Tone(.6)); Band(Tone(.4)); Separators(light); break;
            case "dark2":
                var pair = accentName switch { "accent1" => "accent2", "accent3" => "accent4", "accent5" => "accent6", _ => "dk1" };
                Part("wholeTbl", Tint(a, .2), dark); Header(colors.GetValueOrDefault(pair, dark), light); Part("lastRow", Tint(a, .2), bold: true); Band(Tint(a, .4)); Border("lastRow", "top", dark); break;
        }
        return style;
    }
}
