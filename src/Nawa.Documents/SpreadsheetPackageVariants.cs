using System.Xml.Linq;

namespace Nawa.Documents;

/// <summary>Preserves workbook/template and VBA package semantics during native saves.</summary>
public static class SpreadsheetPackageVariants
{
    private static readonly IReadOnlyDictionary<string, string> ContentTypes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        [".xlsx"] = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml",
        [".xltx"] = "application/vnd.openxmlformats-officedocument.spreadsheetml.template.main+xml",
        [".xlsm"] = "application/vnd.ms-excel.sheet.macroEnabled.main+xml",
        [".xltm"] = "application/vnd.ms-excel.template.macroEnabled.main+xml"
    };
    public static bool IsPackagePath(string path) => ContentTypes.ContainsKey(Path.GetExtension(path));
    public static string InspectPackageType(byte[] bytes)
    {
        var package = new ArchivePackage(bytes); var main = package.MainPart(); var type = MainContentType(package.Xml("[Content_Types].xml"), main);
        return ContentTypes.FirstOrDefault(p => p.Value == type).Key ?? throw new DocumentOperationException("UNSUPPORTED_FORMAT", "The package does not declare a supported XLSX, XLTX, XLSM or XLTM workbook type.");
    }
    public static bool ContainsMacros(byte[] bytes) => HasMacros(new ArchivePackage(bytes));
    private static bool HasMacros(ArchivePackage package)
    {
        if (package.Names.Any(n => n.EndsWith("vbaProject.bin", StringComparison.OrdinalIgnoreCase) || n.Contains("/macrosheets/", StringComparison.OrdinalIgnoreCase))) return true;
        return package.Names.Where(n => n.EndsWith(".rels", StringComparison.Ordinal)).Any(n => package.Xml(n).Root?.Elements().Any(r => (r.Attribute("Type")?.Value ?? "").Contains("vbaProject", StringComparison.OrdinalIgnoreCase) || (r.Attribute("Type")?.Value ?? "").Contains("xlMacrosheet", StringComparison.OrdinalIgnoreCase)) == true);
    }
    public static void ValidateSaveExtension(byte[] bytes, string targetPath)
    {
        var extension = Path.GetExtension(targetPath);
        if (!ContentTypes.ContainsKey(extension)) throw new ArgumentException("Save workbooks as XLSX, XLTX, XLSM or XLTM. Legacy/OpenDocument imports must use a new modern workbook copy.");
        if (extension.Equals(".xlsx", StringComparison.OrdinalIgnoreCase) || extension.Equals(".xltx", StringComparison.OrdinalIgnoreCase))
            if (HasMacros(new ArchivePackage(bytes))) throw new DocumentOperationException("MACRO_PRESERVATION", "This workbook contains VBA or Excel macro-sheet parts. Choose XLSM or XLTM so macro parts are preserved; native Save As does not silently discard them.");
    }
    public static byte[] PrepareSave(byte[] bytes, string targetPath)
    {
        ValidateSaveExtension(bytes, targetPath); var desired = ContentTypes[Path.GetExtension(targetPath)]; var package = new ArchivePackage(bytes); var main = package.MainPart(); var types = package.Xml("[Content_Types].xml");
        var current = MainContentType(types, main) ?? throw new InvalidDataException("The workbook main part has no content type.");
        if (current == desired) return bytes;
        package.RequireEditable();
        var declaration = types.Root!.Elements(ArchivePackage.ContentTypes + "Override").FirstOrDefault(e => e.Attribute("PartName")?.Value == "/" + main);
        if (declaration is null) types.Root.Add(new XElement(ArchivePackage.ContentTypes + "Override", new XAttribute("PartName", "/" + main), new XAttribute("ContentType", desired)));
        else declaration.SetAttributeValue("ContentType", desired);
        package.SetXml("[Content_Types].xml", types); return package.Build();
    }
    private static string? MainContentType(XDocument types, string main) =>
        types.Root?.Elements(ArchivePackage.ContentTypes + "Override").FirstOrDefault(e => e.Attribute("PartName")?.Value == "/" + main)?.Attribute("ContentType")?.Value
        ?? types.Root?.Elements(ArchivePackage.ContentTypes + "Default").FirstOrDefault(e => string.Equals(e.Attribute("Extension")?.Value, Path.GetExtension(main).TrimStart('.'), StringComparison.OrdinalIgnoreCase))?.Attribute("ContentType")?.Value;
}
