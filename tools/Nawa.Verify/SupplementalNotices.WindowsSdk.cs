using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text.Json;

[assembly: InternalsVisibleTo("Nawa.Verify.Tests")]

namespace Nawa.Verify;

public static partial class SupplementalNotices
{
    internal const string WindowsSdkPackId = "Microsoft.Windows.SDK.NET.Ref";
    internal const string WindowsSdkPackVersion = "10.0.19041.57";
    internal const string WindowsSdkManifestRelative = "licenses/windows-sdk-net-ref/10.0.19041.57/manifest.json";
    // This is an explicit review pin, not a user-configurable exception to strict notices.
    internal const string WindowsSdkManifestSha256 = "65b777d01688ba617a87281bc61a46290c0e914e404440dc0f41c3f97479965a";

    // The expected hash is an internal seam for small, synthetic evidence fixtures. The
    // public publishing path above always supplies the single reviewed production pin.
    internal static SupplementalComponent ReadWindowsSdkNotices(string packageDirectory,string sourceRoot,string expectedManifestHash)
    {
        var manifest = PackageNotices.SafePath(Path.GetFullPath(sourceRoot),WindowsSdkManifestRelative)
            ?? throw new InvalidDataException("Unsafe Windows SDK notice manifest path.");
        var outputPrefix = "dotnet/" + WindowsSdkPackId + "/" + WindowsSdkPackVersion + "/";
        var manifestNotice = ReadNotice(manifest,outputPrefix + "manifest.json");
        if (!manifestNotice.Sha256.Equals(expectedManifestHash,StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Retained Windows SDK notice manifest hash mismatch; collect and review publisher terms for the exact runtime pack.");
        using var document = JsonDocument.Parse(File.ReadAllText(manifest),new JsonDocumentOptions { MaxDepth = 16 });
        var root = document.RootElement;
        if (root.GetProperty("schema").GetInt32() != 1 || root.GetProperty("package").GetString() != WindowsSdkPackId || root.GetProperty("version").GetString() != WindowsSdkPackVersion)
            throw new InvalidDataException("Retained Windows SDK notice evidence identifies an unreviewed runtime pack.");

        // Check actual restored bytes, including the publisher's package archive and nuspec.
        // A renamed directory or edited license URL cannot activate the fallback.
        var packageFiles = root.GetProperty("packageFiles").EnumerateArray().ToArray();
        if (packageFiles.Length == 0) throw new InvalidDataException("Windows SDK notice evidence has no package byte pins.");
        foreach (var file in packageFiles)
        {
            var relative = file.GetProperty("path").GetString()!;
            var path = PackageNotices.SafePath(packageDirectory,relative)
                ?? throw new InvalidDataException("Windows SDK package evidence escapes its package directory.");
            VerifyPinnedFile(path,file,128 * 1024 * 1024,"Windows SDK package byte hash mismatch: " + relative);
        }

        var component = new SupplementalComponent { Name = WindowsSdkPackId,Version = WindowsSdkPackVersion };
        component.Packages.Add(WindowsSdkPackId + "/" + WindowsSdkPackVersion);
        foreach (var source in root.GetProperty("sources").EnumerateArray())
        {
            if (!Uri.TryCreate(source.GetString(),UriKind.Absolute,out var uri) || uri.Scheme != "https")
                throw new InvalidDataException("Windows SDK publisher evidence must identify an HTTPS source.");
            component.Sources.Add(uri.AbsoluteUri);
        }
        if (component.Sources.Count == 0) throw new InvalidDataException("Windows SDK notice evidence has no publisher sources.");
        var directory = Path.GetDirectoryName(manifest)!;
        foreach (var file in root.GetProperty("files").EnumerateArray())
        {
            var relative = file.GetProperty("path").GetString()!;
            var path = PackageNotices.SafePath(directory,relative)
                ?? throw new InvalidDataException("Windows SDK notice evidence escapes its source directory.");
            VerifyPinnedFile(path,file,16 * 1024 * 1024,"Retained Windows SDK notice file hash mismatch: " + relative);
            component.Files.Add(ReadNotice(path,outputPrefix + relative));
        }
        if (component.Files.Count == 0) throw new InvalidDataException("Windows SDK notice evidence has no retained publisher license text.");
        component.Files.Add(manifestNotice);
        return component;
    }

    private static void VerifyPinnedFile(string path,JsonElement file,long maximumBytes,string mismatch)
    {
        if (!File.Exists(path)) throw new FileNotFoundException("Required Windows SDK package/license evidence is missing.",path);
        var length = new FileInfo(path).Length;
        if (length is <= 0 || length > maximumBytes || length != file.GetProperty("bytes").GetInt64()) throw new InvalidDataException(mismatch);
        using var stream = File.OpenRead(path);
        if (!Convert.ToHexStringLower(SHA256.HashData(stream)).Equals(file.GetProperty("sha256").GetString(),StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException(mismatch);
    }
}
