using System.Text.Json.Nodes;
using Xunit;

namespace Nawa.Verify.Tests;

public sealed class VerificationTests : IDisposable
{
    private readonly string root = Path.Combine(Path.GetTempPath(),"nawa-verify-tests-" + Guid.NewGuid().ToString("N"));
    public VerificationTests() => Directory.CreateDirectory(root);

    [Fact]
    public void AuditAcceptsInTreeProjectsAndReportsOnlyOptionalTools()
    {
        Write("src/Core/Core.csproj","<Project Sdk=\"Microsoft.NET.Sdk\" />");
        Write("src/App/App.csproj","<Project Sdk=\"Microsoft.NET.Sdk\"><ItemGroup><ProjectReference Include=\"../Core/Core.csproj\" /></ItemGroup></Project>");
        Write("src/Nawa.Core/Mcp/McpService.cs","class McpService { object Start() => new ProcessStartInfo(config.Command); }");
        var report = SourceAudit.Run(root);
        Assert.True(report.Passed); Assert.Equal(2,report.Projects.Count); Assert.Single(report.ProjectReferences);
        Assert.Contains(report.Findings,x => x.Code == "OPTIONAL_MCP_PROCESS" && x.Severity == "info");
    }

    [Fact]
    public void AuditRejectsEscapedReferencesAndSourceInputs()
    {
        Write("src/App/App.csproj","""
            <Project Sdk="Microsoft.NET.Sdk">
              <ItemGroup><ProjectReference Include="../../../Outside.csproj" /><Compile Include="../../../OldApp/*.cs" /></ItemGroup>
            </Project>
            """);
        var report = SourceAudit.Run(root);
        Assert.False(report.Passed);
        Assert.Contains(report.Findings,x => x.Code == "EXTERNAL_PROJECT_REFERENCE");
        Assert.Contains(report.Findings,x => x.Code == "EXTERNAL_BUILD_INPUT");
    }

    [Fact]
    public void AuditRejectsMissingReferenceBuildExecAndRequiredRuntime()
    {
        Write("src/App/App.csproj","""
            <Project Sdk="Microsoft.NET.Sdk"><ItemGroup><ProjectReference Include="Missing.csproj" /><PackageReference Include="Microsoft.Web.WebView2" Version="1.0" /></ItemGroup><Target Name="BuildLegacy"><Exec Command="npm run build" /></Target></Project>
            """);
        Write("src/App/Program.cs","class App { void Start() { Process.Start(\"node\", \"editor.js\"); } }");
        Write("build.sh","#!/bin/bash\ndotnet build\nnode bootstrap.js\n");
        var report = SourceAudit.Run(root);
        Assert.Contains(report.Findings,x => x.Code == "MISSING_PROJECT_REFERENCE");
        Assert.Contains(report.Findings,x => x.Code == "BROWSER_RUNTIME_PACKAGE");
        Assert.Contains(report.Findings,x => x.Code == "LEGACY_STARTUP_PROCESS");
        Assert.Equal(2,report.Findings.Count(x => x.Code == "LEGACY_BUILD_COMMAND"));
    }

    [Fact]
    public void AuditDoesNotScanGeneratedDistribution()
    {
        Write("src/App/App.csproj","<Project Sdk=\"Microsoft.NET.Sdk\" />");
        Write("publish/linux-x64/vendor/package.json","{}"); Write("src/App/obj/Legacy.cs","Process.Start(\"node\");");
        Assert.True(SourceAudit.Run(root).Passed);
    }

    [Fact]
    public void HtmlPreviewAllowanceIsLimitedToTheDesktopPackageAndSourceEditor()
    {
        Write("src/Nawa.Desktop/Nawa.Desktop.csproj","<Project Sdk=\"Microsoft.NET.Sdk\"><ItemGroup><PackageReference Include=\"Avalonia.Controls.WebView\" Version=\"12.1.2\" /></ItemGroup></Project>");
        Write("src/Nawa.Desktop/Views/SourceDocumentView.cs","class Preview { NativeWebView Create() => new(); }");
        var accepted = SourceAudit.Run(root); Assert.True(accepted.Passed);
        Assert.Contains(accepted.Findings,x => x.Code == "OPTIONAL_OS_HTML_PREVIEW");
        Write("src/Host/Host.csproj","<Project Sdk=\"Microsoft.NET.Sdk\"><ItemGroup><PackageReference Include=\"Avalonia.Controls.WebView\" Version=\"12.1.2\" /></ItemGroup></Project>");
        Write("src/Host/Startup.cs","class Host { NativeWebView Create() => new(); void Bridge() => AddHostObjectToScript(\"api\", this); }");
        var rejected = SourceAudit.Run(root); Assert.False(rejected.Passed);
        Assert.Contains(rejected.Findings,x => x.Code == "BROWSER_RUNTIME_PACKAGE");
        Assert.Contains(rejected.Findings,x => x.Code == "UNREVIEWED_WEB_HOST");
        Assert.Contains(rejected.Findings,x => x.Code == "DOCUMENT_SCRIPT_HOST_BRIDGE");
    }

    [Fact]
    public void AuditRejectsDynamicUnreviewedLaunchAndAssignedPythonExecutable()
    {
        Write("src/App/App.csproj","<Project Sdk=\"Microsoft.NET.Sdk\" />");
        Write("src/App/Startup.cs","class Startup { object Start() => new ProcessStartInfo { FileName = \"python3\" }; }");
        var report = SourceAudit.Run(root);
        Assert.Contains(report.Findings,x => x.Code == "UNREVIEWED_PROCESS_LAUNCH");
        Assert.Contains(report.Findings,x => x.Code == "LEGACY_STARTUP_PROCESS");
    }

    [Fact]
    public void AdministratorSourceHasTheSameRuntimeIndependenceChecksAsDesktopSource()
    {
        Write("tools/Nawa.ApprovalAdmin/Nawa.ApprovalAdmin.csproj","<Project Sdk=\"Microsoft.NET.Sdk\" />");
        Write("tools/Nawa.ApprovalAdmin/Program.cs","class Admin { object Start() => new ProcessStartInfo { FileName = \"node\" }; }");
        var report = SourceAudit.Run(root);
        Assert.Equal(1,report.SourceFileCount);
        Assert.Contains(report.Findings,x => x.Code == "UNREVIEWED_PROCESS_LAUNCH");
        Assert.Contains(report.Findings,x => x.Code == "LEGACY_STARTUP_PROCESS");
    }

    [Fact]
    public void NoticesIncludeNativeAndBuildPackagesAndRetainDeclaredLicense()
    {
        var assets = Assets(
            Package("Native.Widget","2.0.0","<license type=\"file\">legal/LICENSE.txt</license>",new[] { "legal/LICENSE.txt","THIRD-PARTY-NOTICES.txt" },true),
            Package("Build.Widget","1.0.0","<license type=\"expression\">MIT</license>",[],false));
        var report = PackageNotices.Read(assets);
        Assert.Equal(2,report.Packages.Count);
        var native = Assert.Single(report.Packages,x => x.Id == "Native.Widget");
        Assert.True(native.HasRuntimeAssets); Assert.Equal("file",native.LicenseStatus); Assert.Equal(2,native.BundledNotices.Count);
        Assert.False(Assert.Single(report.Packages,x => x.Id == "Build.Widget").HasRuntimeAssets);
        var directory = Path.Combine(root,"result","licenses"); PackageNotices.CopyBundledNotices(report,directory);
        Assert.Equal("Publisher license text\n",File.ReadAllText(Path.Combine(directory,"Native.Widget","2.0.0","legal","LICENSE.txt")));
        var markdown = PackageNotices.Markdown(report,Path.Combine(root,"result","NOTICES.md"),directory);
        Assert.Contains("licenses/Native.Widget/2.0.0/legal/LICENSE.txt",markdown);
        Assert.Contains("Build/metadata",markdown); Assert.Contains("Runtime/native",markdown);
    }

    [Fact]
    public void NoticesFlagUnknownAndLegacyOnlyMetadataWithoutGuessingLicense()
    {
        var report = PackageNotices.Read(Assets(
            Package("Unknown.Widget","1.0.0","",[],false),
            Package("Legacy.Widget","1.0.0","<licenseUrl>https://example.com/terms</licenseUrl>",[],true)));
        Assert.Equal("unknown",Assert.Single(report.Packages,x => x.Id == "Unknown.Widget").LicenseStatus);
        var legacy = Assert.Single(report.Packages,x => x.Id == "Legacy.Widget");
        Assert.Equal("legacy-url",legacy.LicenseStatus); Assert.NotEmpty(legacy.Warnings);
    }

    [Fact]
    public void NativeComponentLicenseDirectoryFilesAreRetained()
    {
        var report = PackageNotices.Read(Assets(Package("Image.Engine","1.0.0","<license type=\"expression\">Apache-2.0</license>",["native-licenses/tesseract.txt","native-licenses/leptonica.txt"],true)));
        Assert.Equal(2,Assert.Single(report.Packages).BundledNotices.Count);
    }

    [Fact]
    public void ExpressionOnlyLicenseNeedsRetainedPublisherTextAndSharedNoticeSupportsCliSubset()
    {
        var report = PackageNotices.Read(Assets(Package("Publisher.Core","1.0.0","<license type=\"expression\">MIT</license>",[],true)));
        Assert.Throws<InvalidDataException>(() => SupplementalNotices.AddSourceNotices(report,root));
        var license = Write("licenses/publisher/LICENSE","Publisher copyright and actual MIT permission text\n");
        var hash = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(license)));
        Write("licenses/manifest.json",new JsonObject { ["schema"] = 1,["components"] = new JsonArray(new JsonObject
        {
            ["name"] = "Publisher",["version"] = "1.0.0",["packages"] = new JsonArray(new JsonObject { ["id"] = "Publisher.Core",["version"] = "1.0.0" },new JsonObject { ["id"] = "Publisher.Desktop",["version"] = "1.0.0" }),
            ["sources"] = new JsonArray("https://example.com/publisher/commit/LICENSE"),["files"] = new JsonArray(new JsonObject { ["path"] = "publisher/LICENSE",["sha256"] = hash })
        }) }.ToJsonString());
        SupplementalNotices.AddSourceNotices(report,root);
        var component = Assert.Single(report.SupplementalComponents); Assert.Equal("Publisher.Core/1.0.0",Assert.Single(component.Packages));
        Assert.Contains("Publisher/component text retained",PackageNotices.Markdown(report));
    }

    [Fact]
    public void NoticesRejectEscapedDeclaredLicenseAndDoNotReadOutsidePackage()
    {
        Write("packages/private/LICENSE.txt","Private file must not be copied");
        var report = PackageNotices.Read(Assets(Package("Unsafe.Widget","1.0.0","<license type=\"file\">../../private/LICENSE.txt</license>",[],true)));
        var package = Assert.Single(report.Packages);
        Assert.Equal("unknown",package.LicenseStatus); Assert.Empty(package.BundledNotices);
        Assert.Contains(package.Warnings,x => x.Contains("escapes",StringComparison.Ordinal));
    }

    [Fact]
    public async Task CommandReturnsFailureForMissingAssetsAndUnknownLicense()
    {
        Assert.Equal(2,await Program.Main(["notices",root,"--assets",Path.Combine(root,"missing.json")]));
        var assets = Assets(Package("Unknown.Widget","1.0.0","",[],true));
        Assert.Equal(2,await Program.Main(["notices",root,Path.Combine(root,"report.md"),"--assets",assets]));
        Assert.True(File.Exists(Path.Combine(root,"report.md")));
    }

    [Fact]
    public void SupplementalNoticesVerifyHashesAndRejectStalePackageVersions()
    {
        var report = PackageNotices.Read(Assets(Package("Avalonia.Fonts.Inter","12.2.1","<license type=\"expression\">MIT</license>",[],true)));
        var text = Write("licenses/inter/LICENSE.txt","Actual upstream font license\n");
        var hash = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(text)));
        var manifest = new JsonObject { ["schema"] = 1,["components"] = new JsonArray(new JsonObject
        {
            ["name"] = "Inter",["version"] = "3.019",["packages"] = new JsonArray(new JsonObject { ["id"] = "Avalonia.Fonts.Inter",["version"] = "12.2.1" }),
            ["sources"] = new JsonArray("https://example.com/upstream/license"),["files"] = new JsonArray(new JsonObject { ["path"] = "inter/LICENSE.txt",["sha256"] = hash })
        }) };
        Write("licenses/manifest.json",manifest.ToJsonString());
        SupplementalNotices.AddSourceNotices(report,root); Assert.Single(report.SupplementalComponents);
        var destination = Path.Combine(root,"result","licenses"); PackageNotices.CopyBundledNotices(report,destination);
        Assert.Equal("Actual upstream font license\n",File.ReadAllText(Path.Combine(destination,"upstream","inter","LICENSE.txt")));
        File.AppendAllText(text,"changed"); Assert.Throws<InvalidDataException>(() => SupplementalNotices.AddSourceNotices(report,root));
        manifest["components"]![0]!["packages"]![0]!["version"] = "12.2.0"; Write("licenses/manifest.json",manifest.ToJsonString());
        Assert.Contains("do not match",Assert.Throws<InvalidDataException>(() => SupplementalNotices.AddSourceNotices(report,root)).Message);
    }

    [Fact]
    public void EmbeddedFontNoticesVerifyActualSourceBytesAndRejectUnlistedFonts()
    {
        var report = new PackageReport(); report.ProjectReferences.Add("Nawa.Documents/1.0.0");
        Write("licenses/manifest.json","""{"schema":1,"components":[]}""");
        var font = Write("src/Nawa.Documents/Fonts/Example.ttf","actual fixture font bytes");
        var license = Write("content/licenses/Font-OFL.txt","Actual font copyright and OFL license text");
        static string Hash(string path) => Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(path)));
        Write("content/licenses/manifest.json",new JsonObject { ["schema"] = 1,["components"] = new JsonArray(new JsonObject
        {
            ["name"] = "Example font",["version"] = "1.0",["packages"] = new JsonArray(),["projects"] = new JsonArray("Nawa.Documents"),
            ["sources"] = new JsonArray("https://example.com/font/OFL"),["files"] = new JsonArray(new JsonObject { ["path"] = "Font-OFL.txt",["sha256"] = Hash(license) }),
            ["sourceFiles"] = new JsonArray(new JsonObject { ["path"] = "src/Nawa.Documents/Fonts/Example.ttf",["sha256"] = Hash(font) })
        }) }.ToJsonString());
        SupplementalNotices.AddSourceNotices(report,root); Assert.Single(Assert.Single(report.SupplementalComponents).Assets);
        var unlisted = Write("src/Nawa.Documents/Fonts/Unreviewed.ttf","unreviewed font");
        Assert.Contains("no verified",Assert.Throws<InvalidDataException>(() => SupplementalNotices.AddSourceNotices(report,root)).Message);
        File.Delete(unlisted); File.AppendAllText(font,"changed");
        Assert.Contains("hash mismatch",Assert.Throws<InvalidDataException>(() => SupplementalNotices.AddSourceNotices(report,root)).Message);
    }

    [Fact]
    public void CopiedWordRendererCannotLoseItsSourceAttributionWhenReplacingANugetPackage()
    {
        var report = PackageNotices.Read(Assets(Package("Widget","1.0.0","<license type=\"file\">LICENSE.txt</license>",["LICENSE.txt"],false)));
        report.ProjectReferences.Add("ProEdit.Rendering.Skia/0.1.0");
        Write("licenses/manifest.json","""{"schema":1,"components":[]}""");
        Write("content/licenses/manifest.json","""{"schema":1,"components":[]}""");
        var source = Write("src/Nawa.ProEdit.Rendering.Skia/Renderer.cs","// retained upstream source\n");
        Assert.Contains("no verified attribution",Assert.Throws<InvalidDataException>(() => SupplementalNotices.AddSourceNotices(report,root)).Message);
        var license = Write("content/licenses/Renderer-MIT.txt","Upstream MIT attribution\n");
        string Hash(string path) => Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(path)));
        Write("content/licenses/manifest.json",new JsonObject { ["schema"] = 1,["components"] = new JsonArray(new JsonObject
        {
            ["name"] = "Copied renderer",["version"] = "0.1.0",["packages"] = new JsonArray(),["projects"] = new JsonArray("ProEdit.Rendering.Skia"),
            ["sources"] = new JsonArray("https://example.com/renderer"),
            ["sourceFiles"] = new JsonArray(new JsonObject { ["path"] = "src/Nawa.ProEdit.Rendering.Skia/Renderer.cs",["sha256"] = Hash(source) }),
            ["files"] = new JsonArray(new JsonObject { ["path"] = "Renderer-MIT.txt",["sha256"] = Hash(license) })
        }) }.ToJsonString());
        SupplementalNotices.AddSourceNotices(report,root);
        Assert.Single(Assert.Single(report.SupplementalComponents).Assets);
    }

    [Theory]
    [InlineData("3.4.1")]
    [InlineData("4.3.0")]
    public void RecordedGraphVariantsMatchExactVersionsAndUnknownUpgradeStillFails(string version)
    {
        var report = PackageNotices.Read(Assets(Package("Svg.Example",version,"<license type=\"expression\">MIT</license>",[],true)));
        var components = new JsonArray();
        foreach (var recorded in new[] { "3.4.1","4.3.0" })
        {
            var path = Write("licenses/svg/" + recorded + ".txt","Exact publisher notice for " + recorded);
            components.Add(new JsonObject { ["name"] = "SVG",["version"] = recorded,["packages"] = new JsonArray(new JsonObject { ["id"] = "Svg.Example",["version"] = recorded }),["sources"] = new JsonArray("https://example.com/source/" + recorded),["files"] = new JsonArray(new JsonObject { ["path"] = "svg/" + recorded + ".txt",["sha256"] = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(path))) }) });
        }
        Write("licenses/manifest.json",new JsonObject { ["schema"] = 1,["components"] = components }.ToJsonString());
        SupplementalNotices.AddSourceNotices(report,root); Assert.Equal(version,Assert.Single(report.SupplementalComponents).Version);
        var unknown = PackageNotices.Read(Assets(Package("Svg.Example","4.4.0","<license type=\"expression\">MIT</license>",[],true)));
        Assert.Contains("do not match",Assert.Throws<InvalidDataException>(() => SupplementalNotices.AddSourceNotices(unknown,root)).Message);
    }

    [Theory]
    [InlineData("Nawa")]
    [InlineData("Nawa.Desktop")]
    public void RuntimeNoticesUseThePublishedPackAndFailWhenRequiredTextIsMissing(string applicationName)
    {
        var report = new PackageReport(); report.PackageFolders.Add(Path.Combine(root,"packages"));
        Write("distribution/libcoreclr.so","");
        Write("distribution/" + applicationName + ".deps.json","""{"libraries":{"runtimepack.Microsoft.NETCore.App.Runtime.linux-x64/10.0.16":{"type":"runtimepack"}}}""");
        Write("packages/microsoft.netcore.app.runtime.linux-x64/10.0.16/LICENSE.TXT","Runtime license\n");
        var notice = Write("packages/microsoft.netcore.app.runtime.linux-x64/10.0.16/THIRD-PARTY-NOTICES.TXT","Actual runtime third-party text\n");
        SupplementalNotices.AddPublishedRuntimeNotices(report,Path.Combine(root,"distribution"));
        var component = Assert.Single(report.SupplementalComponents); Assert.Equal("10.0.16",component.Version); Assert.Equal(2,component.Files.Count);
        PackageNotices.CopyBundledNotices(report,Path.Combine(root,"distribution","licenses"));
        Assert.True(File.Exists(Path.Combine(root,"distribution","licenses","dotnet","Microsoft.NETCore.App.Runtime.linux-x64","10.0.16","THIRD-PARTY-NOTICES.TXT")));
        File.Delete(notice); Assert.Throws<InvalidDataException>(() => SupplementalNotices.AddPublishedRuntimeNotices(report,Path.Combine(root,"distribution")));
    }

    [Fact]
    public void OptionalRemoteServerCannotEnterNativeBuildOrTransitiveDependencyClosure()
    {
        Write("src/Nawa.Remote/Nawa.Remote.csproj","<Project Sdk=\"Microsoft.NET.Sdk.Web\" />");
        Write("src/Nawa.Desktop/Nawa.Desktop.csproj","<Project Sdk=\"Microsoft.NET.Sdk\" />");
        Write("Nawa.Remote.slnx","<Solution><Project Path=\"src/Nawa.Remote/Nawa.Remote.csproj\" /></Solution>");
        Assert.True(SourceAudit.Run(root).Passed);
        Write("src/Shared/Shared.csproj","<Project Sdk=\"Microsoft.NET.Sdk\"><ItemGroup><ProjectReference Include=\"../Nawa.Remote/Nawa.Remote.csproj\" /></ItemGroup></Project>");
        Write("src/Nawa.Desktop/Nawa.Desktop.csproj","<Project Sdk=\"Microsoft.NET.Sdk\"><ItemGroup><ProjectReference Include=\"../Shared/Shared.csproj\" /></ItemGroup></Project>");
        Assert.Contains(SourceAudit.Run(root).Findings,x=>x.Code=="REMOTE_IN_NATIVE_GRAPH");
        Write("Nawa.slnx","<Solution><Project Path=\"src/Nawa.Remote/Nawa.Remote.csproj\" /></Solution>");
        Assert.Contains(SourceAudit.Run(root).Findings,x=>x.Code=="REMOTE_IN_NATIVE_SOLUTION");
    }

    private (string Key,JsonObject Library,JsonObject Target) Package(string id,string version,string license,string[] notices,bool native)
    {
        var package = "packages/" + id.ToLowerInvariant() + "/" + version;
        var nuspec = id.ToLowerInvariant() + ".nuspec";
        Write(package + "/" + nuspec,$"<package><metadata><id>{id}</id><version>{version}</version><authors>Publisher</authors><projectUrl>https://example.com/{id}</projectUrl>{license}</metadata></package>");
        foreach (var notice in notices) Write(package + "/" + notice,"Publisher license text\n");
        var library = new JsonObject { ["type"] = "package",["path"] = id.ToLowerInvariant() + "/" + version,["files"] = new JsonArray(notices.Prepend(nuspec).Select(x => (JsonNode?)JsonValue.Create(x)).ToArray()) };
        var target = new JsonObject { ["type"] = "package" };
        if (native) target["runtimeTargets"] = new JsonObject { ["runtimes/linux-x64/native/libwidget.so"] = new JsonObject { ["assetType"] = "native",["rid"] = "linux-x64" } };
        else target["compile"] = new JsonObject { ["ref/net10.0/_._"] = new JsonObject() };
        return (id + "/" + version,library,target);
    }
    private string Assets(params (string Key,JsonObject Library,JsonObject Target)[] packages)
    {
        var libraries = new JsonObject(); var target = new JsonObject();
        foreach (var package in packages) { libraries[package.Key] = package.Library; target[package.Key] = package.Target; }
        var assets = new JsonObject { ["version"] = 4,["libraries"] = libraries,["targets"] = new JsonObject { ["net10.0"] = target },["packageFolders"] = new JsonObject { [Path.Combine(root,"packages")] = new JsonObject() } };
        return Write("project.assets.json",assets.ToJsonString());
    }
    private string Write(string relative,string text)
    {
        var path = Path.Combine(root,relative.Replace('/',Path.DirectorySeparatorChar)); Directory.CreateDirectory(Path.GetDirectoryName(path)!); File.WriteAllText(path,text); return path;
    }
    public void Dispose() => Directory.Delete(root,true);
}
