using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using System.Text.Json;
using System.Xml.Linq;
using Nawa.Distribution;
using SkiaSharp;
using Xunit;

namespace Nawa.Verify.Tests;

public sealed class PackageStagingTests : IDisposable
{
    private readonly string root = Path.Combine(Path.GetTempPath(),"nawa-msix-tests-"+Guid.NewGuid().ToString("N"));
    private static PackageDescription Description => new("Nawa.Desktop","CN=Nawa Test Publisher","Nawa","1.2.3.4","x64",new Uri("https://updates.example.test/nawa/"));
    public PackageStagingTests() => Directory.CreateDirectory(root);
    public void Dispose() => Directory.Delete(root,true);

    [Fact]
    public void ManifestAndUpdateFeedUseOneIdentityThreeLanguagesAndOnlyVersionedHttpsPackages()
    {
        var manifest=Description.CreateManifest();var package=manifest.Root!;var ns=package.Name.Namespace;
        Assert.Equal("CN=Nawa Test Publisher",package.Element(ns+"Identity")!.Attribute("Publisher")!.Value);
        Assert.Equal(new[]{"en-US","ja-JP","ar-SA"},package.Element(ns+"Resources")!.Elements().Select(x=>x.Attribute("Language")!.Value));
        var applications=package.Element(ns+"Applications")!.Elements().ToArray();Assert.Equal(3,applications.Length);
        Assert.Contains(applications,x=>x.Attribute("Id")!.Value=="NawaOcr"&&x.Attribute("Executable")!.Value==@"ocr\nawa-ocr.exe");
        Assert.Contains(applications,x=>x.Attribute("Id")!.Value=="NawaCli"&&x.Descendants().Any(y=>y.Name.LocalName=="ExecutionAlias"&&y.Attribute("Alias")!.Value=="nawa.exe"));
        var feed=Description.CreateUpdateFeed();Assert.Contains("Nawa-1.2.3.4-x64.msix",feed.ToString());Assert.DoesNotContain("ForceUpdateFromAnyVersion",feed.ToString());
        Assert.Throws<ArgumentException>(()=>(Description with{UpdateBaseUri=new Uri("http://updates.example.test/")}).Validate());
        Assert.Throws<ArgumentException>(()=>(Description with{Version="1.2.3"}).Validate());
    }

    [Fact]
    public async Task StagingIsAtomicChecksRealPeArchitectureAndDoesNotReplaceExistingOutput()
    {
        var source=Path.Combine(root,"publish");Directory.CreateDirectory(source);CreatePublish(source,Machine.Amd64);var icon=Icon();var stage=Path.Combine(root,"stage");
        await PackageStager.StageAsync(Description,source,stage,icon);Assert.True(File.Exists(Path.Combine(stage,"AppxManifest.xml")));
        using var inventory=JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(stage,"PACKAGE-CONTENTS.json")));Assert.False(inventory.RootElement.GetProperty("signed").GetBoolean());
        Assert.Contains(inventory.RootElement.GetProperty("files").EnumerateArray(),entry=>entry.GetProperty("path").GetString()=="ocr/nawa-ocr.exe"&&entry.GetProperty("sha256").GetString()!.Length==64);
        await Assert.ThrowsAsync<IOException>(()=>PackageStager.StageAsync(Description,source,stage,icon));
        await Assert.ThrowsAsync<ArgumentException>(()=>PackageStager.StageAsync(Description,source,Path.Combine(source,"nested"),icon));
        File.WriteAllBytes(Path.Combine(source,"cli","nawa.exe"),Pe(Machine.Arm64));
        await Assert.ThrowsAsync<InvalidDataException>(()=>PackageStager.StageAsync(Description,source,Path.Combine(root,"wrong"),icon));Assert.False(Directory.Exists(Path.Combine(root,"wrong")));
        File.WriteAllBytes(Path.Combine(source,"cli","nawa.exe"),Pe(Machine.Amd64));
        if (!OperatingSystem.IsWindows())
        {
            File.CreateSymbolicLink(Path.Combine(source,"redirect"),icon);
            await Assert.ThrowsAsync<IOException>(()=>PackageStager.StageAsync(Description,source,Path.Combine(root,"linked"),icon));Assert.False(Directory.Exists(Path.Combine(root,"linked")));
        }
    }

    [Fact]
    public void AcceptanceCannotReportSuccessWithoutRealRecognitionAndMatchingInstalledIdentity()
    {
        const string family="Nawa.Desktop_0123456789abc";
        static JsonDocument Report(string identity,string state,string check)=>JsonDocument.Parse(JsonSerializer.Serialize(new{protocol=1,status="ok",acceptance=new{schema="nawa.windows-ocr.acceptance.v1",status=state,packageIdentity=identity,checks=new[]{new{id="recognize-en-US",status=check}}}}));
        using var valid=Report("Nawa.Desktop_1.2.3.4_x64__0123456789abc","passed","passed");WindowsAcceptance.ValidateReport(valid.RootElement,family);
        using var wrong=Report("Other.App_1.2.3.4_x64__0123456789abc","passed","passed");Assert.Throws<InvalidDataException>(()=>WindowsAcceptance.ValidateReport(wrong.RootElement,family));
        using var missing=Report("Nawa.Desktop_1.2.3.4_x64__0123456789abc","passed","not-installed");Assert.Throws<InvalidDataException>(()=>WindowsAcceptance.ValidateReport(missing.RootElement,family));
        using var failed=Report("Nawa.Desktop_1.2.3.4_x64__0123456789abc","failed","failed");Assert.Throws<InvalidOperationException>(()=>WindowsAcceptance.ValidateReport(failed.RootElement,family));
    }
    private static void CreatePublish(string path,Machine machine)
    {
        foreach(var (directory,name) in new[]{("","Nawa"),("cli","nawa"),("ocr","nawa-ocr")})
        {
            var target=Path.Combine(path,directory);Directory.CreateDirectory(target);File.WriteAllBytes(Path.Combine(target,name+".exe"),Pe(machine));
            File.WriteAllText(Path.Combine(target,name+".runtimeconfig.json"),"""{"runtimeOptions":{"includedFrameworks":[{"name":"Microsoft.NETCore.App","version":"10.0.16"}]}}""");
        }
        File.WriteAllText(Path.Combine(path,"THIRD-PARTY-NOTICES.md"),"Test fixture notice");
    }
    private static byte[] Pe(Machine machine)
    {
        var metadata=new MetadataBuilder();metadata.AddModule(0,metadata.GetOrAddString("test.exe"),metadata.GetOrAddGuid(Guid.NewGuid()),default,default);
        metadata.AddAssembly(metadata.GetOrAddString("TestFixture"),new Version(1,0,0,0),default,default,(AssemblyFlags)0,AssemblyHashAlgorithm.Sha256);
        var builder=new ManagedPEBuilder(new PEHeaderBuilder(machine:machine,subsystem:Subsystem.WindowsCui),new MetadataRootBuilder(metadata),new BlobBuilder());var blob=new BlobBuilder();builder.Serialize(blob);return blob.ToArray();
    }
    private string Icon()
    {
        using var bitmap=new SKBitmap(64,64);using var canvas=new SKCanvas(bitmap);canvas.Clear(SKColors.DarkBlue);using var image=SKImage.FromBitmap(bitmap);using var data=image.Encode(SKEncodedImageFormat.Png,100);var png=data.ToArray();
        var path=Path.Combine(root,"fixture.ico");using var stream=File.Create(path);using var writer=new BinaryWriter(stream);writer.Write((ushort)0);writer.Write((ushort)1);writer.Write((ushort)1);writer.Write((byte)64);writer.Write((byte)64);writer.Write((byte)0);writer.Write((byte)0);writer.Write((ushort)1);writer.Write((ushort)32);writer.Write(png.Length);writer.Write(22);writer.Write(png);return path;
    }
}
