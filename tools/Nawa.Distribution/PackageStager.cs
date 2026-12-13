using System.Security.Cryptography;
using System.Text.Json;
using System.Reflection.PortableExecutable;
using SkiaSharp;

namespace Nawa.Distribution;

public static class PackageStager
{
    public static async Task StageAsync(PackageDescription description, string publishDirectory, string destination, string icon, CancellationToken ct = default)
    {
        description.Validate();
        publishDirectory = Path.GetFullPath(publishDirectory); destination = Path.GetFullPath(destination);
        if (!Directory.Exists(publishDirectory)) throw new DirectoryNotFoundException("Publish the Windows applications first.");
        if (Within(publishDirectory, destination) || Within(destination, publishDirectory)) throw new ArgumentException("Staging must be separate from the published application.");
        if (File.Exists(destination) || Directory.Exists(destination)) throw new IOException("The staging destination already exists. Select a new directory.");
        foreach (var required in new[] { "Nawa.exe", "Nawa.runtimeconfig.json", "cli/nawa.exe", "cli/nawa.runtimeconfig.json", "ocr/nawa-ocr.exe", "ocr/nawa-ocr.runtimeconfig.json", "THIRD-PARTY-NOTICES.md" })
            if (!File.Exists(Path.Combine(publishDirectory, required))) throw new FileNotFoundException("The Windows publication is incomplete: " + required);
        foreach (var executable in new[] { "Nawa.exe", "cli/nawa.exe", "ocr/nawa-ocr.exe" })
        {
            using var stream = File.OpenRead(Path.Combine(publishDirectory, executable)); using var image = new PEReader(stream);
            var expected = description.Architecture == "arm64" ? Machine.Arm64 : Machine.Amd64;
            if (image.PEHeaders.PEHeader is null || image.PEHeaders.CoffHeader.Machine != expected)
                throw new InvalidDataException(executable + " does not match the Windows package architecture.");
        }
        // Verify each included executable has a self-contained runtime instead of relying on a build machine's SDK.
        foreach (var runtime in new[] { "Nawa.runtimeconfig.json", "cli/nawa.runtimeconfig.json", "ocr/nawa-ocr.runtimeconfig.json" })
        {
            using var document = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(publishDirectory, runtime), ct));
            if (!document.RootElement.GetProperty("runtimeOptions").TryGetProperty("includedFrameworks", out var frameworks) || !frameworks.EnumerateArray().Any(x => x.GetProperty("name").GetString() == "Microsoft.NETCore.App"))
                throw new InvalidDataException(runtime + " does not describe a self-contained .NET application.");
        }
        var parent = Path.GetDirectoryName(destination)!; Directory.CreateDirectory(parent);
        var temporary = Path.Combine(parent, ".nawa-stage-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(temporary);
        try
        {
            var source = new DirectoryInfo(publishDirectory);
            if (source.LinkTarget is not null) throw new IOException("Use a regular publication directory, not a link.");
            await CopyDirectoryAsync(source, temporary, ct);
            var assets = Path.Combine(temporary, "Assets"); Directory.CreateDirectory(assets);
            CreateAssets(icon, assets);
            await File.WriteAllTextAsync(Path.Combine(temporary, "AppxManifest.xml"), description.CreateManifest().ToString(), ct);
            if (description.UpdateBaseUri is not null) await File.WriteAllTextAsync(Path.Combine(temporary, description.FeedFileName), description.CreateUpdateFeed().ToString(), ct);
            var inventory = new List<object>();
            foreach (var file in Directory.EnumerateFiles(temporary, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal))
            {
                await using var stream = File.OpenRead(file);
                inventory.Add(new { path = Path.GetRelativePath(temporary, file).Replace('\\', '/'), bytes = stream.Length, sha256 = Convert.ToHexString(await SHA256.HashDataAsync(stream, ct)).ToLowerInvariant() });
            }
            await File.WriteAllTextAsync(Path.Combine(temporary, "PACKAGE-CONTENTS.json"), JsonSerializer.Serialize(new { description.Identity, description.Publisher, description.Version, description.Architecture, signed = false, files = inventory }, new JsonSerializerOptions { WriteIndented = true }), ct);
            ct.ThrowIfCancellationRequested(); Directory.Move(temporary, destination);
        }
        finally { if (Directory.Exists(temporary)) Directory.Delete(temporary, true); }
    }

    private static async Task CopyDirectoryAsync(DirectoryInfo source, string destination, CancellationToken ct)
    {
        foreach (var item in source.EnumerateFileSystemInfos())
        {
            ct.ThrowIfCancellationRequested();
            if (item.LinkTarget is not null || (item.Attributes & FileAttributes.ReparsePoint) != 0) throw new IOException("A publication contains a link/reparse point: " + item.Name);
            if (item.Name is "AppxManifest.xml" or "AppxSignature.p7x" or "AppxBlockMap.xml" or "[Content_Types].xml" or "PACKAGE-CONTENTS.json") throw new IOException("Stage a fresh portable publication, not an existing package.");
            var target = Path.Combine(destination, item.Name);
            if (item is DirectoryInfo directory) { Directory.CreateDirectory(target); await CopyDirectoryAsync(directory, target, ct); }
            else
            {
                await using var input = new FileStream(item.FullName, FileMode.Open, FileAccess.Read, FileShare.Read, 131072, true);
                await using var output = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None, 131072, true);
                await input.CopyToAsync(output, ct);
            }
        }
    }

    public static void CreateAssets(string iconPath, string output)
    {
        var bytes = File.ReadAllBytes(iconPath);
        if (bytes.Length < 22 || BitConverter.ToUInt16(bytes, 0) != 0 || BitConverter.ToUInt16(bytes, 2) != 1) throw new InvalidDataException("A valid Nawa ICO source is required.");
        var count = BitConverter.ToUInt16(bytes, 4); byte[]? largest = null; var width = 0;
        for (var i = 0; i < count && 6 + (i + 1) * 16 <= bytes.Length; i++)
        {
            var offset = 6 + i * 16; var size = BitConverter.ToUInt32(bytes, offset + 8); var start = BitConverter.ToUInt32(bytes, offset + 12);
            var candidateWidth = bytes[offset] == 0 ? 256 : bytes[offset];
            if (start + (long)size > bytes.Length || size < 8 || candidateWidth <= width) continue;
            var content = bytes.AsSpan((int)start, (int)size);
            if (!content[..8].SequenceEqual(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 })) continue;
            largest = content.ToArray(); width = candidateWidth;
        }
        if (largest is null) throw new InvalidDataException("The Nawa icon must contain a PNG image.");
        using var image = SKImage.FromEncodedData(largest) ?? throw new InvalidDataException("The Nawa icon cannot be decoded.");
        Directory.CreateDirectory(output);
        foreach (var (name, size) in new[] { ("Square44x44Logo.png", 44), ("Square150x150Logo.png", 150), ("StoreLogo.png", 50) })
        {
            using var bitmap = new SKBitmap(size, size, SKColorType.Bgra8888, SKAlphaType.Premul);
            using var canvas = new SKCanvas(bitmap); canvas.Clear(SKColors.Transparent);
            canvas.DrawImage(image, new SKRect(0, 0, size, size), new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear));
            using var scaled = SKImage.FromBitmap(bitmap); using var data = scaled.Encode(SKEncodedImageFormat.Png, 100);
            using var stream = new FileStream(Path.Combine(output, name), FileMode.CreateNew); data.SaveTo(stream);
        }
    }

    private static bool Within(string root, string path) => Path.GetFullPath(path).Equals(Path.GetFullPath(root), StringComparison.OrdinalIgnoreCase) || Path.GetFullPath(path).StartsWith(Path.TrimEndingDirectorySeparator(Path.GetFullPath(root)) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
}
