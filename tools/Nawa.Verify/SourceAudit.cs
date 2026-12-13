using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace Nawa.Verify;

public sealed record AuditFinding(string Severity,string Code,string File,int Line,string Message);
public sealed record ProjectEdge(string Project,string Target);
public sealed class AuditReport(string root)
{
    public string Root { get; } = root;
    public List<string> Projects { get; } = [];
    public List<ProjectEdge> ProjectReferences { get; } = [];
    public List<string> PackageReferences { get; } = [];
    public List<AuditFinding> Findings { get; } = [];
    public int SourceFileCount { get; set; }
    public bool Passed => Findings.All(x => x.Severity != "error");
}

public static class SourceAudit
{
    private static readonly HashSet<string> ExcludedDirectories = new(StringComparer.OrdinalIgnoreCase) { "bin","obj",".git",".avalonia-build-tasks","output","artifacts","publish",".vs","TestResults" };
    private static readonly Regex OldRuntime = new(@"(?<![\w])(?:node(?:js)?|npm|npx|pnpm|yarn|cargo|rustc|rustup|electron|python(?:[23](?:\.\d+)?)?)(?:\.(?:exe|cmd|bat))?(?![\w])",RegexOptions.IgnoreCase | RegexOptions.CultureInvariant,TimeSpan.FromSeconds(1));
    private static readonly Regex BrowserPackage = new(@"(?:^|[.\-])(?:Electron|WebView2?|CefSharp|CefGlue|BlazorWebView|Chromium|NodeJS)(?:$|[.\-])",RegexOptions.IgnoreCase | RegexOptions.CultureInvariant,TimeSpan.FromSeconds(1));
    private static readonly Regex OldReference = new(@"(?:apps[/\\](?:dotnet|shell|docs|sheets|slides|pdf)|NodeDocumentWorker|EditorHostService|Nawa\.Web|Microsoft\.Web\.WebView2|BlazorWebView|CefSharp|ElectronNET)",RegexOptions.IgnoreCase | RegexOptions.CultureInvariant,TimeSpan.FromSeconds(1));
    private static readonly Regex LiteralProcess = new("(?:new\\s+ProcessStartInfo|Process\\.Start)\\s*\\(\\s*@?\"([^\"]+)\"",RegexOptions.CultureInvariant,TimeSpan.FromSeconds(1));
    private static readonly Regex AssignedExecutable = new("\\bFileName\\s*=\\s*@?\"([^\"]+)\"",RegexOptions.CultureInvariant,TimeSpan.FromSeconds(1));
    private static readonly Regex HostBridge = new(@"\b(?:AddHostObjectToScript|RegisterHostObject|WebMessageReceived|MessageReceivedFromScript|ScriptMessageReceived)\b",RegexOptions.CultureInvariant,TimeSpan.FromSeconds(1));
    private static readonly IReadOnlyDictionary<string,(string Code,string Message)> ReviewedProcesses = new Dictionary<string,(string,string)>(StringComparer.Ordinal)
    {
        ["src/Nawa.Core/Mcp/McpService.cs"] = ("OPTIONAL_MCP_PROCESS","Configured stdio MCP servers may require their own installed runtime; no server is required to start Nawa."),
        ["src/Nawa.Core/Models/ModelService.cs"] = ("OPTIONAL_MODEL_PROCESS","Local model executables are launched only through the configured model service; hosted models need no local server."),
        ["src/Nawa.Core/Agents/AgentTools.cs"] = ("APPROVED_SHELL_TOOL","The approved command tool uses the operating-system shell; its requested commands may invoke optional programs."),
        ["src/Nawa.Core/Security/MxcExecutionService.cs"] = ("MXC_PROCESS_BOUNDARY","Approved agent commands and configured stdio MCP servers use this reviewed execution boundary. Enabled protection requires the explicit MXC backend; native policy failures never retry as ordinary host processes."),
        ["src/Nawa.Documents/NativeOcr.cs"] = ("WINDOWS_SYSTEM_OCR_HELPER","User-requested OCR invokes the bundled C# Windows.Media.Ocr helper under the same installed package identity. No alternate OCR runtime is started."),
        ["src/Nawa.Desktop/Printing/NativePrintService.cs"] = ("OPTIONAL_OS_PRINT_SERVICE","User-requested Unix printing uses CUPS lp/lpstat; Windows printing uses system dialogs/GDI. No printer process is a startup dependency."),
        ["src/Nawa.Desktop/Hosting/AvaloniaNativeHost.cs"] = ("USER_REQUESTED_OS_LAUNCH","The native host opens reviewed files, folders and allowed links through the operating-system handler after the corresponding user action.")
    };

    public static AuditReport Run(string root)
    {
        root = Path.GetFullPath(root); var report = new AuditReport(root); var files = Enumerate(root,report).ToArray();
        foreach (var file in files.Where(x => Path.GetExtension(x).Equals(".csproj",StringComparison.OrdinalIgnoreCase))) report.Projects.Add(Relative(root,file));
        if (report.Projects.Count == 0) Add(report,"error","NO_PROJECTS",root,0,"No C# projects were found in this tree.");
        foreach (var file in files.Where(x => Path.GetExtension(x) is ".csproj" or ".props" or ".targets" or ".slnx")) InspectBuildXml(root,file,report);
        foreach (var file in files)
        {
            var relative = Relative(root,file); var extension = Path.GetExtension(file).ToLowerInvariant();
            var name = Path.GetFileName(file);
            if (name is "package.json" or "package-lock.json" or "pnpm-lock.yaml" or "yarn.lock" or "Cargo.toml" or "Cargo.lock" or "pyproject.toml" or "Pipfile")
                Add(report,"error","LEGACY_BUILD_MANIFEST",file,0,"A JavaScript/Rust/Python build manifest is present in the independent source tree.");
            if (extension is ".sh" or ".ps1" or ".cmd" or ".bat")
            {
                var lines = File.ReadAllLines(file);
                for (var i = 0; i < lines.Length; i++)
                {
                    var text = lines[i].Trim(); if (text.StartsWith('#') || text.StartsWith("REM ",StringComparison.OrdinalIgnoreCase) || text.StartsWith("::",StringComparison.Ordinal)) continue;
                    if (OldRuntime.IsMatch(text)) Add(report,"error","LEGACY_BUILD_COMMAND",file,i + 1,"Build/start script mentions a legacy runtime command. Review the complete command before shipping: " + text);
                }
            }
            if (extension != ".cs" || !(relative.StartsWith("src/",StringComparison.Ordinal) || relative.StartsWith("tools/Nawa.ApprovalAdmin/",StringComparison.Ordinal))) continue;
            report.SourceFileCount++;
            var source = File.ReadAllText(file);
            var code = Regex.Replace(source,@"(?m)^\s*//.*$","",RegexOptions.CultureInvariant,TimeSpan.FromSeconds(1));
            foreach (Match match in OldReference.Matches(code)) Add(report,"error","LEGACY_SOURCE_REFERENCE",file,LineOf(code,match.Index),"Source references a previous application component or browser host: " + match.Value);
            var optional = relative is "src/Nawa.Core/Mcp/McpService.cs" or "src/Nawa.Core/Models/ModelService.cs" or "src/Nawa.Core/Agents/AgentTools.cs";
            foreach (Match match in LiteralProcess.Matches(code).Cast<Match>().Concat(AssignedExecutable.Matches(code).Cast<Match>()))
                if (OldRuntime.IsMatch(match.Groups[1].Value)) Add(report,optional ? "info" : "error",optional ? "OPTIONAL_CONFIGURED_RUNTIME" : "LEGACY_STARTUP_PROCESS",file,LineOf(code,match.Index),optional ? "External executable appears in an optional user-configured/approved tool adapter; it is not an application startup dependency." : "Required source code starts a legacy runtime: " + match.Groups[1].Value);
            if (code.Contains("ProcessStartInfo",StringComparison.Ordinal) || code.Contains("Process.Start(",StringComparison.Ordinal) || Regex.IsMatch(code,@"\bnew\s+(?:System\.Diagnostics\.)?Process\b",RegexOptions.CultureInvariant,TimeSpan.FromSeconds(1)))
            {
                if (ReviewedProcesses.TryGetValue(relative,out var adapter)) Add(report,"info",adapter.Code,file,0,adapter.Message);
                else Add(report,"error","UNREVIEWED_PROCESS_LAUNCH",file,0,"A process-launching source file is outside the reviewed optional adapters. Review its startup and configuration boundary before adding a narrowly scoped allowance.");
            }
            if (code.Contains("NativeWebView",StringComparison.Ordinal) && relative is not ("src/Nawa.Desktop/Views/SourceDocumentView.cs" or "src/Nawa.Desktop/Controls/ChatResponsePresenter.cs"))
                Add(report,"error","UNREVIEWED_WEB_HOST",file,0,"Only reviewed source-document and sanitized static chat previews may create a native web control.");
            if (relative == "src/Nawa.Desktop/Controls/ChatResponsePresenter.cs")
                Add(report,"info","STATIC_CHAT_HTML_PREVIEW",file,0,"Completed HTML/CSS reply blocks use the bounded allowlist/CSP policy in ChatHtmlPreviewPolicy. Scripts, external content, local file reads, navigation and native bridges are disabled; unavailable OS previews expose their source instead.");
            if (HostBridge.IsMatch(code)) Add(report,"error","DOCUMENT_SCRIPT_HOST_BRIDGE",file,0,"Document previews must not expose a privileged native message/object bridge to document scripts.");
        }
        CheckNativeClosure(root, report);
        report.Projects.Sort(StringComparer.Ordinal); report.PackageReferences.Sort(StringComparer.Ordinal);
        return report;
    }

    private static void InspectBuildXml(string root,string file,AuditReport report)
    {
        var document = ReadXml(file); var directory = Path.GetDirectoryName(file)!;
        var sdk = document.Root?.Attribute("Sdk")?.Value ?? "";
        var relativeProject = Relative(root,file);
        var optionalRemote = relativeProject == "src/Nawa.Remote/Nawa.Remote.csproj";
        if (sdk.Contains(".Sdk.Web",StringComparison.OrdinalIgnoreCase) || sdk.Contains(".Sdk.Razor",StringComparison.OrdinalIgnoreCase))
            Add(report, optionalRemote ? "info" : "error", optionalRemote ? "OPTIONAL_REMOTE_SERVER" : "WEB_SDK",file,0,optionalRemote ? "This separate, optional C# server belongs to Nawa.Remote.slnx. Native Desktop/CLI dependency closure must exclude it." : "The native distribution must not require the Web or Razor SDK: " + sdk);
        foreach (var element in document.Descendants())
        {
            var name = element.Name.LocalName; var line = (element as IXmlLineInfo)?.LineNumber ?? 0;
            if (name == "ProjectReference" && element.Attribute("Include") is { } reference)
            {
                var target = ResolvePath(directory,reference.Value,root,file);
                if (target is null) Add(report,"error","UNRESOLVED_PROJECT_REFERENCE",file,line,"Cannot statically resolve project reference: " + reference.Value);
                else if (!Within(root,target)) Add(report,"error","EXTERNAL_PROJECT_REFERENCE",file,line,"Project reference escapes the standalone tree: " + reference.Value);
                else
                {
                    report.ProjectReferences.Add(new(Relative(root,file),Relative(root,target)));
                    if (!File.Exists(target)) Add(report,"error","MISSING_PROJECT_REFERENCE",file,line,"Referenced project is missing: " + reference.Value);
                }
            }
            if (name == "PackageReference")
            {
                var id = element.Attribute("Include")?.Value ?? element.Attribute("Update")?.Value ?? "";
                if (!report.PackageReferences.Contains(id,StringComparer.OrdinalIgnoreCase)) report.PackageReferences.Add(id);
                if (id == "Avalonia.Controls.WebView" && Relative(root,file) == "src/Nawa.Desktop/Nawa.Desktop.csproj")
                    Add(report,"info","OPTIONAL_OS_HTML_PREVIEW",file,line,"Source-document previews and sanitized static chat previews use the operating-system web component on demand. The shell and Office controls remain native. Verify that no privileged bridge is exposed to document or chat content.");
                else if (id == "Microsoft.Copilot.SDK") Add(report,"info","COPILOT_SDK_RUNTIME",file,line,"The official Copilot SDK supplies the agent harness and its pinned native runtime bundle. Nawa host tools retain their policy and approval boundary; this SDK integration is an intentional application dependency.");
                else if (id == "Microsoft.Mxc.Sdk") Add(report,"info","MXC_NATIVE_RUNTIME",file,line,"The official MXC SDK supplies process containment. Package availability alone does not prove that the selected backend can enforce policy on the target machine.");
                else if (BrowserPackage.IsMatch(id)) Add(report,"error","BROWSER_RUNTIME_PACKAGE",file,line,"Browser/legacy runtime package: " + id);
            }
            if (name == "FrameworkReference" && element.Attribute("Include")?.Value == "Microsoft.AspNetCore.App" && !optionalRemote && relativeProject != "tests/Nawa.Remote.Tests/Nawa.Remote.Tests.csproj") Add(report,"error","WEB_FRAMEWORK",file,line,"The native application must not depend on the ASP.NET shared framework.");
            if (name == "Exec" && element.Attribute("Command") is { } command && OldRuntime.IsMatch(command.Value)) Add(report,"error","LEGACY_BUILD_COMMAND",file,line,"Build target invokes a legacy runtime: " + command.Value);
            if (name is "Compile" or "Content" or "EmbeddedResource" or "AvaloniaResource" or "None" or "Import")
            {
                var attribute = element.Attribute(name == "Import" ? "Project" : "Include") ?? element.Attribute("Update");
                if (attribute is null) continue;
                CheckSourcePaths(attribute.Value,element,name == "Import");
            }
            if (name == "HintPath") CheckSourcePaths(element.Value,element,true);
            if (name == "Copy" && element.Attribute("SourceFiles") is { } inputs) CheckSourcePaths(inputs.Value,element,false);
            if (name == "Project" && element.Attribute("Path") is { } solutionProject) CheckSourcePaths(solutionProject.Value,element,true);
        }

        void CheckSourcePaths(string values,XElement element,bool required)
        {
            foreach (var value in values.Split(';',StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                if (value.StartsWith("@(",StringComparison.Ordinal)) { Add(report,"warning","DYNAMIC_BUILD_INPUT",file,(element as IXmlLineInfo)?.LineNumber ?? 0,"Review dynamically supplied build inputs: " + value); continue; }
                var target = ResolvePath(directory,value,root,file);
                if (target is null) { Add(report,required ? "error" : "warning","UNRESOLVED_BUILD_INPUT",file,(element as IXmlLineInfo)?.LineNumber ?? 0,"Cannot statically resolve source/build input: " + value); continue; }
                if (!Within(root,target)) Add(report,"error","EXTERNAL_BUILD_INPUT",file,(element as IXmlLineInfo)?.LineNumber ?? 0,"Build input escapes the standalone tree: " + value);
                else if (!value.Contains('*') && !value.Contains('?') && required && !File.Exists(target)) Add(report,"error","MISSING_BUILD_INPUT",file,(element as IXmlLineInfo)?.LineNumber ?? 0,"Required build input is missing: " + value);
            }
        }
    }

    private static void CheckNativeClosure(string root, AuditReport report)
    {
        const string remote = "src/Nawa.Remote/Nawa.Remote.csproj";
        foreach (var entry in new[] { "src/Nawa.Desktop/Nawa.Desktop.csproj", "src/Nawa.Cli/Nawa.Cli.csproj", "src/Nawa.Ocr.Windows/Nawa.Ocr.Windows.csproj" })
        {
            var seen = new HashSet<string>(StringComparer.Ordinal); var pending = new Queue<string>(); pending.Enqueue(entry);
            while (pending.TryDequeue(out var project))
            {
                if (!seen.Add(project)) continue;
                if (project == remote) Add(report,"error","REMOTE_IN_NATIVE_GRAPH",Path.Combine(root,entry),0,"The native application transitively depends on the optional remote server.");
                foreach (var edge in report.ProjectReferences.Where(edge => edge.Project == project)) pending.Enqueue(edge.Target);
            }
        }
        var solution = Path.Combine(root,"Nawa.slnx");
        if (File.Exists(solution) && ReadXml(solution).Descendants().Any(element => element.Name.LocalName == "Project" && (element.Attribute("Path")?.Value.Replace('\\','/').Contains("Nawa.Remote",StringComparison.Ordinal) ?? false)))
            Add(report,"error","REMOTE_IN_NATIVE_SOLUTION",solution,0,"Use the separate Nawa.Remote.slnx for the optional remote host. Native build/start must not require it.");
    }

    private static string? ResolvePath(string directory,string value,string root,string project)
    {
        var replacements = new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase)
        {
            ["MSBuildThisFileDirectory"] = directory + Path.DirectorySeparatorChar,["MSBuildProjectDirectory"] = directory,
            ["MSBuildProjectName"] = Path.GetFileNameWithoutExtension(project),["SolutionDir"] = root + Path.DirectorySeparatorChar,
            ["Configuration"] = "Debug",["TargetFramework"] = "net10.0"
        };
        value = Regex.Replace(value,@"\$\(([^)]+)\)",match => replacements.TryGetValue(match.Groups[1].Value,out var known) ? known : match.Value,RegexOptions.CultureInvariant,TimeSpan.FromSeconds(1));
        if (value.Contains("$(",StringComparison.Ordinal) || value.Contains("%(",StringComparison.Ordinal)) return null;
        value = value.Replace('\\',Path.DirectorySeparatorChar).Replace('/',Path.DirectorySeparatorChar);
        if (!OperatingSystem.IsWindows() && Regex.IsMatch(value,@"^[A-Za-z]:[/\\]",RegexOptions.CultureInvariant,TimeSpan.FromSeconds(1))) return "/__external_windows_path__/" + value;
        var wildcard = value.IndexOfAny(['*','?']); if (wildcard >= 0) value = value[..wildcard];
        var full = Path.GetFullPath(value.Length == 0 ? "." : value,directory);
        return PhysicalPath(full);
    }
    private static string PhysicalPath(string path)
    {
        var full = Path.GetFullPath(path); var root = Path.GetPathRoot(full)!; var current = root;
        foreach (var part in full[root.Length..].Split([Path.DirectorySeparatorChar,Path.AltDirectorySeparatorChar],StringSplitOptions.RemoveEmptyEntries))
        {
            current = Path.Combine(current,part); FileSystemInfo item = Directory.Exists(current) ? new DirectoryInfo(current) : new FileInfo(current);
            if (item.Exists && item.LinkTarget is not null) current = item.ResolveLinkTarget(true)?.FullName ?? throw new IOException("Unresolvable symbolic link in build input: " + path);
        }
        return Path.GetFullPath(current);
    }
    internal static bool Within(string root,string path)
    {
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root)); path = Path.GetFullPath(path);
        return path.Equals(root,comparison) || path.StartsWith(root + Path.DirectorySeparatorChar,comparison);
    }
    internal static XDocument ReadXml(string file)
    {
        using var reader = XmlReader.Create(file,new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit,XmlResolver = null });
        return XDocument.Load(reader,LoadOptions.SetLineInfo);
    }
    private static IEnumerable<string> Enumerate(string root,AuditReport report)
    {
        var pending = new Stack<string>(); pending.Push(root);
        while (pending.TryPop(out var directory))
        {
            foreach (var item in new DirectoryInfo(directory).EnumerateFileSystemInfos().OrderBy(x => x.Name,StringComparer.Ordinal))
            {
                if (item is DirectoryInfo && ExcludedDirectories.Contains(item.Name)) continue;
                if (item.LinkTarget is not null) { Add(report,"error","SYMLINKED_SOURCE",item.FullName,0,"Source/build symlinks require a regular in-tree copy for a portable standalone archive."); continue; }
                if (item is DirectoryInfo) pending.Push(item.FullName); else yield return item.FullName;
            }
        }
    }
    private static string Relative(string root,string path) => Path.GetRelativePath(root,path).Replace('\\','/');
    private static int LineOf(string text,int offset) => text.AsSpan(0,offset).Count('\n') + 1;
    private static void Add(AuditReport report,string severity,string code,string file,int line,string message) => report.Findings.Add(new(severity,code,Relative(report.Root,file),line,message));
}
