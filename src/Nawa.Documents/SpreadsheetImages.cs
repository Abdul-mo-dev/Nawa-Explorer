using System.Globalization;
using System.Text.Json.Nodes;
using System.Xml.Linq;
using SkiaSharp;

namespace Nawa.Documents;

/// <summary>Excel drawing pictures and native rich-value cell images. Never fetches linked content.</summary>
public static class SpreadsheetImages
{
    internal static readonly XNamespace S = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
    internal static readonly XNamespace D = "http://schemas.openxmlformats.org/drawingml/2006/spreadsheetDrawing";
    internal static readonly XNamespace A = "http://schemas.openxmlformats.org/drawingml/2006/main";
    internal static readonly XNamespace R = ArchivePackage.RelationshipIds;
    internal static readonly XNamespace Rich = "http://schemas.microsoft.com/office/spreadsheetml/2017/richdata";
    internal static readonly XNamespace RichRel = "http://schemas.microsoft.com/office/spreadsheetml/2022/richvaluerel";
    public const int MaximumImageBytes = 16 * 1024 * 1024;

    public static IReadOnlyDictionary<string, byte[]> ReadAssets(byte[] workbook, IEnumerable<string> parts)
    {
        var package = new ArchivePackage(workbook); var result = new Dictionary<string, byte[]>(StringComparer.Ordinal); long decodedPixels = 0;
        foreach (var part in parts.Distinct(StringComparer.Ordinal))
        {
            if (result.Count >= 1000) throw new DocumentOperationException("IMAGE_LIMIT", "A worksheet image preview exceeds 1,000 pictures.");
            if (!package.Contains(part) || part.Contains("..", StringComparison.Ordinal) || part.EndsWith(".xml", StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("The workbook image part is missing or invalid.");
            var bytes = package.Bytes(part); var (_, _, _, width, height) = Inspect(bytes); decodedPixels += (long)width * height;
            if (decodedPixels > 64_000_000) throw new DocumentOperationException("IMAGE_LIMIT", "The decoded worksheet images exceed the 64-megapixel preview budget.");
            result.Add(part, bytes.ToArray());
        }
        return result;
    }
    internal static (byte[] Bytes, string Extension, string ContentType, int Width, int Height) Inspect(byte[] bytes)
    {
        if (bytes.Length is < 12 or > MaximumImageBytes) throw new DocumentOperationException("IMAGE_LIMIT", "Choose an embedded picture of 12 bytes–16 MiB.");
        using var data = SKData.CreateCopy(bytes); using var codec = SKCodec.Create(data);
        if (codec is null || codec.Info.Width <= 0 || codec.Info.Height <= 0 || (long)codec.Info.Width * codec.Info.Height > 40_000_000) throw new DocumentOperationException("IMAGE_FORMAT", "The picture must decode within the 40-megapixel image limit.");
        var format = codec.EncodedFormat switch { SKEncodedImageFormat.Png => ("png", "image/png"), SKEncodedImageFormat.Jpeg => ("jpg", "image/jpeg"), SKEncodedImageFormat.Gif => ("gif", "image/gif"), SKEncodedImageFormat.Webp => ("webp", "image/webp"), SKEncodedImageFormat.Bmp => ("bmp", "image/bmp"), _ => throw new DocumentOperationException("IMAGE_FORMAT", "Choose a PNG, JPEG, GIF, BMP or WebP picture. Other image parts remain intact in the workbook.") };
        return (bytes, format.Item1, format.Item2, codec.Info.Width, codec.Info.Height);
    }
    internal static string? Related(ArchivePackage package, string owner, string suffix)
    {
        var relation = package.OptionalXml(ArchivePackage.RelationshipsPart(owner))?.Root?.Elements().FirstOrDefault(r => r.Attribute("Type")?.Value.EndsWith("/" + suffix, StringComparison.Ordinal) == true);
        if (relation is null) return null; if (relation.Attribute("TargetMode")?.Value == "External") throw new InvalidDataException("External rich-value metadata is not loaded.");
        return package.RelatedPart(owner, relation.Attribute("Id")!.Value);
    }
    internal static JsonArray Read(ArchivePackage package, string main, string part, XDocument worksheet, List<string> warnings)
    {
        var result = new JsonArray();
        foreach (var reference in worksheet.Root!.Elements(S + "drawing"))
        {
            var drawingPart = package.RelatedPart(part, reference.Attribute(R + "id")?.Value ?? ""); var drawing = package.Xml(drawingPart);
            foreach (var anchor in drawing.Root?.Elements() ?? []) foreach (var picture in anchor.Elements(D + "pic"))
            {
                if (result.Count >= 1000) throw new DocumentOperationException("IMAGE_LIMIT", "A worksheet exceeds the 1,000-picture preview budget.");
                var props = picture.Element(D + "nvPicPr")?.Element(D + "cNvPr"); var blip = picture.Element(D + "blipFill")?.Element(A + "blip"); var embed = blip?.Attribute(R + "embed")?.Value; var transform = picture.Element(D + "spPr")?.Element(A + "xfrm");
                string? imagePart = null;
                if (embed is not null) try { imagePart = package.RelatedPart(drawingPart, embed); } catch (DocumentOperationException error) when (error.Code == "EXTERNAL_PART") { }
                var item = new JsonObject { ["id"] = drawingPart + "#" + (props?.Attribute("id")?.Value ?? ""), ["kind"] = "drawing", ["name"] = props?.Attribute("name")?.Value ?? "Picture", ["altText"] = props?.Attribute("descr")?.Value ?? "", ["anchor"] = anchor.Name.LocalName, ["imagePart"] = imagePart, ["external"] = imagePart is null, ["rotation"] = Number(transform?.Attribute("rot")?.Value) / 60000, ["flipH"] = True(transform?.Attribute("flipH")), ["flipV"] = True(transform?.Attribute("flipV")) };
                foreach (var name in new[] { "from", "to" }) if (anchor.Element(D + name) is { } marker) item[name] = new JsonObject { ["row"] = Integer(marker.Element(D + "row")?.Value) + 1, ["column"] = Integer(marker.Element(D + "col")?.Value) + 1, ["x"] = Number(marker.Element(D + "colOff")?.Value) / 9525, ["y"] = Number(marker.Element(D + "rowOff")?.Value) / 9525 };
                if (anchor.Element(D + "pos") is { } position) { item["x"] = Number(position.Attribute("x")?.Value) / 9525; item["y"] = Number(position.Attribute("y")?.Value) / 9525; }
                if (anchor.Element(D + "ext") is { } extent) { item["width"] = Number(extent.Attribute("cx")?.Value) / 9525; item["height"] = Number(extent.Attribute("cy")?.Value) / 9525; }
                var crop = picture.Element(D + "blipFill")?.Element(A + "srcRect"); item["crop"] = new JsonObject { ["left"] = Number(crop?.Attribute("l")?.Value) / 100000, ["top"] = Number(crop?.Attribute("t")?.Value) / 100000, ["right"] = Number(crop?.Attribute("r")?.Value) / 100000, ["bottom"] = Number(crop?.Attribute("b")?.Value) / 100000 };
                if (imagePart is null) warnings.Add("A linked worksheet picture is retained without fetching its external URL."); result.Add(item);
            }
        }
        try { ReadRichValues(package, main, worksheet, result); }
        catch (Exception error) when (error is ArgumentException or InvalidDataException or FormatException or OverflowException || error is DocumentOperationException { Code: "EXTERNAL_PART" }) { warnings.Add("An in-cell rich-value picture could not be resolved: " + error.Message + " Its metadata remains intact."); }
        foreach (var item in result.OfType<JsonObject>())
        {
            if (item["imagePart"]?.ToString() is not { Length: > 0 } imagePart) { item["previewSupported"] = false; continue; }
            try { var image = Inspect(package.Bytes(imagePart)); item["pixelWidth"] = image.Width; item["pixelHeight"] = image.Height; item["previewSupported"] = true; }
            catch (Exception error) when (error is ArgumentException or InvalidDataException or DocumentOperationException) { item["previewSupported"] = false; item["previewWarning"] = error.Message; warnings.Add("Picture " + item["name"] + ": " + error.Message); }
        }
        return result;
    }
    private static void ReadRichValues(ArchivePackage package, string main, XDocument worksheet, JsonArray result)
    {
        if (!worksheet.Descendants(S + "c").Any(c => c.Attribute("vm") is not null)) return;
        var metadataPart = Related(package, main, "sheetMetadata"); var structuresPart = Related(package, main, "rdRichValueStructure"); var valuesPart = Related(package, main, "rdRichValue"); var relationsPart = Related(package, main, "richValueRel");
        if (metadataPart is null || structuresPart is null || valuesPart is null || relationsPart is null) return;
        var metadata = package.Xml(metadataPart); var types = metadata.Root?.Element(S + "metadataTypes")?.Elements(S + "metadataType").ToArray() ?? [];
        var type = Array.FindIndex(types, t => t.Attribute("name")?.Value == "XLRICHVALUE") + 1; if (type == 0) return;
        var future = metadata.Root?.Elements(S + "futureMetadata").FirstOrDefault(e => e.Attribute("name")?.Value == "XLRICHVALUE")?.Elements(S + "bk").ToArray() ?? [];
        var records = metadata.Root?.Element(S + "valueMetadata")?.Elements(S + "bk").ToArray() ?? [];
        var structures = package.Xml(structuresPart).Root?.Elements(Rich + "s").ToArray() ?? []; var values = package.Xml(valuesPart).Root?.Elements(Rich + "rv").ToArray() ?? []; var relations = package.Xml(relationsPart).Root?.Elements(RichRel + "rel").ToArray() ?? [];
        foreach (var cell in worksheet.Descendants(S + "c").Where(c => c.Attribute("vm") is not null))
        {
            var vm = Integer(cell.Attribute("vm")?.Value) - 1; if (vm < 0 || vm >= records.Length) throw new InvalidDataException("A cell value metadata index is outside its records.");
            var record = records[vm].Elements(S + "rc").FirstOrDefault(r => Integer(r.Attribute("t")?.Value) == type); if (record is null) continue;
            var futureIndex = Integer(record.Attribute("v")?.Value); if (futureIndex < 0 || futureIndex >= future.Length) throw new InvalidDataException("A rich-value future metadata index is outside its records.");
            var index = Integer(future[futureIndex].Descendants(Rich + "rvb").FirstOrDefault()?.Attribute("i")?.Value, -1); if (index < 0 || index >= values.Length) throw new InvalidDataException("A rich-value index is outside its data records.");
            var value = values[index]; var structureIndex = Integer(value.Attribute("s")?.Value); if (structureIndex < 0 || structureIndex >= structures.Length) throw new InvalidDataException("A rich-value structure index is invalid.");
            var structure = structures[structureIndex]; if (structure.Attribute("t")?.Value != "_localImage") continue;
            var keys = structure.Elements(Rich + "k").Select(k => k.Attribute("n")?.Value ?? "").ToArray(); var fields = value.Elements(Rich + "v").Select(v => v.Value).ToArray();
            var imageField = Array.IndexOf(keys, "_rvRel:LocalImageIdentifier"); if (imageField < 0 || imageField >= fields.Length) throw new InvalidDataException("The image rich value has no local image identifier.");
            var relationIndex = Integer(fields[imageField], -1); if (relationIndex < 0 || relationIndex >= relations.Length) throw new InvalidDataException("The image rich-value relationship index is invalid.");
            var image = package.RelatedPart(relationsPart, relations[relationIndex].Attribute(R + "id")?.Value ?? ""); var textField = Array.IndexOf(keys, "Text"); var address = cell.Attribute("r")?.Value ?? "";
            if (result.Count >= 1000) throw new DocumentOperationException("IMAGE_LIMIT", "A worksheet exceeds the 1,000-picture preview budget.");
            result.Add(new JsonObject { ["id"] = "cell:" + address, ["kind"] = "cell", ["address"] = address, ["name"] = address, ["altText"] = textField >= 0 && textField < fields.Length ? fields[textField] : "", ["imagePart"] = image, ["metadataIndex"] = vm + 1 });
        }
    }
    private static int Integer(string? value, int fallback = 0) => int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var number) ? number : fallback;
    private static double Number(string? value) => double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) && double.IsFinite(number) ? number : 0;
    private static bool True(XAttribute? value) => value?.Value is "1" or "true";
}
