using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using Xunit;

namespace Nawa.Verify.Tests;

public sealed class WindowsSdkNoticeTests : IDisposable
{
    private readonly string root = Path.Combine(Path.GetTempPath(),"nawa-sdk-notices-" + Guid.NewGuid().ToString("N"));
    private string PackageDirectory => Path.Combine(root,"packages","microsoft.windows.sdk.net.ref",SupplementalNotices.WindowsSdkPackVersion);
    private string EvidenceDirectory => Path.GetDirectoryName(Path.Combine(root,SupplementalNotices.WindowsSdkManifestRelative))!;

    [Fact]
    public void ExactEvidencePreservesPublisherTermsAndRuntimeAttributionInDistribution()
    {
        var pin = Fixture();
        var component = SupplementalNotices.ReadWindowsSdkNotices(PackageDirectory,root,pin);
        Assert.Equal(SupplementalNotices.WindowsSdkPackId,component.Name);
        Assert.Equal(SupplementalNotices.WindowsSdkPackVersion,component.Version);
        Assert.Equal(4,component.Files.Count);
        Assert.Contains(component.Sources,source => source == "https://learn.microsoft.com/en-us/legal/windows-sdk/license");
        var report = new PackageReport(); report.SupplementalComponents.Add(component);
        var output = Path.Combine(root,"distribution","licenses");
        PackageNotices.CopyBundledNotices(report,output);
        var prefix = Path.Combine(output,"dotnet",SupplementalNotices.WindowsSdkPackId,SupplementalNotices.WindowsSdkPackVersion);
        Assert.Equal("fixture publisher SDK terms\n",File.ReadAllText(Path.Combine(prefix,"SDK-LICENSE.txt")));
        Assert.Equal("fixture exact-version C#/WinRT attribution\n",File.ReadAllText(Path.Combine(prefix,"CsWinRT-NOTICE.txt")));
        Assert.Equal(pin,Hash(Path.Combine(prefix,"manifest.json")));
    }

    [Fact]
    public void ChangedPackageBytesCannotReuseTheReviewedTerms()
    {
        var pin = Fixture();
        // The length is deliberately unchanged: verification must compare the bytes.
        File.WriteAllText(Path.Combine(PackageDirectory,"package.nupkg"),"modified package archive\n");
        Assert.Contains("package byte hash mismatch",Assert.Throws<InvalidDataException>(() => SupplementalNotices.ReadWindowsSdkNotices(PackageDirectory,root,pin)).Message);
    }

    [Fact]
    public void ChangedRetainedLicenseOrManifestFailsClosed()
    {
        var pin = Fixture();
        File.AppendAllText(Path.Combine(EvidenceDirectory,"SDK-LICENSE.txt"),"changed");
        Assert.Contains("notice file hash mismatch",Assert.Throws<InvalidDataException>(() => SupplementalNotices.ReadWindowsSdkNotices(PackageDirectory,root,pin)).Message);
        pin = Fixture();
        File.AppendAllText(Path.Combine(EvidenceDirectory,"manifest.json")," ");
        Assert.Contains("manifest hash mismatch",Assert.Throws<InvalidDataException>(() => SupplementalNotices.ReadWindowsSdkNotices(PackageDirectory,root,pin)).Message);
    }

    [Fact]
    public void RemovedPackageEvidenceCannotBeReplacedByOnlyAVersionString()
    {
        var pin = Fixture(); File.Delete(Path.Combine(PackageDirectory,"package.nuspec"));
        Assert.Throws<FileNotFoundException>(() => SupplementalNotices.ReadWindowsSdkNotices(PackageDirectory,root,pin));
    }

    [Theory]
    [InlineData("packageFiles")]
    [InlineData("files")]
    public void EvidenceCannotReadOutsideItsDeclaredDirectory(string section)
    {
        Fixture();
        var manifest = Path.Combine(EvidenceDirectory,"manifest.json");
        var json = JsonNode.Parse(File.ReadAllText(manifest))!.AsObject();
        json[section]![0]!["path"] = "../outside.txt";
        File.WriteAllText(manifest,json.ToJsonString());
        Assert.Contains("escapes",Assert.Throws<InvalidDataException>(() => SupplementalNotices.ReadWindowsSdkNotices(PackageDirectory,root,Hash(manifest))).Message);
    }

    [Theory]
    [InlineData("Microsoft.Windows.SDK.NET.Ref","10.0.19041.58")]
    [InlineData("Unreviewed.Windows.SDK.NET.Ref","10.0.19041.57")]
    [InlineData("Microsoft.NETCore.App.Runtime.win-x64","10.0.16")]
    public void PublicPublishingDoesNotGeneralizeTheFallback(string id,string version)
    {
        Fixture();
        var report = PublishedReport(id,version);
        Assert.Contains("license/third-party notices are missing",Assert.Throws<InvalidDataException>(() => SupplementalNotices.AddPublishedRuntimeNotices(report,Path.Combine(root,"distribution"),root)).Message);
        Assert.Empty(report.SupplementalComponents);
    }

    [Fact]
    public void PublicPublishingAlwaysUsesTheProductionPin()
    {
        Fixture();
        var report = PublishedReport(SupplementalNotices.WindowsSdkPackId,SupplementalNotices.WindowsSdkPackVersion);
        Assert.Contains("manifest hash mismatch",Assert.Throws<InvalidDataException>(() => SupplementalNotices.AddPublishedRuntimeNotices(report,Path.Combine(root,"distribution"),root)).Message);
        Assert.Contains("source root is required",Assert.Throws<InvalidDataException>(() => SupplementalNotices.AddPublishedRuntimeNotices(report,Path.Combine(root,"distribution"))).Message);
    }

    [Fact]
    public void ProductionCatalogRetainsTheOfficialTermsRedistAndExactProjectionVersion()
    {
        var source = new DirectoryInfo(AppContext.BaseDirectory);
        while (source is not null && !File.Exists(Path.Combine(source.FullName,SupplementalNotices.WindowsSdkManifestRelative))) source = source.Parent;
        Assert.NotNull(source);
        var manifest = Path.Combine(source.FullName,SupplementalNotices.WindowsSdkManifestRelative);
        Assert.Equal(SupplementalNotices.WindowsSdkManifestSha256,Hash(manifest));
        using var json = JsonDocument.Parse(File.ReadAllText(manifest));
        Assert.Equal("10.0.19041.57",json.RootElement.GetProperty("version").GetString());
        Assert.Equal("8649ee3eeb2445ca2a36d80d878ef60b96a6c65d",json.RootElement.GetProperty("winrtSourceCommit").GetString());
        Assert.Contains(json.RootElement.GetProperty("packageFiles").EnumerateArray(),file => file.GetProperty("path").GetString()!.EndsWith(".nupkg",StringComparison.Ordinal));
        foreach (var file in json.RootElement.GetProperty("files").EnumerateArray())
        {
            var path = Path.Combine(Path.GetDirectoryName(manifest)!,file.GetProperty("path").GetString()!);
            Assert.Equal(file.GetProperty("bytes").GetInt64(),new FileInfo(path).Length);
            Assert.Equal(file.GetProperty("sha256").GetString(),Hash(path));
        }
        var evidence = Path.GetDirectoryName(manifest)!;
        Assert.Contains(@"EULAID:WIN10SDK.RTM.AUG\_2018\_en-US",File.ReadAllText(Path.Combine(evidence,"Windows-SDK-LICENSE.md")));
        var redist = File.ReadAllText(Path.Combine(evidence,"Windows-SDK-REDIST.md"));
        Assert.Contains("### Microsoft.Windows.SDK.NET.Ref",redist);
        Assert.Contains("lib/net8.0/Microsoft.Windows.SDK.NET.dll",redist);
        Assert.Contains("WinRT.Runtime.dll",redist);
        Assert.Contains("Copyright (c) Microsoft Corporation.",File.ReadAllText(Path.Combine(evidence,"CsWinRT-LICENSE.txt")));
    }

    private string Fixture()
    {
        Directory.CreateDirectory(PackageDirectory); Directory.CreateDirectory(EvidenceDirectory);
        File.WriteAllText(Path.Combine(PackageDirectory,"package.nupkg"),"reviewed package archive\n");
        File.WriteAllText(Path.Combine(PackageDirectory,"package.nuspec"),"fixture exact package metadata and publisher URL\n");
        File.WriteAllText(Path.Combine(EvidenceDirectory,"SDK-LICENSE.txt"),"fixture publisher SDK terms\n");
        File.WriteAllText(Path.Combine(EvidenceDirectory,"SDK-REDIST.txt"),"fixture publisher redistribution list\n");
        File.WriteAllText(Path.Combine(EvidenceDirectory,"CsWinRT-NOTICE.txt"),"fixture exact-version C#/WinRT attribution\n");
        object Pin(string directory,string relative) => new { path = relative,bytes = new FileInfo(Path.Combine(directory,relative)).Length,sha256 = Hash(Path.Combine(directory,relative)) };
        var json = new { schema = 1,package = SupplementalNotices.WindowsSdkPackId,version = SupplementalNotices.WindowsSdkPackVersion,
            sources = new[] { "https://learn.microsoft.com/en-us/legal/windows-sdk/license" },
            packageFiles = new[] { Pin(PackageDirectory,"package.nupkg"),Pin(PackageDirectory,"package.nuspec") },
            files = new[] { Pin(EvidenceDirectory,"SDK-LICENSE.txt"),Pin(EvidenceDirectory,"SDK-REDIST.txt"),Pin(EvidenceDirectory,"CsWinRT-NOTICE.txt") } };
        var manifest = Path.Combine(EvidenceDirectory,"manifest.json"); File.WriteAllText(manifest,JsonSerializer.Serialize(json));
        return Hash(manifest);
    }

    private PackageReport PublishedReport(string id,string version)
    {
        var distribution = Path.Combine(root,"distribution"); Directory.CreateDirectory(distribution);
        File.WriteAllText(Path.Combine(distribution,"coreclr.dll"),"");
        File.WriteAllText(Path.Combine(distribution,"nawa-ocr.runtimeconfig.json"),"{}");
        File.WriteAllText(Path.Combine(distribution,"nawa-ocr.deps.json"),JsonSerializer.Serialize(new { libraries = new Dictionary<string,object> { ["runtimepack." + id + "/" + version] = new { type = "runtimepack" } } }));
        Directory.CreateDirectory(Path.Combine(root,"packages",id.ToLowerInvariant(),version));
        var report = new PackageReport(); report.PackageFolders.Add(Path.Combine(root,"packages")); return report;
    }

    private static string Hash(string path) { using var stream = File.OpenRead(path); return Convert.ToHexStringLower(SHA256.HashData(stream)); }
    public void Dispose() { if (Directory.Exists(root)) Directory.Delete(root,true); }
}
