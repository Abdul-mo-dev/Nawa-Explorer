using System.Text;
using System.Text.Json;

namespace Nawa.Verify;

public static class Program
{
    public static async Task<int> Main(string[] args)
    {
        try
        {
            if (args.Length == 0 || args[0] is "help" or "--help" or "-h")
            {
                Console.WriteLine("""
                    Nawa.Verify — independent .NET build and package verification

                    audit [root] [--json file]
                      Check project/source references, build scripts and required startup code.
                      User-configured MCP/local model processes and approved shell tools are reported separately.

                    notices [root] [output.md] [--assets file] [--json file] [--licenses-directory directory] [--strict]
                      Read the selected restored NuGet graph (Desktop by default) and local metadata. Include runtime,
                      native and build/metadata packages; copy bundled license/notice text beside the report.
                      --strict also fails for missing project URLs or legacy license-URL-only metadata.

                    distribution [directory] --runtime rid [--json file]
                      Inspect a self-contained publish: dependency target, native architectures,
                      runtime files, Windows OCR helper and retained notices. No code is executed.

                    Exit codes: 0 = completed; 1 = audit failure; 2 = missing license metadata or command/input error.
                    This tool does not execute audited code or perform a vulnerability/network scan.
                    """);
                return 0;
            }
            var options = Options.Parse(args.Skip(1).ToArray());
            var root = Path.GetFullPath(options.Positionals.FirstOrDefault() ?? ".");
            if (!Directory.Exists(root)) throw new DirectoryNotFoundException(root);
            switch (args[0])
            {
                case "audit":
                {
                    if (options.Positionals.Count > 1) throw new ArgumentException("audit accepts one positional root directory.");
                    var report = SourceAudit.Run(root);
                    if (options.Value("json") is { } json) await WriteAsync(json,JsonSerializer.Serialize(report,JsonOptions));
                    foreach (var finding in report.Findings) Console.WriteLine($"{finding.Severity.ToUpperInvariant()} {finding.Code} {finding.File}{(finding.Line > 0 ? ":" + finding.Line : "")}: {finding.Message}");
                    Console.WriteLine($"Audit {(report.Passed ? "passed" : "failed")}: {report.Projects.Count} projects, {report.ProjectReferences.Count} project references, {report.SourceFileCount} source files, {report.Findings.Count(x => x.Severity == "error")} errors, {report.Findings.Count(x => x.Severity == "warning")} warnings.");
                    Console.WriteLine("Scope: source/build architecture checks; configurable external tools and native NuGet dependencies are not treated as mandatory legacy runtimes. This is not a complete security or feature-parity proof.");
                    return report.Passed ? 0 : 1;
                }
                case "notices":
                {
                    if (options.Positionals.Count > 2) throw new ArgumentException("notices accepts a root directory and optional Markdown output path.");
                    var assets = options.Value("assets") is { } explicitAssets ? Path.GetFullPath(explicitAssets) : Path.Combine(root,"src","Nawa.Desktop","obj","project.assets.json");
                    var output = options.Positionals.ElementAtOrDefault(1) is { } path ? Path.GetFullPath(path) : null;
                    var licenses = options.Value("licenses-directory") is { } explicitLicenses ? Path.GetFullPath(explicitLicenses) : output is null ? null : Path.Combine(Path.GetDirectoryName(output)!,"licenses");
                    var report = PackageNotices.Read(assets);
                    SupplementalNotices.AddSourceNotices(report,root);
                    if (output is not null) SupplementalNotices.AddPublishedRuntimeNotices(report,Path.GetDirectoryName(output)!,root);
                    if (licenses is not null) PackageNotices.CopyBundledNotices(report,licenses);
                    var markdown = PackageNotices.Markdown(report,output,licenses);
                    if (output is not null) await WriteAsync(output,markdown); else Console.WriteLine(markdown);
                    if (options.Value("json") is { } json) await WriteAsync(json,JsonSerializer.Serialize(report,JsonOptions));
                    foreach (var package in report.Packages.Where(x => x.Warnings.Count > 0)) Console.Error.WriteLine($"REVIEW {package.Id}/{package.Version}: {string.Join("; ",package.Warnings)}");
                    Console.WriteLine($"Notices: {report.Packages.Count} resolved NuGet packages, {report.Packages.Count(x => x.HasRuntimeAssets)} with runtime/native assets, {report.Packages.Count(x => x.LicenseStatus == "unknown")} unknown licenses.");
                    if (output is not null) Console.WriteLine($"Wrote {output}");
                    return report.Packages.Any(x => x.LicenseStatus == "unknown" || options.Has("strict") && x.Warnings.Count > 0) ? 2 : 0;
                }
                case "distribution":
                {
                    if (options.Positionals.Count > 1) throw new ArgumentException("distribution accepts one output directory.");
                    var report = DistributionAudit.Run(root,options.Value("runtime") ?? throw new ArgumentException("distribution requires --runtime, for example win-x64."));
                    if (options.Value("json") is { } json) await WriteAsync(json,JsonSerializer.Serialize(report,JsonOptions));
                    foreach (var finding in report.Findings) Console.WriteLine($"{finding.Severity.ToUpperInvariant()} {finding.Code} {finding.File}: {finding.Message}");
                    Console.WriteLine($"Distribution {(report.Passed ? "passed" : "failed")}: {report.Application}, {report.Runtime}, {report.FileCount} files, {report.Findings.Count(x => x.Severity == "error")} errors.");
                    Console.WriteLine("Scope: static package/layout and binary-header checks; operating-system prerequisites, signing, printer jobs and real account access require target-platform validation.");
                    return report.Passed ? 0 : 1;
                }
                default: throw new ArgumentException("Unknown command. Use audit, notices or distribution; --help shows usage.");
            }
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException or InvalidOperationException or KeyNotFoundException or FormatException or JsonException or System.Xml.XmlException)
        { Console.Error.WriteLine("Verification failed: " + error.Message); return 2; }
    }
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true,PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
    private static async Task WriteAsync(string path,string text)
    {
        path = Path.GetFullPath(path); Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        await File.WriteAllTextAsync(path,text,new UTF8Encoding(false));
    }
    private sealed class Options
    {
        public List<string> Positionals { get; } = [];
        private readonly Dictionary<string,string?> values = new(StringComparer.Ordinal);
        public string? Value(string name) => values.GetValueOrDefault(name);
        public bool Has(string name) => values.ContainsKey(name);
        public static Options Parse(string[] args)
        {
            var options = new Options();
            for (var i = 0; i < args.Length; i++)
            {
                var value = args[i];
                if (!value.StartsWith("--",StringComparison.Ordinal)) { options.Positionals.Add(value); continue; }
                var key = value[2..];
                if (key is not ("json" or "assets" or "licenses-directory" or "runtime" or "strict")) throw new ArgumentException("Unknown option: " + value);
                if (options.values.ContainsKey(key)) throw new ArgumentException("Option was supplied twice: " + value);
                if (key == "strict") options.values[key] = null;
                else { if (++i == args.Length || args[i].StartsWith("--",StringComparison.Ordinal)) throw new ArgumentException("Missing value for " + value); options.values[key] = args[i]; }
            }
            return options;
        }
    }
}
