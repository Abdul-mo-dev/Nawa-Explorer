using System.Security.Cryptography;
using System.Text.Json;

namespace Nawa.Verify;

public sealed record SourceAsset(string Path,string Sha256);

public sealed class SupplementalComponent
{
    public string Name { get; init; } = "";
    public string Version { get; init; } = "";
    public List<string> Sources { get; } = [];
    public List<string> Packages { get; } = [];
    public List<SourceAsset> Assets { get; } = [];
    public List<NoticeFile> Files { get; } = [];
}

public static partial class SupplementalNotices
{
    public static void AddSourceNotices(PackageReport report,string sourceRoot)
    {
        var directory = Path.Combine(Path.GetFullPath(sourceRoot),"licenses"); var manifest = Path.Combine(directory,"manifest.json");
        var copiedWordRenderer = report.ProjectReferences.Any(x => x.StartsWith("ProEdit.Rendering.Skia/",StringComparison.Ordinal) || x.StartsWith("Nawa.ProEdit.Rendering.Skia/",StringComparison.Ordinal));
        var requiredPackages = report.Packages.Where(x => x.LicenseStatus == "expression" && x.BundledNotices.Count == 0 ||
            x.Id.StartsWith("bblanchon.PDFium.",StringComparison.OrdinalIgnoreCase) || x.Id.Equals("Avalonia.Fonts.Inter",StringComparison.OrdinalIgnoreCase))
            .Select(x => x.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (!File.Exists(manifest))
        {
            if (requiredPackages.Count > 0 || copiedWordRenderer) throw new InvalidDataException("The source licenses/manifest.json is required to retain publisher and bundled component license text for: " + string.Join(", ",requiredPackages));
            return;
        }
        ReadManifest(manifest,directory,"upstream/",sourceRoot,report,requiredPackages);
        var contentDirectory = Path.Combine(Path.GetFullPath(sourceRoot),"content","licenses");
        var contentManifest = Path.Combine(contentDirectory,"manifest.json");
        var contentPackages = report.Packages.Where(x => x.Id is "MarkView.Avalonia" or "miPDFlib" or "LibVLCSharp" or "VideoLAN.LibVLC.Windows").Select(x => x.Id).ToArray();
        foreach (var id in contentPackages) requiredPackages.Add(id);
        if ((contentPackages.Length > 0 || copiedWordRenderer) && !File.Exists(contentManifest)) throw new InvalidDataException("content/licenses/manifest.json is required for copied native renderer source and native PDF/OCR components.");
        if (File.Exists(contentManifest)) ReadManifest(contentManifest,contentDirectory,"content/",sourceRoot,report,requiredPackages);
        if (requiredPackages.Count > 0) throw new InvalidDataException("Retained publisher/component license text is missing for: " + string.Join(", ",requiredPackages));
        if (report.ProjectReferences.Any(x => x.StartsWith("Nawa.Documents/",StringComparison.Ordinal)))
        {
            var fonts = Path.Combine(Path.GetFullPath(sourceRoot),"src","Nawa.Documents","Fonts");
            if (Directory.Exists(fonts)) foreach (var font in Directory.EnumerateFiles(fonts,"*",SearchOption.TopDirectoryOnly).Where(x => Path.GetExtension(x).ToLowerInvariant() is ".ttf" or ".otf" or ".ttc" or ".woff" or ".woff2"))
            {
                var relative = Path.GetRelativePath(Path.GetFullPath(sourceRoot),font).Replace('\\','/');
                if (!report.SupplementalComponents.SelectMany(x => x.Assets).Any(x => x.Path == relative)) throw new InvalidDataException("A bundled font has no verified source-asset/license entry: " + relative);
            }
        }
        foreach (var (name, relativeRoot, recursive) in new[] {
            ("Nawa.ProEdit.Rendering.Skia", "src/Nawa.ProEdit.Rendering.Skia", false),
            ("Nawa.ProEdit.Layout", "src/Nawa.ProEdit.Layout", true),
            ("Nawa.ProEdit.Editing", "src/Nawa.ProEdit.Editing", true),
            ("Nawa.ProEdit.Word.Editor", "src/Nawa.ProEdit.Word.Editor", true),
            ("Nawa.Presentation", "src/Nawa.Desktop/Controls/Equation", false) })
        {
            if (!report.ProjectReferences.Any(x => x.Split('/')[0] == name || x.Split('/')[0] == name.Replace("Nawa.", "", StringComparison.Ordinal))) continue;
            var directoryRoot = Path.Combine(Path.GetFullPath(sourceRoot), relativeRoot);
            if (!Directory.Exists(directoryRoot)) throw new InvalidDataException("The retained native source directory is missing: " + relativeRoot);
            foreach (var source in Directory.EnumerateFiles(directoryRoot,"*.cs",recursive ? SearchOption.AllDirectories : SearchOption.TopDirectoryOnly)
                .Where(path => !Path.GetRelativePath(directoryRoot, path).Split(Path.DirectorySeparatorChar).Any(part => part is "obj" or "bin")))
            {
                var relative = Path.GetRelativePath(Path.GetFullPath(sourceRoot),source).Replace('\\','/');
                if (!report.SupplementalComponents.SelectMany(x => x.Assets).Any(x => x.Path == relative)) throw new InvalidDataException("A retained native source has no verified attribution/hash entry: " + relative);
            }
        }
        if (File.Exists(Path.Combine(directory,"README.md"))) report.ProvenanceFiles.Add(ReadNotice(Path.Combine(directory,"README.md"),"upstream/README.md"));
    }

    private static void ReadManifest(string manifest,string directory,string outputPrefix,string sourceRoot,PackageReport report,HashSet<string> requiredPackages)
    {
        using var document = JsonDocument.Parse(File.ReadAllText(manifest));
        if (document.RootElement.GetProperty("schema").GetInt32() != 1) throw new InvalidDataException("Unsupported supplemental notice manifest schema.");
        var componentEntries = document.RootElement.GetProperty("components").EnumerateArray().ToArray();
        var declaredPackages = componentEntries.SelectMany(entry => entry.GetProperty("packages").EnumerateArray()).ToArray();
        foreach (var package in report.Packages)
        {
            var versions = declaredPackages.Where(declaration => package.Id.Equals(declaration.GetProperty("id").GetString(),StringComparison.OrdinalIgnoreCase)).Select(declaration => declaration.GetProperty("version").GetString()).ToArray();
            if (versions.Length > 0 && !versions.Contains(package.Version,StringComparer.OrdinalIgnoreCase))
                throw new InvalidDataException($"Supplemental notices for {package.Id} do not match restored version {package.Version}. Collect notices for the new version before distribution.");
        }
        foreach (var entry in componentEntries)
        {
            var declarations = entry.GetProperty("packages").EnumerateArray().ToArray();
            var projectMatch = entry.TryGetProperty("projects",out var projects) && projects.EnumerateArray().Any(project => report.ProjectReferences.Any(reference => reference.Split('/')[0] == project.GetString()));
            if (!projectMatch && !declarations.Any(declaration => report.Packages.Any(package => package.Id.Equals(declaration.GetProperty("id").GetString(),StringComparison.OrdinalIgnoreCase) && package.Version.Equals(declaration.GetProperty("version").GetString(),StringComparison.OrdinalIgnoreCase)))) continue;
            var component = new SupplementalComponent { Name = entry.GetProperty("name").GetString()!,Version = entry.GetProperty("version").GetString()! };
            foreach (var declaration in declarations)
            {
                var id = declaration.GetProperty("id").GetString()!; var version = declaration.GetProperty("version").GetString()!;
                var package = report.Packages.FirstOrDefault(x => x.Id.Equals(id,StringComparison.OrdinalIgnoreCase) && x.Version.Equals(version,StringComparison.OrdinalIgnoreCase));
                // A shared publisher notice may cover both Desktop and CLI dependencies.
                // Only packages actually present in this restored graph must match.
                if (package is null) continue;
                component.Packages.Add(package.Id + "/" + package.Version);
                requiredPackages.Remove(id);
            }
            foreach (var source in entry.GetProperty("sources").EnumerateArray())
            {
                if (!Uri.TryCreate(source.GetString(),UriKind.Absolute,out var url) || url.Scheme is not ("http" or "https")) throw new InvalidDataException("Supplemental notice source must be an HTTP(S) URL.");
                component.Sources.Add(url.AbsoluteUri);
            }
            foreach (var file in entry.GetProperty("files").EnumerateArray())
            {
                var relative = file.GetProperty("path").GetString()!;
                var path = PackageNotices.SafePath(directory,relative) ?? throw new InvalidDataException("Supplemental notice path escapes its source directory.");
                var notice = ReadNotice(path,outputPrefix + relative);
                if (!notice.Sha256.Equals(file.GetProperty("sha256").GetString(),StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("Supplemental notice hash mismatch: " + relative);
                component.Files.Add(notice);
            }
            if (entry.TryGetProperty("sourceFiles",out var assets)) foreach (var asset in assets.EnumerateArray())
            {
                var relative = asset.GetProperty("path").GetString()!;
                var path = PackageNotices.SafePath(sourceRoot,relative) ?? throw new InvalidDataException("Source asset path escapes the standalone directory.");
                if (!File.Exists(path) || new FileInfo(path).Length is 0 or > 64 * 1024 * 1024) throw new InvalidDataException("A required source asset is missing or exceeds 64 MiB: " + relative);
                using var stream = File.OpenRead(path); var hash = Convert.ToHexStringLower(SHA256.HashData(stream));
                if (!hash.Equals(asset.GetProperty("sha256").GetString(),StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("Source asset hash mismatch: " + relative);
                component.Assets.Add(new(relative.Replace('\\','/'),hash));
            }
            if (component.Files.Count == 0) throw new InvalidDataException("Supplemental component has no retained notice files: " + component.Name);
            report.SupplementalComponents.Add(component);
        }
        report.ProvenanceFiles.Add(ReadNotice(manifest,outputPrefix + "manifest.json"));
    }

    public static void AddPublishedRuntimeNotices(PackageReport report,string distributionDirectory,string? sourceRoot = null)
    {
        distributionDirectory = Path.GetFullPath(distributionDirectory);
        if (!new[] { "coreclr.dll","libcoreclr.so","libcoreclr.dylib" }.Any(name => File.Exists(Path.Combine(distributionDirectory,name)))) return;
        var dependencies = new[] { "Nawa.deps.json","Nawa.Desktop.deps.json" }.Select(name => Path.Combine(distributionDirectory,name)).FirstOrDefault(File.Exists);
        if (dependencies is null)
        {
            var candidates = Directory.EnumerateFiles(distributionDirectory,"*.runtimeconfig.json").Select(path => path[..^".runtimeconfig.json".Length] + ".deps.json").Where(File.Exists).ToArray();
            if (candidates.Length == 1) dependencies = candidates[0];
        }
        if (dependencies is null) throw new InvalidDataException("Self-contained output has no unambiguous application dependency manifest; cannot identify its runtime notice version.");
        using var document = JsonDocument.Parse(File.ReadAllText(dependencies));
        var packs = document.RootElement.GetProperty("libraries").EnumerateObject().Where(x => x.Name.StartsWith("runtimepack.",StringComparison.OrdinalIgnoreCase)).ToArray();
        if (packs.Length == 0) throw new InvalidDataException("Cannot identify the self-contained runtime pack in the published dependency graph.");
        foreach (var pack in packs)
        {
            var identity = pack.Name["runtimepack.".Length..]; var separator = identity.LastIndexOf('/');
            if (separator <= 0) throw new InvalidDataException("Invalid published runtime pack identity.");
            var id = identity[..separator]; var version = identity[(separator + 1)..];
            var path = report.PackageFolders.Select(root => PackageNotices.SafePath(root,id.ToLowerInvariant() + "/" + version.ToLowerInvariant())).FirstOrDefault(candidate => candidate is not null && Directory.Exists(candidate))
                ?? throw new DirectoryNotFoundException("Restore the matching runtime pack to retain its license text: " + identity);
            var files = Directory.EnumerateFiles(path,"*",SearchOption.TopDirectoryOnly).ToArray();
            var license = files.FirstOrDefault(file => Path.GetFileName(file).Equals("LICENSE.TXT",StringComparison.OrdinalIgnoreCase));
            var thirdParty = files.FirstOrDefault(file => Path.GetFileName(file).Equals("THIRDPARTYNOTICES.TXT",StringComparison.OrdinalIgnoreCase) || Path.GetFileName(file).Equals("THIRD-PARTY-NOTICES.TXT",StringComparison.OrdinalIgnoreCase));
            if (license is null || thirdParty is null)
            {
                // The Windows SDK targeting/runtime pack declares its publisher terms by URL,
                // unlike the .NET runtime packs. Only this reviewed, byte-pinned package may
                // use retained publisher evidence; missing ordinary runtime notices still fail.
                if (id.Equals(WindowsSdkPackId,StringComparison.OrdinalIgnoreCase) && version == WindowsSdkPackVersion)
                {
                    if (sourceRoot is null) throw new InvalidDataException("The standalone source root is required for retained Windows SDK runtime notices: " + identity);
                    report.SupplementalComponents.Add(ReadWindowsSdkNotices(path,sourceRoot,WindowsSdkManifestSha256));
                    continue;
                }
                throw new InvalidDataException("Runtime pack license/third-party notices are missing: " + identity);
            }
            var component = new SupplementalComponent { Name = id,Version = version };
            component.Sources.Add("https://www.nuget.org/packages/" + Uri.EscapeDataString(id) + "/" + Uri.EscapeDataString(version));
            component.Files.Add(ReadNotice(license,"dotnet/" + id + "/" + version + "/" + Path.GetFileName(license)));
            component.Files.Add(ReadNotice(thirdParty,"dotnet/" + id + "/" + version + "/" + Path.GetFileName(thirdParty)));
            report.SupplementalComponents.Add(component);
        }
    }

    private static NoticeFile ReadNotice(string path,string relative)
    {
        if (!File.Exists(path)) throw new FileNotFoundException("Required supplemental license/notice file is missing.",path);
        var info = new FileInfo(path); if (info.Length is 0 or > 16 * 1024 * 1024) throw new InvalidDataException("Unexpected supplemental notice size: " + relative);
        using var stream = File.OpenRead(path);
        return new NoticeFile { SourcePath = path,RelativePath = relative.Replace('\\','/'),Sha256 = Convert.ToHexStringLower(SHA256.HashData(stream)) };
    }
}
