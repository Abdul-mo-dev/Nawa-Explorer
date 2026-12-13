using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Nawa.Core.Agents;
using Nawa.Core.Models;

namespace Nawa.Core.Security;

/// <summary>An immutable, host-authored policy captured when a task is accepted.</summary>
public sealed record AgentSecurityPolicy
{
    public bool Enabled { get; init; }
    public string NetworkAccess { get; init; } = "none";
    public string[] ReadOnlyPaths { get; init; } = [];
    public string[] ReadWritePaths { get; init; } = [];
    public string[] DeniedPaths { get; init; } = [];
    public int MaxCommandSeconds { get; init; } = 120;
    public int MaxOutputKiB { get; init; } = 64;

    public static AgentSecurityPolicy FromSettings(JsonObject settings)
    {
        var policy = new AgentSecurityPolicy
        {
            Enabled = settings.ReadFlag("mxcEnabled"),
            NetworkAccess = settings.ReadText("mxcNetworkAccess", "none"),
            ReadOnlyPaths = ReadPaths(settings, "mxcReadOnlyPaths"),
            ReadWritePaths = ReadPaths(settings, "mxcReadWritePaths"),
            DeniedPaths = ReadPaths(settings, "mxcDeniedPaths"),
            MaxCommandSeconds = settings.Number("mxcMaxCommandSeconds", 120),
            MaxOutputKiB = settings.Number("mxcMaxOutputKiB", 64)
        };
        if (policy.NetworkAccess is not ("none" or "allowed")) throw new ArgumentException("MXC network access must be none or allowed.");
        if (policy.MaxCommandSeconds is < 1 or > 600) throw new ArgumentException("MXC command timeout must be between 1 and 600 seconds.");
        if (policy.MaxOutputKiB is < 4 or > 1024) throw new ArgumentException("MXC output limit must be between 4 and 1024 KiB.");
        return policy;
    }

    private static string[] ReadPaths(JsonObject settings, string key)
    {
        if (!settings.ContainsKey(key)) return [];
        if (settings[key] is not JsonArray array || array.Count > 64) throw new ArgumentException($"{key} must contain at most 64 absolute paths.");
        return array.Select(value =>
        {
            if (value is not JsonValue item || !item.TryGetValue<string>(out var path) || string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path) || path.Contains('\0'))
                throw new ArgumentException($"{key} requires absolute local paths.");
            return Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        }).Distinct(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal).ToArray();
    }

    public JsonObject Json() => new()
    {
        ["enabled"] = Enabled, ["networkAccess"] = NetworkAccess,
        ["readOnlyPaths"] = new JsonArray(ReadOnlyPaths.Select(x => (JsonNode?)JsonValue.Create(x)).ToArray()),
        ["readWritePaths"] = new JsonArray(ReadWritePaths.Select(x => (JsonNode?)JsonValue.Create(x)).ToArray()),
        ["deniedPaths"] = new JsonArray(DeniedPaths.Select(x => (JsonNode?)JsonValue.Create(x)).ToArray()),
        ["maxCommandSeconds"] = MaxCommandSeconds, ["maxOutputKiB"] = MaxOutputKiB,
        ["modelConnections"] = "Explicitly configured model APIs are host connections. Agent tools use this policy.",
        ["uiPolicySupported"] = OperatingSystem.IsWindows() || OperatingSystem.IsMacOS(),
        ["resourceLimits"] = "Wall-clock timeout, bounded output and an isolated process environment. UI and clipboard restrictions apply on Windows ProcessContainer and macOS Seatbelt; Linux Bubblewrap does not enforce UI policy. CPU and memory quotas are not provided by the selected MXC process API."
    };

    public string Fingerprint => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Json().ToJsonString()))).ToLowerInvariant();
}

/// <summary>
/// Host tools are a constrained broker; untrusted executable workloads are additionally
/// contained by MXC. A tool approval never widens this independently captured policy.
/// </summary>
public sealed class AgentSecurityScope
{
    private static readonly StringComparer Paths = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
    private readonly string[] readRoots;
    private readonly string[] writeRoots;
    private readonly string[] denies;
    private readonly Dictionary<string, string> capturedRoots = new(Paths);
    public AgentSecurityPolicy Policy { get; }
    public string? Workspace { get; }
    public string DataDirectory { get; }
    public string ApplicationDirectory { get; }
    public string ScopeKey { get; }

    public AgentSecurityScope(AgentSecurityPolicy policy, string dataDirectory, string applicationDirectory, string? workspace = null, IEnumerable<string>? selectedFiles = null)
    {
        Policy = policy; DataDirectory = Path.GetFullPath(dataDirectory); ApplicationDirectory = Path.GetFullPath(applicationDirectory);
        Workspace = string.IsNullOrWhiteSpace(workspace) ? null : Path.GetFullPath(workspace);
        var capturedReads = policy.ReadOnlyPaths.Concat(policy.ReadWritePaths).Concat(Workspace is null ? [] : [Workspace])
            .Concat(selectedFiles ?? []).Select(Capture).Distinct(Paths).ToArray();
        readRoots = capturedReads.Where(path => !capturedReads.Any(parent => !Paths.Equals(parent, path) && Within(parent, path))).OrderBy(path => path, Paths).ToArray();
        writeRoots = policy.ReadWritePaths.Select(Capture).Distinct(Paths).ToArray();
        // Credentials, agent session state, and approval records are never exposed as agent files.
        denies = policy.DeniedPaths.Append(DataDirectory).SelectMany(path => new[] { Path.GetFullPath(path), Physical(path) }).Distinct(Paths).ToArray();
        ScopeKey = policy.Fingerprint + ":" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join('\n', readRoots)))).ToLowerInvariant();
    }

    private string Capture(string path)
    {
        var original = Path.GetFullPath(path); var resolved = Physical(original);
        capturedRoots[original] = resolved; return resolved;
    }

    public static string Physical(string path) => AgentTools.PhysicalPath(Path.GetFullPath(path));
    private static bool Within(string root, string path) => AgentTaskContext.Within(root, path);

    public string RequirePath(string path, bool write = false)
    {
        var full = Path.GetFullPath(Path.IsPathRooted(path) ? path : Path.Combine(Workspace ?? Environment.CurrentDirectory, path));
        if (!Policy.Enabled) return full;
        foreach (var (original, resolved) in capturedRoots)
            if (!Paths.Equals(Physical(original), resolved)) throw new UnauthorizedAccessException("An MXC file grant changed its physical location. Start a new task after reviewing the folder.");
        var physical = Physical(full);
        if (denies.Any(root => Within(root, physical) || Within(root, full))) throw new UnauthorizedAccessException("MXC policy denies this path.");
        var grants = write ? writeRoots : readRoots;
        if (!grants.Any(root => Within(root, physical))) throw new UnauthorizedAccessException(write
            ? "MXC requires an explicit writable-folder grant in Settings before this change. Tool approval alone does not grant a folder."
            : "MXC allows only the selected workspace, selected files and explicitly granted read folders.");
        return full;
    }

    public bool CanRead(string path)
    {
        try { RequirePath(path); return true; } catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException) { return false; }
    }

    public void RequireNetwork()
    {
        if (Policy.Enabled && Policy.NetworkAccess != "allowed") throw new UnauthorizedAccessException("Agent network access is blocked by the MXC setting. The configured model connection remains available.");
    }

    public IReadOnlyList<string> ReadRoots => readRoots;
    public IReadOnlyList<string> WriteRoots => writeRoots;
    public IReadOnlyList<string> DeniedRoots => denies;

    public JsonObject Json()
    {
        var value = Policy.Json(); value["workspaceReadGrant"] = Workspace;
        value["effectiveReadPaths"] = new JsonArray(readRoots.Select(x => (JsonNode?)JsonValue.Create(x)).ToArray());
        value["policyId"] = ScopeKey; return value;
    }
}
