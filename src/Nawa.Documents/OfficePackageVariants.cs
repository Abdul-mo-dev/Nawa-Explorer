using System.Xml.Linq;

namespace Nawa.Documents;

/// <summary>Open XML file names and declarations remain consistent; macro parts never disappear implicitly.</summary>
public static class OfficePackageVariants
{
    private static readonly IReadOnlyDictionary<string, (string Kind, string Type)> Types = new Dictionary<string, (string, string)>(StringComparer.OrdinalIgnoreCase)
    {
        [".docx"] = ("docs", "application/vnd.openxmlformats-officedocument.wordprocessingml.document.main+xml"),
        [".dotx"] = ("docs", "application/vnd.openxmlformats-officedocument.wordprocessingml.template.main+xml"),
        [".docm"] = ("docs", "application/vnd.ms-word.document.macroEnabled.main+xml"),
        [".dotm"] = ("docs", "application/vnd.ms-word.template.macroEnabledTemplate.main+xml"),
        [".pptx"] = ("slides", "application/vnd.openxmlformats-officedocument.presentationml.presentation.main+xml"),
        [".ppsx"] = ("slides", "application/vnd.openxmlformats-officedocument.presentationml.slideshow.main+xml"),
        [".potx"] = ("slides", "application/vnd.openxmlformats-officedocument.presentationml.template.main+xml"),
        [".pptm"] = ("slides", "application/vnd.ms-powerpoint.presentation.macroEnabled.main+xml"),
        [".ppsm"] = ("slides", "application/vnd.ms-powerpoint.slideshow.macroEnabled.main+xml"),
        [".potm"] = ("slides", "application/vnd.ms-powerpoint.template.macroEnabled.main+xml")
    };
    public static bool IsPackagePath(string path) => Types.ContainsKey(Path.GetExtension(path)) || SpreadsheetPackageVariants.IsPackagePath(path);
    public static bool CanSave(string kind, string path) => kind switch
    {
        "docs" or "slides" => Types.TryGetValue(Path.GetExtension(path), out var entry) && entry.Kind == kind,
        "sheets" => SpreadsheetPackageVariants.IsPackagePath(path),
        "pdf" => Path.GetExtension(path).Equals(".pdf", StringComparison.OrdinalIgnoreCase),
        _ => DocumentEngine.KindForPath(path) == kind
    };
    public static byte[] PrepareSave(byte[] bytes, string kind, string path)
    {
        if (!CanSave(kind, path)) throw new DocumentOperationException("SAVE_AS_FORMAT", "Choose a supported native format for the editable copy. Changing a file extension does not convert a legacy document.");
        if (kind == "sheets") return SpreadsheetPackageVariants.PrepareSave(bytes, path);
        if (kind is not ("docs" or "slides")) return bytes;
        var extension = Path.GetExtension(path); var desired = Types[extension]; var package = new ArchivePackage(bytes);
        var types = package.Xml("[Content_Types].xml"); var main = package.MainPart();
        var declaration = types.Root?.Elements(ArchivePackage.ContentTypes + "Override").FirstOrDefault(x => (string?)x.Attribute("PartName") == "/" + main);
        var currentType = (string?)declaration?.Attribute("ContentType") ?? (string?)types.Root?.Elements(ArchivePackage.ContentTypes + "Default").FirstOrDefault(x => (string?)x.Attribute("Extension") == Path.GetExtension(main).TrimStart('.'))?.Attribute("ContentType");
        if (currentType is null) throw new InvalidDataException("The main Office content type is missing.");
        if (!extension.EndsWith('m') && package.Names.Any(x => x.EndsWith("vbaProject.bin", StringComparison.OrdinalIgnoreCase)))
            throw new DocumentOperationException("MACRO_PRESERVATION", "Choose a macro-enabled destination to preserve the existing VBA project. Nawa does not run imported macros or silently discard them.");
        if (currentType == desired.Type) return bytes;
        package.RequireEditable();
        if (declaration is null) types.Root!.Add(new XElement(ArchivePackage.ContentTypes + "Override", new XAttribute("PartName", "/" + main), new XAttribute("ContentType", desired.Type)));
        else declaration.SetAttributeValue("ContentType", desired.Type);
        package.SetXml("[Content_Types].xml", types); return package.Build();
    }
}
