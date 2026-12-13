using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text.Json;

namespace Nawa.Verify;

public sealed class DistributionReport(string directory,string runtime)
{
    public string Directory { get; } = directory;
    public string Runtime { get; } = runtime;
    public string Application { get; set; } = "";
    public int FileCount { get; set; }
    public List<AuditFinding> Findings { get; } = [];
    public bool Passed => Findings.All(x => x.Severity != "error");
}

/// <summary>Checks a completed portable publish without loading any application/native code.</summary>
public static class DistributionAudit
{
    private static readonly HashSet<string> Runtimes = new(StringComparer.Ordinal) { "win-x64","win-arm64","linux-x64","linux-arm64","osx-x64","osx-arm64" };
    private static readonly HashSet<string> ProhibitedFiles = new(StringComparer.OrdinalIgnoreCase)
    {
        "node","node.exe","nodejs","nodejs.exe","npm","npm.cmd","npx","npx.cmd","pnpm","pnpm.cmd","yarn","yarn.cmd",
        "cargo","cargo.exe","rustc","rustc.exe","rustup","rustup.exe","electron","electron.exe","app.asar","python","python.exe","python3","python3.exe","pythonw.exe",
        "package.json","package-lock.json","pnpm-lock.yaml","yarn.lock","Cargo.toml","Cargo.lock",
        "tesseract55.dll","tesseract.exe","leptonica-1.87.0.dll",
        "libx264_plugin.dll","libx26410b_plugin.dll","libdolby_surround_decoder_plugin.dll","libheadphone_channel_mixer_plugin.dll",
        "liblua_plugin.dll","libremoteosd_plugin.dll","libi420_rgb_mmx_plugin.dll","libdeinterlace_plugin.dll","libhqdn3d_plugin.dll","libvisual_plugin.dll"
    };

    public static DistributionReport Run(string directory,string runtime)
    {
        if (!Runtimes.Contains(runtime)) throw new ArgumentException("Choose a supported Windows, Linux or macOS x64/arm64 runtime.",nameof(runtime));
        directory = Path.GetFullPath(directory); if (!System.IO.Directory.Exists(directory)) throw new DirectoryNotFoundException(directory);
        var report = new DistributionReport(directory,runtime);
        foreach (var file in Enumerate(directory,report))
        {
            report.FileCount++;
            if (ProhibitedFiles.Contains(Path.GetFileName(file))) Add(report,"error","LEGACY_DISTRIBUTION_FILE",file,"A previous runtime/build artifact was included in the portable distribution.");
            if (file.EndsWith(".traineddata",StringComparison.OrdinalIgnoreCase)) Add(report,"error","NON_WINDOWS_OCR_PAYLOAD",file,"OCR must use Windows.Media.Ocr and installed Windows recognizers, not bundled Tesseract language data.");
        }
        var configurations = System.IO.Directory.GetFiles(directory,"*.runtimeconfig.json",SearchOption.TopDirectoryOnly);
        if (configurations.Length != 1)
        { Add(report,"error","APPLICATION_MANIFEST",directory,"Each distribution directory must contain exactly one application runtimeconfig. Publish the CLI and administrator tool in their separate cli/admin directories."); return report; }
        var name = Path.GetFileName(configurations[0])[..^".runtimeconfig.json".Length]; report.Application = name;
        var administrator = name == "nawa-approval";
        var ocrHelper = name == "nawa-ocr"; var hasVlc = false; var hasCopilot = false; var hasMxc = false;
        if (name is not ("Nawa" or "nawa" or "nawa-approval" or "nawa-ocr")) Add(report,"error","APPLICATION_IDENTITY",configurations[0],"This is not a recognized native Desktop, CLI, Windows OCR helper or administrator publication.");
        if (ocrHelper && !runtime.StartsWith("win-",StringComparison.Ordinal)) Add(report,"error","OCR_PLATFORM",configurations[0],"The Windows.Media.Ocr helper must only be published for Windows.");
        if (administrator && !runtime.StartsWith("win-",StringComparison.Ordinal)) Add(report,"error","ADMIN_PLATFORM",configurations[0],"The existing administrator authority uses Windows DPAPI/CNG and must only be published for Windows.");
        using (var configuration = JsonDocument.Parse(File.ReadAllText(configurations[0])))
        {
            var options = configuration.RootElement.GetProperty("runtimeOptions");
            if (!options.TryGetProperty("tfm",out var framework) || framework.GetString() != "net10.0") Add(report,"error","TARGET_FRAMEWORK",configurations[0],"The standalone distribution must target net10.0.");
            if (options.TryGetProperty("framework",out _) || options.TryGetProperty("frameworks",out _)) Add(report,"error","FRAMEWORK_DEPENDENT_PUBLISH",configurations[0],"This portable distribution must include its .NET runtime.");
        }
        var depsPath = Path.Combine(directory,name + ".deps.json");
        if (!File.Exists(depsPath)) Add(report,"error","DEPENDENCY_MANIFEST",depsPath,"The application dependency manifest is missing.");
        else
        {
            using var dependencies = JsonDocument.Parse(File.ReadAllText(depsPath)); var json = dependencies.RootElement;
            var target = json.GetProperty("runtimeTarget").GetProperty("name").GetString() ?? "";
            if (!target.EndsWith('/' + runtime,StringComparison.Ordinal)) Add(report,"error","PUBLISH_RUNTIME",depsPath,"The published dependency target does not match the requested runtime: " + target);
            var libraries = json.GetProperty("libraries").EnumerateObject().Select(x => x.Name).ToArray();
            hasVlc = libraries.Any(x => x.StartsWith("LibVLCSharp/",StringComparison.Ordinal));
            hasCopilot = libraries.Any(x => x.StartsWith("Microsoft.Copilot.SDK/",StringComparison.Ordinal));
            hasMxc = libraries.Any(x => x.StartsWith("Microsoft.Mxc.Sdk/",StringComparison.Ordinal));
            var expectedPack = "runtimepack.Microsoft.NETCore.App.Runtime." + runtime + "/";
            if (!libraries.Any(x => x.StartsWith(expectedPack,StringComparison.Ordinal))) Add(report,"error","RUNTIME_PACK",depsPath,"The matching self-contained .NET runtime pack is absent from the dependency graph.");
            foreach (var library in libraries)
            {
                var id = library.Split('/')[0];
                if (id.Contains("Electron",StringComparison.OrdinalIgnoreCase) || id.Contains("NodeJS",StringComparison.OrdinalIgnoreCase) || id.Contains("CefSharp",StringComparison.OrdinalIgnoreCase) || id.Contains("CefGlue",StringComparison.OrdinalIgnoreCase) || id.StartsWith("Microsoft.AspNetCore.",StringComparison.OrdinalIgnoreCase) || id.StartsWith("Tesseract",StringComparison.OrdinalIgnoreCase) || id is "Nawa.Web" or "Nawa.Remote")
                    Add(report,"error","LEGACY_DISTRIBUTION_DEPENDENCY",depsPath,"The native application includes a prohibited host/runtime dependency: " + library);
            }
            if (libraries.Any(x => x.StartsWith("Avalonia.Controls.WebView/",StringComparison.Ordinal))) Add(report,"info","OPTIONAL_OS_HTML_PREVIEW",depsPath,"HTML preview uses an optional operating-system web component; it is not a bundled browser runtime.");
            if (administrator)
            {
                if (!libraries.Any(x => x.StartsWith("Nawa.Licensing/",StringComparison.Ordinal))) Add(report,"error","ADMIN_LICENSING",depsPath,"The administrator tool must use the same native licensing authority implementation.");
                if (libraries.Any(x => x.StartsWith("Nawa.Core/",StringComparison.Ordinal) || x.StartsWith("Nawa.Documents/",StringComparison.Ordinal) || x.StartsWith("Avalonia/",StringComparison.Ordinal))) Add(report,"error","ADMIN_DEPENDENCY_GRAPH",depsPath,"The administrator publication must remain separate from the desktop, agent and document engines.");
            }
        }
        var windows = runtime.StartsWith("win-",StringComparison.Ordinal); var mac = runtime.StartsWith("osx-",StringComparison.Ordinal);
        Require(name + ".dll","APPLICATION_ASSEMBLY"); Require(name + (windows ? ".exe" : ""),"APPLICATION_HOST",true);
        Require(windows ? "coreclr.dll" : mac ? "libcoreclr.dylib" : "libcoreclr.so","RUNTIME_CORE",true);
        Require(windows ? "hostpolicy.dll" : mac ? "libhostpolicy.dylib" : "libhostpolicy.so","RUNTIME_HOST",true);
        if (hasCopilot)
        {
            Require("Microsoft.Copilot.SDK.dll", "COPILOT_SDK");
            var native = "runtimes/" + runtime + "/native/";
            Require(native + (windows ? "copilot.exe" : "copilot"), "COPILOT_RUNTIME", true);
            Require(native + (windows ? "copilot-runtime.exe" : "copilot-runtime"), "COPILOT_RUNTIME_WRAPPER", true);
            Require(native + "runtime.node", "COPILOT_RUNTIME_LIBRARY", true);
            Require(native + "copilot-sdk/index.js", "COPILOT_RUNTIME_ASSETS");
            Require("licenses/upstream/supplements/Copilot-Runtime-1.0.125/LICENSE.md", "COPILOT_RUNTIME_LICENSE");
        }
        if (hasMxc)
        {
            Require("Microsoft.Mxc.Sdk.dll", "MXC_SDK");
            if (runtime != "osx-x64") Require(windows ? "mxc_ffi.dll" : mac ? "libmxc_ffi.dylib" : "libmxc_ffi.so", "MXC_NATIVE_RUNTIME", true);
            Add(report,"info","MXC_TARGET_ACCEPTANCE",directory,"MXC process containment must be probed and tested after installation. An enabled policy fails closed if the selected OS backend cannot enforce it.");
        }
        if (administrator || ocrHelper)
        {
            Require("Nawa.Licensing.dll","ADMIN_LICENSING");
            if (administrator) Require("System.Security.Cryptography.ProtectedData.dll","ADMIN_PROTECTED_STORAGE");
            Require("System.Management.dll","ADMIN_MACHINE_IDENTITY");
            if (ocrHelper) { Require("WinRT.Runtime.dll","WINDOWS_OCR_PROJECTION"); Require("Microsoft.Windows.SDK.NET.dll","WINDOWS_OCR_SDK"); }
        }
        else
        {
            Require(windows ? "libSkiaSharp.dll" : mac ? "libSkiaSharp.dylib" : "libSkiaSharp.so","NATIVE_RENDERER",true);
            Require(windows ? "libHarfBuzzSharp.dll" : mac ? "libHarfBuzzSharp.dylib" : "libHarfBuzzSharp.so","NATIVE_TEXT_SHAPING",true);
            Require(windows ? "pdfium.dll" : mac ? "libpdfium.dylib" : "libpdfium.so","NATIVE_PDF",true);
            Require(windows ? "e_sqlite3.dll" : mac ? "libe_sqlite3.dylib" : "libe_sqlite3.so","NATIVE_DATABASE",true);
            if (windows)
            {
                var helper = name == "nawa" && Path.GetFileName(directory) == "cli" ? Path.GetFullPath(Path.Combine(directory,"..","ocr")) : Path.Combine(directory,"ocr");
                var executable = Path.Combine(helper,"nawa-ocr.exe");
                if (!File.Exists(executable) || !MatchesArchitecture(executable,runtime) || !File.Exists(Path.Combine(helper,"nawa-ocr.runtimeconfig.json"))) Add(report,"error","WINDOWS_OCR_HELPER",helper,"The matching C# Windows OCR helper is missing. Publish it once under the desktop's ocr directory.");
                Add(report,"info","WINDOWS_OCR_ACCEPTANCE_REQUIRED",helper,"Static packaging does not prove Windows OCR readiness. Install the signed MSIX and run Verify-Windows.ps1 to verify real package identity and actual installed recognizers.");
            }
            else Add(report,"info","WINDOWS_OCR_UNAVAILABLE",directory,"OCR uses Windows system APIs and is unavailable on this platform. Embedded document text extraction remains native.");
            if (name == "Nawa" && windows && hasVlc)
            {
                var native = "libvlc/" + runtime + "/"; Require(native + "libvlc.dll","NATIVE_MEDIA",true); Require(native + "libvlccore.dll","NATIVE_MEDIA_CORE",true);
                Require("Content/Licenses/VLC/native-source-receipt.json","NATIVE_MEDIA_PROVENANCE"); Require("Content/Licenses/VLC/excluded-native-components.json","NATIVE_MEDIA_EXCLUSIONS");
                VerifyMediaPayload(directory, runtime, report);
            }
        }
        foreach (var notice in new[] { "LICENSE","NOTICE","THIRD-PARTY-NOTICES.md","licenses/upstream/manifest.json","licenses/content/manifest.json" }) Require(notice,"DISTRIBUTION_NOTICE");
        var runtimeNotices = Path.Combine(directory,"licenses","dotnet");
        if (!System.IO.Directory.Exists(runtimeNotices) || !System.IO.Directory.EnumerateFiles(runtimeNotices,"*",SearchOption.AllDirectories).Any(x => Path.GetFileName(x).Equals("THIRD-PARTY-NOTICES.TXT",StringComparison.OrdinalIgnoreCase) || Path.GetFileName(x).Equals("THIRDPARTYNOTICES.TXT",StringComparison.OrdinalIgnoreCase)))
            Add(report,"error","RUNTIME_NOTICES",runtimeNotices,"The matching .NET runtime third-party notices have not been retained.");
        return report;

        void Require(string relative,string code,bool native = false)
        {
            var file = Path.Combine(directory,relative.Replace('/',Path.DirectorySeparatorChar));
            if (!File.Exists(file) || new FileInfo(file).Length == 0) { Add(report,"error",code,file,"A required published file is missing or empty: " + relative); return; }
            if (native && !MatchesArchitecture(file,runtime)) Add(report,"error","NATIVE_ARCHITECTURE",file,"The selected native asset does not match " + runtime + ".");
        }
    }

    private static void VerifyMediaPayload(string directory, string runtime, DistributionReport report)
    {
        var receipt = Path.Combine(directory, "Content", "Licenses", "VLC", "native-payload-after-exclusions.json");
        var folder = Path.Combine(directory, "libvlc", runtime);
        try
        {
            if (!File.Exists(receipt) || new FileInfo(receipt).Length > 2 * 1024 * 1024) throw new InvalidDataException("A bounded native media SHA-256 receipt is required.");
            using var json = JsonDocument.Parse(File.ReadAllText(receipt)); var root = json.RootElement;
            if (root.GetProperty("schema").GetInt32() != 1 || root.GetProperty("package").GetString() != "VideoLAN.LibVLC.Windows") throw new InvalidDataException("The media receipt has an unsupported identity or schema.");
            var architecture = root.GetProperty("architectures").GetProperty(runtime[4..]);
            var expected = architecture.GetProperty("files").EnumerateArray().ToArray();
            if (expected.Length is < 2 or > 1000 || architecture.GetProperty("count").GetInt32() != expected.Length) throw new InvalidDataException("The media receipt file count is invalid.");
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var item in expected)
            {
                var relative = item.GetProperty("path").GetString() ?? "";
                if (relative.Length == 0 || relative.Contains('\\') || relative.Contains(':') || Path.IsPathRooted(relative) || relative.Split('/').Any(p => p is "" or "." or "..") || !seen.Add(relative)) throw new InvalidDataException("The media receipt contains an unsafe or duplicate path.");
                var path = Path.Combine(folder, relative.Replace('/', Path.DirectorySeparatorChar));
                if (!File.Exists(path)) { Add(report, "error", "NATIVE_MEDIA_MISSING", path, "The pinned native media file is missing."); continue; }
                using var stream = File.OpenRead(path);
                if (stream.Length != item.GetProperty("bytes").GetInt64() || !Convert.ToHexStringLower(SHA256.HashData(stream)).Equals(item.GetProperty("sha256").GetString(), StringComparison.OrdinalIgnoreCase)) Add(report, "error", "NATIVE_MEDIA_HASH", path, "Native media bytes do not match the reviewed package and exclusion receipt.");
                if (path.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) && !MatchesArchitecture(path, runtime)) Add(report, "error", "NATIVE_ARCHITECTURE", path, "The media plugin does not match " + runtime + ".");
            }
            if (System.IO.Directory.Exists(folder)) foreach (var path in System.IO.Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories))
            {
                var relative = Path.GetRelativePath(folder, path).Replace('\\', '/');
                if (!seen.Contains(relative)) Add(report, "error", "NATIVE_MEDIA_EXTRA", path, "The media directory contains a file outside the reviewed native payload.");
            }
        }
        catch (Exception error) when (error is IOException or InvalidDataException or JsonException or InvalidOperationException or KeyNotFoundException or FormatException)
        { Add(report, "error", "NATIVE_MEDIA_RECEIPT", receipt, "Cannot validate the native media receipt: " + error.Message); }
    }

    private static IEnumerable<string> Enumerate(string directory,DistributionReport report)
    {
        foreach (var item in new DirectoryInfo(directory).EnumerateFileSystemInfos())
        {
            if (item.LinkTarget is not null) { Add(report,"error","DISTRIBUTION_SYMLINK",item.FullName,"Portable output must not depend on a symlink outside the archive."); continue; }
            if (item is DirectoryInfo)
            {
                // Each child application has its own separately audited runtime and notices.
                if (item.FullName == Path.Combine(report.Directory,"cli") || item.FullName == Path.Combine(report.Directory,"admin") || item.FullName == Path.Combine(report.Directory,"ocr")) continue;
                foreach (var child in Enumerate(item.FullName,report)) yield return child;
            }
            else yield return item.FullName;
        }
    }

    private static bool MatchesArchitecture(string file,string runtime)
    {
        using var stream = File.OpenRead(file); Span<byte> header = stackalloc byte[64]; if (stream.Read(header) < header.Length) return false;
        var arm = runtime.EndsWith("-arm64",StringComparison.Ordinal);
        if (runtime.StartsWith("win-",StringComparison.Ordinal))
        {
            if (header[0] != 'M' || header[1] != 'Z') return false; var offset = BinaryPrimitives.ReadInt32LittleEndian(header[60..]);
            if (offset < 64 || offset > stream.Length - 6) return false; stream.Position = offset;
            Span<byte> pe = stackalloc byte[6]; stream.ReadExactly(pe);
            return pe[..4].SequenceEqual("PE\0\0"u8) && BinaryPrimitives.ReadUInt16LittleEndian(pe[4..]) == (arm ? 0xaa64 : 0x8664);
        }
        if (runtime.StartsWith("linux-",StringComparison.Ordinal)) return header[..4].SequenceEqual(new byte[] { 0x7f,(byte)'E',(byte)'L',(byte)'F' }) && header[4] == 2 && header[5] == 1 && BinaryPrimitives.ReadUInt16LittleEndian(header[18..]) == (arm ? 183 : 62);
        var magic = BinaryPrimitives.ReadUInt32BigEndian(header);
        if (magic == 0xcffaedfe) return BinaryPrimitives.ReadUInt32LittleEndian(header[4..]) == (arm ? 0x0100000cU : 0x01000007U);
        if (magic is not (0xcafebabe or 0xcafebabf)) return false;
        var count = BinaryPrimitives.ReadUInt32BigEndian(header[4..]); if (count is 0 or > 32) return false;
        var entrySize = magic == 0xcafebabf ? 32 : 20; stream.Position = 8; var entry = new byte[entrySize];
        for (var i = 0; i < count; i++) { if (stream.Read(entry) != entrySize) return false; if (BinaryPrimitives.ReadUInt32BigEndian(entry) == (arm ? 0x0100000cU : 0x01000007U)) return true; }
        return false;
    }
    private static void Add(DistributionReport report,string severity,string code,string file,string message) => report.Findings.Add(new(severity,code,Path.GetRelativePath(report.Directory,file).Replace('\\','/'),0,message));
}
