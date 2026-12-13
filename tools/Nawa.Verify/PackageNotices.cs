using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace Nawa.Verify;

public sealed class PackageReport
{
    public string AssetsFile { get; init; } = "";
    public List<string> Targets { get; } = [];
    public List<PackageNotice> Packages { get; } = [];
    public List<string> ProjectReferences { get; } = [];
    public List<SupplementalComponent> SupplementalComponents { get; } = [];
    public List<NoticeFile> ProvenanceFiles { get; } = [];
    [JsonIgnore] public List<string> PackageFolders { get; } = [];
}

public sealed class PackageNotice
{
    public string Id { get; init; } = "";
    public string Version { get; init; } = "";
    public bool HasRuntimeAssets { get; set; }
    public List<string> RuntimeTargets { get; } = [];
    public string LicenseStatus { get; set; } = "unknown";
    public string License { get; set; } = "Unknown";
    public string? LicenseUrl { get; set; }
    public string? ProjectUrl { get; set; }
    public string? RepositoryUrl { get; set; }
    public string? Authors { get; set; }
    public string? Copyright { get; set; }
    public List<NoticeFile> BundledNotices { get; } = [];
    public List<string> Warnings { get; } = [];
}

public sealed class NoticeFile
{
    public string RelativePath { get; init; } = "";
    public string Sha256 { get; init; } = "";
    [JsonIgnore] public string SourcePath { get; init; } = "";
}

/// <summary>Offline inventory of the restored dependency graph and publisher-supplied license metadata.</summary>
public static class PackageNotices
{
    private const long MaximumNoticeBytes = 4 * 1024 * 1024;
    private static readonly Regex SafeName = new(@"^[A-Za-z0-9_.+\-]+$",RegexOptions.CultureInvariant,TimeSpan.FromSeconds(1));
    private static readonly Regex NoticeName = new(@"(?:^|[-_. ])(?:licen[sc]es?|notices?|copying|copyright|third[-_. ]?party)(?:$|[-_. ])",RegexOptions.IgnoreCase | RegexOptions.CultureInvariant,TimeSpan.FromSeconds(1));

    public static PackageReport Read(string assetsFile)
    {
        assetsFile = Path.GetFullPath(assetsFile);
        if (!File.Exists(assetsFile)) throw new FileNotFoundException("Restore the Desktop project first; its NuGet assets file was not found.",assetsFile);
        using var stream = File.OpenRead(assetsFile);
        using var document = JsonDocument.Parse(stream,new JsonDocumentOptions { MaxDepth = 128 });
        var root = document.RootElement;
        if (!root.TryGetProperty("libraries",out var libraries) || libraries.ValueKind != JsonValueKind.Object || !root.TryGetProperty("targets",out var targets) || targets.ValueKind != JsonValueKind.Object)
            throw new InvalidDataException("The file is not a restored NuGet project.assets.json graph.");
        var report = new PackageReport { AssetsFile = assetsFile };
        report.ProjectReferences.AddRange(libraries.EnumerateObject().Where(x => Text(x.Value,"type") == "project").Select(x => x.Name).Order(StringComparer.Ordinal));
        report.Targets.AddRange(targets.EnumerateObject().Select(x => x.Name).Order(StringComparer.Ordinal));
        var folders = root.TryGetProperty("packageFolders",out var packageFolders) && packageFolders.ValueKind == JsonValueKind.Object
            ? packageFolders.EnumerateObject().Select(x => Path.GetFullPath(x.Name)).ToArray() : [];
        report.PackageFolders.AddRange(folders);
        foreach (var library in libraries.EnumerateObject().Where(x => Text(x.Value,"type") == "package").OrderBy(x => x.Name,StringComparer.OrdinalIgnoreCase))
        {
            var separator = library.Name.LastIndexOf('/');
            if (separator < 1 || separator == library.Name.Length - 1) throw new InvalidDataException("Invalid package identity in assets graph: " + library.Name);
            var package = new PackageNotice { Id = library.Name[..separator],Version = library.Name[(separator + 1)..] };
            if (!SafeName.IsMatch(package.Id) || !SafeName.IsMatch(package.Version)) throw new InvalidDataException("Unsafe package identity in assets graph: " + library.Name);
            report.Packages.Add(package);
            foreach (var target in targets.EnumerateObject())
            {
                if (!target.Value.TryGetProperty(library.Name,out var item)) continue;
                if (new[] { "runtime","native","runtimeTargets","resource" }.Any(section => HasAssets(item,section)))
                { package.HasRuntimeAssets = true; package.RuntimeTargets.Add(target.Name); }
            }
            var relative = Text(library.Value,"path") ?? package.Id.ToLowerInvariant() + "/" + package.Version.ToLowerInvariant();
            var packageDirectory = folders.Select(folder => SafePath(folder,relative)).FirstOrDefault(x => x is not null && Directory.Exists(x));
            if (packageDirectory is null)
            { package.Warnings.Add("Package directory is unavailable. Restore packages before generating distribution notices."); continue; }
            var files = library.Value.TryGetProperty("files",out var listed) && listed.ValueKind == JsonValueKind.Array
                ? listed.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()!).ToArray() : [];
            var nuspec = files.Where(x => x.EndsWith(".nuspec",StringComparison.OrdinalIgnoreCase)).Select(x => SafePath(packageDirectory,x)).FirstOrDefault(x => x is not null && File.Exists(x));
            nuspec ??= Directory.EnumerateFiles(packageDirectory,"*.nuspec",SearchOption.TopDirectoryOnly).FirstOrDefault();
            if (nuspec is null)
            { package.Warnings.Add("NuGet package metadata (.nuspec) is missing."); continue; }
            var metadata = SourceAudit.ReadXml(nuspec).Root?.Elements().FirstOrDefault(x => x.Name.LocalName == "metadata")
                ?? throw new InvalidDataException("Package metadata has no metadata element: " + library.Name);
            string? Value(string name) => metadata.Elements().FirstOrDefault(x => x.Name.LocalName == name)?.Value.Trim() is { Length: > 0 } value ? value : null;
            package.Authors = Value("authors"); package.Copyright = Value("copyright");
            package.ProjectUrl = HttpUrl(Value("projectUrl"));
            package.RepositoryUrl = HttpUrl(metadata.Elements().FirstOrDefault(x => x.Name.LocalName == "repository")?.Attribute("url")?.Value);
            package.ProjectUrl ??= package.RepositoryUrl;
            if (package.ProjectUrl is null) package.Warnings.Add("No HTTP(S) project or repository URL is declared by this package.");
            package.LicenseUrl = HttpUrl(Value("licenseUrl"));
            var license = metadata.Elements().FirstOrDefault(x => x.Name.LocalName == "license");
            var licenseValue = license?.Value.Trim(); var licenseType = license?.Attribute("type")?.Value;
            string? declaredLicenseFile = null;
            if (licenseType == "expression" && !string.IsNullOrWhiteSpace(licenseValue))
            { package.LicenseStatus = "expression"; package.License = licenseValue; }
            else if (licenseType == "file" && !string.IsNullOrWhiteSpace(licenseValue))
            {
                declaredLicenseFile = licenseValue;
                var licensePath = SafePath(packageDirectory,licenseValue);
                if (licensePath is not null && File.Exists(licensePath)) { package.LicenseStatus = "file"; package.License = "Bundled file: " + licenseValue; }
                else package.Warnings.Add("The declared bundled license file is missing or escapes the package directory: " + licenseValue);
            }
            else if (package.LicenseUrl is not null)
            { package.LicenseStatus = "legacy-url"; package.License = "Legacy license URL"; package.Warnings.Add("Only a legacy license URL is declared; review the referenced terms and retain required text before distribution."); }
            else package.Warnings.Add("No usable license expression, bundled license file, or license URL is declared.");

            foreach (var relativeFile in files.Where(IsNoticeFile).Concat(declaredLicenseFile is null ? [] : new[] { declaredLicenseFile }).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.Ordinal))
            {
                var noticePath = SafePath(packageDirectory,relativeFile);
                if (noticePath is null || !File.Exists(noticePath)) { package.Warnings.Add("Bundled notice file is missing or has an unsafe path: " + relativeFile); continue; }
                var info = new FileInfo(noticePath);
                if (info.Length > MaximumNoticeBytes) { package.Warnings.Add("Bundled notice exceeds the 4 MiB text limit and requires manual review: " + relativeFile); continue; }
                var bytes = File.ReadAllBytes(noticePath);
                if (bytes.Contains((byte)0)) { package.Warnings.Add("Bundled notice is not plain UTF-8/ASCII text and requires manual review: " + relativeFile); continue; }
                package.BundledNotices.Add(new NoticeFile { RelativePath = relativeFile.Replace('\\','/'),SourcePath = noticePath,Sha256 = Convert.ToHexStringLower(SHA256.HashData(bytes)) });
            }
            if (package.LicenseStatus == "file" && !package.BundledNotices.Any(x => x.RelativePath.Equals(declaredLicenseFile?.Replace('\\','/'),StringComparison.OrdinalIgnoreCase)))
            { package.LicenseStatus = "unknown"; package.License = "Declared license file could not be retained"; }
        }
        if (report.Packages.Count == 0) throw new InvalidDataException("The assets graph contains no NuGet package dependencies.");
        return report;
    }

    public static void CopyBundledNotices(PackageReport report,string outputDirectory)
    {
        outputDirectory = Path.GetFullPath(outputDirectory); Directory.CreateDirectory(outputDirectory);
        foreach (var item in report.Packages.SelectMany(package => package.BundledNotices.Select(notice => (notice,relative: package.Id + "/" + package.Version + "/" + notice.RelativePath)))
            .Concat(report.SupplementalComponents.SelectMany(component => component.Files.Select(notice => (notice,relative: notice.RelativePath))))
            .Concat(report.ProvenanceFiles.Select(notice => (notice,relative: notice.RelativePath))))
            {
                var notice = item.notice;
                var destination = SafePath(outputDirectory,item.relative)
                    ?? throw new InvalidDataException("Unsafe bundled notice destination.");
                Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                var bytes = File.ReadAllBytes(notice.SourcePath);
                if (!Convert.ToHexStringLower(SHA256.HashData(bytes)).Equals(notice.Sha256,StringComparison.Ordinal)) throw new IOException("Package notice changed while generating the report: " + notice.RelativePath);
                File.WriteAllBytes(destination,bytes);
            }
    }

    public static string Markdown(PackageReport report,string? outputFile = null,string? licensesDirectory = null)
    {
        var result = new StringBuilder();
        result.AppendLine("# Third-party package notices").AppendLine();
        result.AppendLine("This inventory is generated from the selected restored Nawa NuGet dependency graph and each installed package's own metadata. It includes resolved runtime/native dependencies and build-only or metadata packages so that dependency-only packages are not omitted. Package authors supply the license declarations shown below; a declaration is not a legal determination.").AppendLine();
        result.AppendLine("The table covers the targets in this assets graph. A runtime-specific publish can include a subset. The .NET runtime, operating system, fonts and third-party components bundled inside native libraries can carry additional terms: retain their shipped license and notice files as well. This command performs no network or vulnerability scan.").AppendLine();
        result.AppendLine("Targets: " + string.Join(", ",report.Targets.Select(x => "`" + x.Replace("`", "") + "`"))).AppendLine();
        result.AppendLine($"Resolved packages: **{report.Packages.Count}**. Packages with runtime/native assets: **{report.Packages.Count(x => x.HasRuntimeAssets)}**. Unknown licenses: **{report.Packages.Count(x => x.LicenseStatus == "unknown")}**.").AppendLine();
        if (report.SupplementalComponents.Count > 0)
        {
            result.AppendLine("## Upstream component and runtime notices").AppendLine();
            result.AppendLine("The additional files below retain publisher license text, copied-source attributions and native component notices that are not fully represented by a NuGet license expression. The source manifests record exact package versions, upstream source URLs and SHA-256 hashes; PDFium archive binaries were compared with the resolved NuGet native binaries when those source notices were collected.").AppendLine();
            foreach (var notice in report.ProvenanceFiles) result.AppendLine("- " + NoticeLink(notice.RelativePath,notice.RelativePath,outputFile,licensesDirectory));
            result.AppendLine();
            foreach (var component in report.SupplementalComponents)
            {
                result.AppendLine("### " + Escape(component.Name) + " — " + Escape(component.Version)).AppendLine();
                if (component.Packages.Count > 0) result.AppendLine("Applies to: " + string.Join(", ",component.Packages.Select(Escape)) + ".").AppendLine();
                foreach (var source in component.Sources) result.AppendLine("Source: <" + source + ">").AppendLine();
                foreach (var notice in component.Files) result.AppendLine("- " + NoticeLink(notice.RelativePath,notice.RelativePath,outputFile,licensesDirectory) + " — SHA-256 `" + notice.Sha256 + "`");
                if (component.Assets.Count > 0)
                {
                    result.AppendLine().AppendLine("Verified source assets embedded in the application:").AppendLine();
                    foreach (var asset in component.Assets) result.AppendLine("- `" + asset.Path.Replace("`","") + "` — SHA-256 `" + asset.Sha256 + "`");
                }
                result.AppendLine();
            }
        }
        result.AppendLine("## NuGet package declarations").AppendLine();
        result.AppendLine("| Package | Version | Asset scope | Declared license | Project |").AppendLine("| --- | --- | --- | --- | --- |");
        foreach (var package in report.Packages)
            result.AppendLine($"| [{Escape(package.Id)}](https://www.nuget.org/packages/{Uri.EscapeDataString(package.Id)}/{Uri.EscapeDataString(package.Version)}) | {Escape(package.Version)} | {(package.HasRuntimeAssets ? "Runtime/native" : "Build/metadata")} | {Escape(package.License)} | {(package.ProjectUrl is null ? "Unknown" : "[Project](<" + package.ProjectUrl + ">)")} |");
        result.AppendLine().AppendLine("## Package details and retained text").AppendLine();
        foreach (var package in report.Packages)
        {
            result.AppendLine("### " + Escape(package.Id) + " " + Escape(package.Version)).AppendLine();
            result.AppendLine("License metadata: **" + Escape(package.License) + "** (" + package.LicenseStatus + ").").AppendLine();
            if (!string.IsNullOrWhiteSpace(package.Authors)) result.AppendLine("Authors: " + Escape(package.Authors)).AppendLine();
            if (!string.IsNullOrWhiteSpace(package.Copyright)) result.AppendLine(Escape(package.Copyright)).AppendLine();
            if (package.ProjectUrl is not null) result.AppendLine("Project: <" + package.ProjectUrl + ">").AppendLine();
            if (package.RepositoryUrl is not null && package.RepositoryUrl != package.ProjectUrl) result.AppendLine("Repository: <" + package.RepositoryUrl + ">").AppendLine();
            if (package.LicenseUrl is not null) result.AppendLine("Declared license URL: <" + package.LicenseUrl + ">").AppendLine();
            if (package.BundledNotices.Count > 0)
            {
                result.AppendLine("Bundled text retained verbatim:").AppendLine();
                foreach (var notice in package.BundledNotices)
                {
                    string label = Escape(notice.RelativePath);
                    if (outputFile is not null && licensesDirectory is not null)
                    {
                        var path = Path.Combine(Path.GetFullPath(licensesDirectory),package.Id,package.Version,notice.RelativePath.Replace('/',Path.DirectorySeparatorChar));
                        var relative = Path.GetRelativePath(Path.GetDirectoryName(Path.GetFullPath(outputFile))!,path).Replace('\\','/');
                        var link = string.Join('/',relative.Split('/').Select(Uri.EscapeDataString));
                        label = "[" + label + "](" + link + ")";
                    }
                    result.AppendLine("- " + label + " — SHA-256 `" + notice.Sha256 + "`");
                }
                result.AppendLine();
            }
            else
            {
                var retained = report.SupplementalComponents.Where(x => x.Packages.Contains(package.Id + "/" + package.Version,StringComparer.OrdinalIgnoreCase)).ToArray();
                if (retained.Length > 0)
                {
                    result.AppendLine("Publisher/component text retained from the upstream source manifest:").AppendLine();
                    foreach (var notice in retained.SelectMany(x => x.Files).DistinctBy(x => x.RelativePath)) result.AppendLine("- " + NoticeLink(notice.RelativePath,notice.RelativePath,outputFile,licensesDirectory));
                    result.AppendLine();
                }
                else result.AppendLine("No separate license/notice text file was listed in the restored package. Review the declared license and retain any additional notices required by the publisher.").AppendLine();
            }
            if (package.Warnings.Count > 0)
            { result.AppendLine("Review required:").AppendLine(); foreach (var warning in package.Warnings) result.AppendLine("- " + Escape(warning)); result.AppendLine(); }
        }
        return result.ToString();
    }

    private static bool HasAssets(JsonElement item,string name) => item.TryGetProperty(name,out var assets) && assets.ValueKind == JsonValueKind.Object && assets.EnumerateObject().Any(x => !x.Name.EndsWith("/_._",StringComparison.Ordinal) && x.Name != "_._");
    private static string? Text(JsonElement element,string name) => element.TryGetProperty(name,out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
    private static string? HttpUrl(string? value) => Uri.TryCreate(value,UriKind.Absolute,out var uri) && uri.Scheme is "http" or "https" ? uri.AbsoluteUri : null;
    private static string Escape(string value) => value.Replace("\\","\\\\").Replace("|","\\|").Replace("[","\\[").Replace("]","\\]").Replace("*","\\*").Replace("_","\\_").Replace("<","&lt;").Replace(">","&gt;").Replace("\r", "").Replace("\n", " ");
    private static bool IsNoticeFile(string path)
    {
        var name = Path.GetFileName(path.Replace('\\','/'));
        var extension = Path.GetExtension(name).ToLowerInvariant();
        var noticeDirectory = path.Replace('\\','/').Split('/').SkipLast(1).Any(component => NoticeName.IsMatch(component));
        return (extension is "" or ".txt" or ".md" or ".rst" or ".html" or ".htm") && (NoticeName.IsMatch(name) || noticeDirectory);
    }
    private static string NoticeLink(string label,string relative,string? outputFile,string? licensesDirectory)
    {
        if (outputFile is null || licensesDirectory is null) return Escape(label);
        var path = Path.Combine(Path.GetFullPath(licensesDirectory),relative.Replace('/',Path.DirectorySeparatorChar));
        var link = Path.GetRelativePath(Path.GetDirectoryName(Path.GetFullPath(outputFile))!,path).Replace('\\','/');
        return "[" + Escape(label) + "](" + string.Join('/',link.Split('/').Select(Uri.EscapeDataString)) + ")";
    }
    internal static string? SafePath(string root,string relative)
    {
        if (string.IsNullOrWhiteSpace(relative) || Path.IsPathRooted(relative) || relative.StartsWith('/') || relative.StartsWith('\\') || relative.Contains(':')) return null;
        root = Path.GetFullPath(root);
        var components = relative.Replace('\\','/').Split('/',StringSplitOptions.RemoveEmptyEntries);
        if (components.Any(x => x is "." or "..")) return null;
        var path = Path.GetFullPath(Path.Combine(root,Path.Combine(components)));
        if (!SourceAudit.Within(root,path)) return null;
        // Cache root symlinks are legitimate; individual package files must stay inside that package.
        var current = root;
        foreach (var part in components)
        {
            current = Path.Combine(current,part);
            FileSystemInfo item = Directory.Exists(current) ? new DirectoryInfo(current) : new FileInfo(current);
            if (item.Exists && item.LinkTarget is not null) return null;
        }
        return path;
    }
}
