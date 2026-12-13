using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using Xunit;

namespace Nawa.Verify.Tests;

public sealed class DistributionTests : IDisposable
{
    private readonly string root = Path.Combine(Path.GetTempPath(),"nawa-distribution-tests-" + Guid.NewGuid().ToString("N"));
    public DistributionTests() => Directory.CreateDirectory(root);

    [Theory]
    [InlineData("win-x64")]
    [InlineData("win-arm64")]
    [InlineData("linux-x64")]
    [InlineData("linux-arm64")]
    [InlineData("osx-x64")]
    [InlineData("osx-arm64")]
    public void PortableLayoutMustMatchItsRuntimeArchitectureAndContainNotices(string runtime)
    {
        CreateDistribution(runtime); var accepted = DistributionAudit.Run(root,runtime);
        Assert.True(accepted.Passed,string.Join("\n",accepted.Findings.Where(x => x.Severity == "error").Select(x => x.Message)));
        var executable = Path.Combine(root,runtime.StartsWith("win-",StringComparison.Ordinal) ? "Nawa.exe" : "Nawa");
        File.WriteAllBytes(executable,NativeHeader(runtime.EndsWith("x64",StringComparison.Ordinal) ? runtime.Replace("x64","arm64",StringComparison.Ordinal) : runtime.Replace("arm64","x64",StringComparison.Ordinal)));
        Assert.Contains(DistributionAudit.Run(root,runtime).Findings,x => x.Code == "NATIVE_ARCHITECTURE");
        File.Delete(Path.Combine(root,"licenses","dotnet","runtime","THIRD-PARTY-NOTICES.TXT"));
        Assert.Contains(DistributionAudit.Run(root,runtime).Findings,x => x.Code == "RUNTIME_NOTICES");
    }

    [Fact]
    public void RejectsStaleRuntimeArtifactsWrongTargetAndNonWindowsOcrPayloads()
    {
        CreateDistribution("linux-x64"); Write("node","legacy executable"); Write("vendor/package.json","{}");
        Write("tessdata/jpn.traineddata","obsolete OCR model");
        var graph = JsonNode.Parse(File.ReadAllText(Path.Combine(root,"Nawa.deps.json")))!; graph["runtimeTarget"]!["name"] = ".NETCoreApp,Version=v10.0/win-x64";
        Write("Nawa.deps.json",graph.ToJsonString()); var report = DistributionAudit.Run(root,"linux-x64");
        Assert.Equal(2,report.Findings.Count(x => x.Code == "LEGACY_DISTRIBUTION_FILE"));
        Assert.Contains(report.Findings,x => x.Code == "PUBLISH_RUNTIME");
        Assert.Contains(report.Findings,x => x.Code == "NON_WINDOWS_OCR_PAYLOAD");
    }

    [Theory]
    [InlineData("win-x64")]
    [InlineData("win-arm64")]
    [InlineData("linux-x64")]
    public void CopilotAndMxcRequireTheirNativeBundleAndRedistributionLicense(string runtime)
    {
        CreateDistribution(runtime);
        var graph = JsonNode.Parse(File.ReadAllText(Path.Combine(root, "Nawa.deps.json")))!;
        graph["libraries"]!["Microsoft.Copilot.SDK/2.0.12"] = new JsonObject { ["type"] = "package" };
        graph["libraries"]!["Microsoft.Mxc.Sdk/1.2.0"] = new JsonObject { ["type"] = "package" };
        Write("Nawa.deps.json", graph.ToJsonString());
        var missing = DistributionAudit.Run(root, runtime);
        Assert.Contains(missing.Findings, x => x.Code == "COPILOT_RUNTIME");
        Assert.Contains(missing.Findings, x => x.Code == "MXC_NATIVE_RUNTIME");
        var windows = runtime.StartsWith("win-", StringComparison.Ordinal); var native = "runtimes/" + runtime + "/native/";
        foreach (var path in new[] { native + (windows ? "copilot.exe" : "copilot"), native + (windows ? "copilot-runtime.exe" : "copilot-runtime"), native + "runtime.node", windows ? "mxc_ffi.dll" : "libmxc_ffi.so" })
        {
            var file = Path.Combine(root, path); Directory.CreateDirectory(Path.GetDirectoryName(file)!); File.WriteAllBytes(file, NativeHeader(runtime));
        }
        foreach (var path in new[] { "Microsoft.Copilot.SDK.dll", "Microsoft.Mxc.Sdk.dll", native + "copilot-sdk/index.js", "licenses/upstream/supplements/Copilot-Runtime-1.0.125/LICENSE.md" }) Write(path, "fixture");
        Assert.True(DistributionAudit.Run(root, runtime).Passed);
        File.Delete(Path.Combine(root, native, "runtime.node"));
        File.Delete(Path.Combine(root, "licenses/upstream/supplements/Copilot-Runtime-1.0.125/LICENSE.md"));
        var incomplete = DistributionAudit.Run(root, runtime);
        Assert.Contains(incomplete.Findings, x => x.Code == "COPILOT_RUNTIME_LIBRARY");
        Assert.Contains(incomplete.Findings, x => x.Code == "COPILOT_RUNTIME_LICENSE");
    }

    [Fact]
    public void CliMustBeAuditedSeparatelyAndFrameworkDependentOutputIsRejected()
    {
        CreateDistribution("linux-x64"); Write("cli/node","legacy executable"); Write("admin/node","legacy executable");
        Assert.True(DistributionAudit.Run(root,"linux-x64").Passed);
        Write("Nawa.runtimeconfig.json","""{"runtimeOptions":{"tfm":"net10.0","framework":{"name":"Microsoft.NETCore.App","version":"10.0.16"}}}""");
        Assert.Contains(DistributionAudit.Run(root,"linux-x64").Findings,x => x.Code == "FRAMEWORK_DEPENDENT_PUBLISH");
        Assert.False(DistributionAudit.Run(Path.Combine(root,"cli"),"linux-x64").Passed);
        Assert.False(DistributionAudit.Run(Path.Combine(root,"admin"),"linux-x64").Passed);
    }

    [Theory]
    [InlineData("win-x64")]
    [InlineData("win-arm64")]
    public void AdministratorRequiresItsOwnAuthorityRuntimeAndNoticesWithoutDocumentEngines(string runtime)
    {
        CreateAdministrator(runtime); var accepted = DistributionAudit.Run(root,runtime);
        Assert.True(accepted.Passed,string.Join('\n',accepted.Findings.Select(x => x.Message)));
        Assert.DoesNotContain(accepted.Findings,x => x.Code == "OCR_VISUAL_CPP_PREREQUISITE");
        File.Delete(Path.Combine(root,"System.Security.Cryptography.ProtectedData.dll"));
        var graph = JsonNode.Parse(File.ReadAllText(Path.Combine(root,"nawa-approval.deps.json")))!;
        graph["libraries"]!["Nawa.Documents/1.0.0"] = new JsonObject { ["type"] = "project" }; Write("nawa-approval.deps.json",graph.ToJsonString());
        var rejected = DistributionAudit.Run(root,runtime);
        Assert.Contains(rejected.Findings,x => x.Code == "ADMIN_PROTECTED_STORAGE");
        Assert.Contains(rejected.Findings,x => x.Code == "ADMIN_DEPENDENCY_GRAPH");
    }

    [Fact]
    public void AdministratorPublicationCannotClaimUnixSupportOrOmitItsAuthority()
    {
        CreateAdministrator("linux-x64");
        var graph = JsonNode.Parse(File.ReadAllText(Path.Combine(root,"nawa-approval.deps.json")))!;
        graph["libraries"]!.AsObject().Remove("Nawa.Licensing/1.0.0"); Write("nawa-approval.deps.json",graph.ToJsonString());
        var report = DistributionAudit.Run(root,"linux-x64");
        Assert.Contains(report.Findings,x => x.Code == "ADMIN_PLATFORM");
        Assert.Contains(report.Findings,x => x.Code == "ADMIN_LICENSING");
    }

    private void CreateAdministrator(string runtime)
    {
        Write("nawa-approval.runtimeconfig.json","""{"runtimeOptions":{"tfm":"net10.0","includedFrameworks":[{"name":"Microsoft.NETCore.App","version":"10.0.16"}]}}""");
        Write("nawa-approval.deps.json",new JsonObject { ["runtimeTarget"] = new JsonObject { ["name"] = ".NETCoreApp,Version=v10.0/" + runtime },["libraries"] = new JsonObject { ["runtimepack.Microsoft.NETCore.App.Runtime." + runtime + "/10.0.16"] = new JsonObject { ["type"] = "runtimepack" },["Nawa.Licensing/1.0.0"] = new JsonObject { ["type"] = "project" } } }.ToJsonString());
        var windows = runtime.StartsWith("win-",StringComparison.Ordinal);
        foreach (var file in windows ? new[] { "nawa-approval.exe","coreclr.dll","hostpolicy.dll" } : ["nawa-approval","libcoreclr.so","libhostpolicy.so"]) File.WriteAllBytes(Path.Combine(root,file),NativeHeader(runtime));
        foreach (var file in new[] { "nawa-approval.dll","Nawa.Licensing.dll","System.Security.Cryptography.ProtectedData.dll","System.Management.dll","LICENSE","NOTICE","THIRD-PARTY-NOTICES.md","licenses/upstream/manifest.json","licenses/content/manifest.json","licenses/dotnet/runtime/THIRD-PARTY-NOTICES.TXT" }) Write(file,"fixture");
    }

    [Theory]
    [InlineData("win-x64")]
    [InlineData("win-arm64")]
    public void OcrHelperRequiresWindowsProjectionAndAuthorityWithoutAdministratorPrivateKeyStorage(string runtime)
    {
        CreateAdministrator(runtime);
        foreach (var path in Directory.EnumerateFiles(root, "nawa-approval.*"))
            File.Move(path, Path.Combine(root, Path.GetFileName(path).Replace("nawa-approval", "nawa-ocr", StringComparison.Ordinal)));
        File.Delete(Path.Combine(root, "System.Security.Cryptography.ProtectedData.dll"));
        Write("WinRT.Runtime.dll", "projection fixture"); Write("Microsoft.Windows.SDK.NET.dll", "SDK fixture");
        var accepted = DistributionAudit.Run(root, runtime);
        Assert.True(accepted.Passed, string.Join('\n', accepted.Findings.Select(x => x.Message)));
        File.Delete(Path.Combine(root, "WinRT.Runtime.dll"));
        File.Delete(Path.Combine(root, "Nawa.Licensing.dll"));
        var rejected = DistributionAudit.Run(root, runtime);
        Assert.Contains(rejected.Findings, x => x.Code == "WINDOWS_OCR_PROJECTION");
        Assert.Contains(rejected.Findings, x => x.Code == "ADMIN_LICENSING");
        Assert.DoesNotContain(rejected.Findings, x => x.Code == "ADMIN_PROTECTED_STORAGE");
    }

    private void CreateDistribution(string runtime)
    {
        Write("Nawa.runtimeconfig.json","""{"runtimeOptions":{"tfm":"net10.0","includedFrameworks":[{"name":"Microsoft.NETCore.App","version":"10.0.16"}]}}""");
        Write("Nawa.deps.json",new JsonObject { ["runtimeTarget"] = new JsonObject { ["name"] = ".NETCoreApp,Version=v10.0/" + runtime },["libraries"] = new JsonObject { ["runtimepack.Microsoft.NETCore.App.Runtime." + runtime + "/10.0.16"] = new JsonObject { ["type"] = "runtimepack" } } }.ToJsonString());
        Write("Nawa.dll","managed assembly fixture");
        var windows = runtime.StartsWith("win-",StringComparison.Ordinal); var mac = runtime.StartsWith("osx-",StringComparison.Ordinal);
        var native = windows ? new[] { "Nawa.exe","coreclr.dll","hostpolicy.dll","libSkiaSharp.dll","libHarfBuzzSharp.dll","pdfium.dll","e_sqlite3.dll" }
            : mac ? ["Nawa","libcoreclr.dylib","libhostpolicy.dylib","libSkiaSharp.dylib","libHarfBuzzSharp.dylib","libpdfium.dylib","libe_sqlite3.dylib"]
            : ["Nawa","libcoreclr.so","libhostpolicy.so","libSkiaSharp.so","libHarfBuzzSharp.so","libpdfium.so","libe_sqlite3.so"];
        foreach (var file in native) File.WriteAllBytes(Path.Combine(root,file),NativeHeader(runtime));
        foreach (var file in new[] { "LICENSE","NOTICE","THIRD-PARTY-NOTICES.md","licenses/upstream/manifest.json","licenses/content/manifest.json","licenses/dotnet/runtime/THIRD-PARTY-NOTICES.TXT" }) Write(file,"fixture");
        if (windows) { Write("ocr/nawa-ocr.runtimeconfig.json","{}"); File.WriteAllBytes(Path.Combine(root,"ocr","nawa-ocr.exe"),NativeHeader(runtime)); }
    }
    [Fact]
    public void WindowsNeedsMatchingSystemOcrHelperAndExcludedMediaCodecsMustNotShip()
    {
        CreateDistribution("win-x64"); File.Delete(Path.Combine(root,"ocr","nawa-ocr.exe"));
        Assert.Contains(DistributionAudit.Run(root,"win-x64").Findings,x => x.Code == "WINDOWS_OCR_HELPER");
        File.WriteAllBytes(Path.Combine(root,"ocr","nawa-ocr.exe"),NativeHeader("win-arm64"));
        Assert.Contains(DistributionAudit.Run(root,"win-x64").Findings,x => x.Code == "WINDOWS_OCR_HELPER");
        Write("libvlc/win-x64/plugins/codec/libx26410b_plugin.dll","excluded codec fixture");
        Assert.Contains(DistributionAudit.Run(root,"win-x64").Findings,x => x.Severity == "error" && x.File.EndsWith("libx26410b_plugin.dll",StringComparison.Ordinal));
    }
    [Fact]
    public void WindowsMediaReceiptRejectsChangedMissingAndAdditionalNativeFiles()
    {
        CreateDistribution("win-x64");
        var graph = JsonNode.Parse(File.ReadAllText(Path.Combine(root, "Nawa.deps.json")))!;
        graph["libraries"]!["LibVLCSharp/3.10.0"] = new JsonObject { ["type"] = "package" }; Write("Nawa.deps.json", graph.ToJsonString());
        var entries = new JsonArray();
        foreach (var name in new[] { "libvlc.dll", "libvlccore.dll" })
        {
            var path = Path.Combine(root, "libvlc", "win-x64", name); Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var bytes = NativeHeader("win-x64"); File.WriteAllBytes(path, bytes);
            entries.Add(new JsonObject { ["path"] = name, ["bytes"] = bytes.Length, ["sha256"] = Convert.ToHexStringLower(SHA256.HashData(bytes)) });
        }
        Write("Content/Licenses/VLC/native-source-receipt.json", "{}"); Write("Content/Licenses/VLC/excluded-native-components.json", "{}");
        var receipt = new JsonObject { ["schema"] = 1, ["package"] = "VideoLAN.LibVLC.Windows", ["architectures"] = new JsonObject { ["x64"] = new JsonObject { ["count"] = 2, ["files"] = entries } } };
        Write("Content/Licenses/VLC/native-payload-after-exclusions.json", receipt.ToJsonString());
        Assert.True(DistributionAudit.Run(root, "win-x64").Passed);
        using (var stream = File.Open(Path.Combine(root, "libvlc", "win-x64", "libvlc.dll"), FileMode.Append)) stream.WriteByte(1);
        File.Delete(Path.Combine(root, "libvlc", "win-x64", "libvlccore.dll")); Write("libvlc/win-x64/unknown.dll", "unexpected plugin");
        var report = DistributionAudit.Run(root, "win-x64");
        Assert.Contains(report.Findings, f => f.Code == "NATIVE_MEDIA_HASH");
        Assert.Contains(report.Findings, f => f.Code == "NATIVE_MEDIA_MISSING");
        Assert.Contains(report.Findings, f => f.Code == "NATIVE_MEDIA_EXTRA");
        entries[0]!["path"] = "../../outside.dll"; Write("Content/Licenses/VLC/native-payload-after-exclusions.json", receipt.ToJsonString());
        Assert.Contains(DistributionAudit.Run(root, "win-x64").Findings, f => f.Code == "NATIVE_MEDIA_RECEIPT");
    }
    private static byte[] NativeHeader(string runtime)
    {
        var result = new byte[128]; var arm = runtime.EndsWith("-arm64",StringComparison.Ordinal);
        if (runtime.StartsWith("win-",StringComparison.Ordinal)) { result[0] = (byte)'M'; result[1] = (byte)'Z'; BinaryPrimitives.WriteInt32LittleEndian(result.AsSpan(60),64); "PE\0\0"u8.CopyTo(result.AsSpan(64)); BinaryPrimitives.WriteUInt16LittleEndian(result.AsSpan(68),(ushort)(arm ? 0xaa64 : 0x8664)); }
        else if (runtime.StartsWith("linux-",StringComparison.Ordinal)) { new byte[] { 0x7f,(byte)'E',(byte)'L',(byte)'F',2,1 }.CopyTo(result,0); BinaryPrimitives.WriteUInt16LittleEndian(result.AsSpan(18),(ushort)(arm ? 183 : 62)); }
        else { BinaryPrimitives.WriteUInt32BigEndian(result,0xcffaedfe); BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(4),arm ? 0x0100000cU : 0x01000007U); }
        return result;
    }
    private void Write(string relative,string text) { var path = Path.Combine(root,relative.Replace('/',Path.DirectorySeparatorChar)); Directory.CreateDirectory(Path.GetDirectoryName(path)!); File.WriteAllText(path,text); }
    public void Dispose() => Directory.Delete(root,true);
}
