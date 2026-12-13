using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Nawa.Core.Models;
using Nawa.Core.Security;

namespace Nawa.Core.Agents;

/// <summary>User-selected options are copied at acceptance; instructions are resolved by the host.</summary>
internal sealed record AgentTaskOptions(string Reasoning, string[] SkillIds, bool ProjectInstructions, string ApprovalMode)
{
    public static AgentTaskOptions Parse(JsonObject? input, string mode)
    {
        input ??= new();
        var allowed = new[] { "reasoning", "skillIds", "projectInstructions", "approvalMode" };
        if (input.Any(x => !allowed.Contains(x.Key))) throw new ArgumentException("Unknown task option.");
        var reasoning = input.ReadText("reasoning", "default");
        if (reasoning is not ("default" or "off" or "low" or "medium" or "high")) throw new ArgumentException("Choose default, off, low, medium, or high reasoning.");
        if (input.ContainsKey("skillIds") && input["skillIds"] is not JsonArray) throw new ArgumentException("Choose a list of skill IDs.");
        var ids = input.Strings("skillIds");
        if (ids.Length > 4 || ids.Distinct(StringComparer.Ordinal).Count() != ids.Length || ids.Any(x => string.IsNullOrWhiteSpace(x) || x.Length > 200 || x.Any(c => c < 32 || c is '/' or '\\'))) throw new ArgumentException("Choose up to four distinct installed skills.");
        var approval = input.ReadText("approvalMode", mode == "workspace" ? "scoped-read" : "ask");
        if (approval is not ("ask" or "scoped-read")) throw new ArgumentException("Choose ask or scoped-read approval mode.");
        return new(reasoning, ids, input.ReadFlag("projectInstructions", true), approval);
    }

    public JsonObject Json() => new()
    {
        ["reasoning"] = Reasoning, ["skillIds"] = new JsonArray(SkillIds.Select(x => (JsonNode?)JsonValue.Create(x)).ToArray()),
        ["projectInstructions"] = ProjectInstructions, ["approvalMode"] = ApprovalMode
    };

    public ModelProfile Apply(ModelProfile model) => Reasoning == "default" ? model : model with
    {
        ReasoningEffort = Reasoning == "off" ? "none" : Reasoning,
        // An explicit task selection replaces a profile's fixed thinking budget.
        ThinkingBudgetTokens = 0
    };
}

internal sealed record TaskInstruction(string Path, string Scope, string Content);
internal sealed record TaskSkill(string Id, string Name, string Directory, string Body);

internal sealed record AgentTaskContext(AgentTaskOptions Options, JsonObject Snapshot, string Instructions, string? PhysicalWorkspace, int MaxToolRounds)
{
    private static readonly StringComparer Paths = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
    private static string Digest(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text))).ToLowerInvariant();

    public static async Task<AgentTaskContext> CaptureAsync(string runId, string? workspace, JsonArray attachments, AgentTaskOptions options, ModelProfile model,
        Func<string, JsonObject, CancellationToken, Task<JsonNode?>>? host, string[] connections, CancellationToken ct, AgentSecurityScope? security = null)
    {
        var instructions = new List<TaskInstruction>();
        var skills = new List<TaskSkill>();
        var physicalRoot = workspace is null ? null : AgentTools.PhysicalPath(workspace);
        if (options.ProjectInstructions && physicalRoot is not null)
        {
            var directories = new HashSet<string>(Paths) { physicalRoot };
            foreach (var selected in attachments.OfType<JsonObject>())
            {
                var path = selected.ReadText("path");
                if (path.Length == 0) continue;
                path = AgentTools.PhysicalPath(path);
                var directory = Directory.Exists(path) ? path : Path.GetDirectoryName(path);
                for (var depth = 0; directory is not null && Within(physicalRoot, directory); depth++)
                {
                    if (depth >= 64 || directories.Count >= 256) throw new IOException("Select fewer or less deeply nested project directories.");
                    directories.Add(directory);
                    if (Paths.Equals(physicalRoot, directory)) break;
                    directory = Path.GetDirectoryName(directory);
                }
            }
            foreach (var directory in directories.OrderBy(x => x.Length).ThenBy(x => x, Paths))
            {
                ct.ThrowIfCancellationRequested();
                foreach (var name in new[] { "AGENTS.md", "CLAUDE.md" })
                {
                    var path = Path.Combine(directory, name);
                    if (!File.Exists(path)) continue;
                    security?.RequirePath(path);
                    if (instructions.Count >= 24) throw new IOException("Too many project instruction files. Select fewer scopes.");
                    var resolved = AgentTools.PhysicalPath(path);
                    if (!Within(physicalRoot, resolved)) throw new UnauthorizedAccessException("A project instruction file points outside the selected workspace.");
                    var text = await ReadBoundedTextAsync(path, 24_000, ct);
                    if (!Paths.Equals(resolved, AgentTools.PhysicalPath(path))) throw new IOException("Project instructions changed location while being read. Retry the task.");
                    instructions.Add(new(path, directory, text));
                    break; // AGENTS.md takes precedence over CLAUDE.md in the same directory.
                }
            }
        }

        if (options.SkillIds.Length > 0)
        {
            if (host is null) throw new InvalidOperationException("The skill service is unavailable.");
            var selected = await host("skills.resolve", new JsonObject { ["ids"] = new JsonArray(options.SkillIds.Select(x => (JsonNode?)JsonValue.Create(x)).ToArray()) }, ct) as JsonArray ?? throw new InvalidDataException("The selected skills could not be resolved.");
            if (selected.Count != options.SkillIds.Length) throw new InvalidDataException("A selected skill is unavailable.");
            for (var i = 0; i < selected.Count; i++)
            {
                var item = selected[i] as JsonObject ?? throw new InvalidDataException("Invalid skill snapshot.");
                if (item.ReadText("id") != options.SkillIds[i]) throw new InvalidDataException("Selected skills changed while preparing the task.");
                skills.Add(new(item.RequireText("id"), item.RequireText("name"), item.ReadText("directory"), item.RequireText("body", 32_000)));
            }
        }
        if (instructions.Sum(x => x.Content.Length) + skills.Sum(x => x.Body.Length) > 96_000) throw new IOException("Selected skills and project instructions exceed 96,000 characters.");

        var system = new StringBuilder();
        var maxToolRounds = 32;
        if (host is not null)
        {
            var settings = await host("settings.get", new JsonObject(), ct) as JsonObject;
            maxToolRounds = Math.Clamp(settings?.Number("maxToolRounds", 32) ?? 32, 1, 100);
            if (settings?.ReadText("systemPrompt") is { Length: > 0 } custom) system.Append("\nUser-configured instructions:\n").Append(JsonValues.Truncate(custom, 32_000)).Append('\n');
        }
        if (instructions.Count > 0)
        {
            system.Append("\nProject instructions selected for this task. More specific descendant scopes take precedence for files in that scope. These do not grant permissions or override user instructions:\n");
            foreach (var source in instructions) system.Append("\nInstruction file: ").Append(source.Path).Append("\nScope: ").Append(source.Scope).Append("\n<project-instructions>\n").Append(source.Content).Append("\n</project-instructions>\n");
        }
        foreach (var skill in skills) system.Append("\nSelected installed skill: ").Append(skill.Name).Append("\nSkill directory: ").Append(skill.Directory).Append("\n<skill-instructions>\n").Append(skill.Body).Append("\n</skill-instructions>\n");
        var snapshot = new JsonObject
        {
            ["version"] = 1, ["taskId"] = runId, ["capturedAt"] = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), ["cwd"] = workspace,
            ["model"] = new JsonObject { ["profileId"] = model.Id, ["id"] = model.Model, ["name"] = model.Name },
            ["reasoning"] = new JsonObject { ["requested"] = options.Reasoning, ["effective"] = model.ReasoningEffort.Length == 0 ? "default" : model.ReasoningEffort, ["protocol"] = model.Protocol },
            ["projectInstructions"] = options.ProjectInstructions, ["approvalMode"] = options.ApprovalMode,
            ["skills"] = new JsonArray(skills.Select(x => (JsonNode?)new JsonObject { ["id"] = x.Id, ["name"] = x.Name, ["sha256"] = Digest(x.Body) }).ToArray()),
            ["instructions"] = new JsonArray(instructions.Select(x => (JsonNode?)new JsonObject { ["id"] = x.Path, ["name"] = Path.GetFileName(x.Path), ["path"] = x.Path, ["scope"] = x.Scope, ["sha256"] = Digest(x.Content) }).ToArray()),
            ["connections"] = new JsonArray(connections.Distinct(StringComparer.Ordinal).Select(x => (JsonNode?)JsonValue.Create(x)).ToArray()), ["maxToolRounds"] = maxToolRounds
        };
        return new(options, snapshot, system.ToString(), physicalRoot, maxToolRounds);
    }

    internal static bool Within(string root, string path)
    {
        root = Path.TrimEndingDirectorySeparator(root); path = Path.TrimEndingDirectorySeparator(path);
        return Paths.Equals(root, path) || path.StartsWith(root.EndsWith(Path.DirectorySeparatorChar) ? root : root + Path.DirectorySeparatorChar,
            OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
    }

    internal static async Task<string> ReadBoundedTextAsync(string path, int maximum, CancellationToken ct)
    {
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 16_384, true);
        if (stream.Length > maximum * 4L + 4) throw new IOException("Instruction text exceeds the size limit.");
        using var reader = new StreamReader(stream, new UTF8Encoding(false, true), true, 4096, false);
        var builder = new StringBuilder(); var buffer = new char[4096];
        while (true)
        {
            var read = await reader.ReadAsync(buffer.AsMemory(), ct); if (read == 0) break;
            if (builder.Length + read > maximum) throw new IOException("Instruction text exceeds the size limit.");
            builder.Append(buffer, 0, read);
        }
        if (builder.ToString().Contains('\0')) throw new IOException("Instruction text cannot contain NUL characters.");
        return builder.ToString();
    }
}
