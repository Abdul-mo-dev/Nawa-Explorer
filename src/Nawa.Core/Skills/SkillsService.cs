using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Nawa.Core.Contracts;
using Nawa.Core.Agents;
using Nawa.Core.Storage;

namespace Nawa.Core.Skills;

public sealed class SkillsService(NawaEnvironment environment) : INawaModule
{
    private readonly AtomicJsonStore store = new(Path.Combine(environment.DataDirectory, "skills.json"), () => new() { ["skills"] = new JsonArray(), ["deleted"] = new JsonArray() });
    public bool CanHandle(string method) => method.StartsWith("skills.", StringComparison.Ordinal);
    public async Task<JsonNode?> InvokeAsync(string method, JsonObject args, CancellationToken ct = default)
    {
        if (method == "skills.list") return (await store.ReadAsync(ct))["skills"]!.DeepClone();
        if (method == "skills.install")
        {
            var source = Path.GetFullPath(args.Required("path"));
            if (Directory.Exists(source)) source = Path.Combine(source, "SKILL.md");
            if (!File.Exists(source)) throw new FileNotFoundException("Choose a SKILL.md file or a skill folder.");
            if (new FileInfo(source).Length > 128 * 1024) throw new IOException("Skill instructions exceed 128 KB.");
            var content = await File.ReadAllTextAsync(source, ct); var id = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(source))).ToLowerInvariant()[..24];
            var skill = new JsonObject { ["id"] = id, ["name"] = args.Text("name") ?? new DirectoryInfo(Path.GetDirectoryName(source)!).Name, ["path"] = source, ["enabled"] = true, ["description"] = content.Split('\n').FirstOrDefault(x => x.TrimStart().StartsWith("description:", StringComparison.Ordinal))?.Trim()[12..].Trim() ?? "" };
            await store.UpdateAsync(state => { var list = state["skills"]!.AsArray(); var old = list.OfType<JsonObject>().FirstOrDefault(x => x.Text("id") == id); if (old is not null) list.Remove(old); list.Add(skill.DeepClone()); return state; }, ct); return skill;
        }
        if (method is "skills.remove" or "skills.enable")
        {
            var id = args.Required("id"); JsonObject? receipt = null;
            await store.UpdateAsync(state =>
            {
                var list = state["skills"]!.AsArray(); var skill = list.OfType<JsonObject>().FirstOrDefault(x => x.Text("id") == id) ?? throw new KeyNotFoundException("Skill not found.");
                if (method == "skills.remove")
                {
                    receipt = new JsonObject { ["receipt"] = Guid.NewGuid().ToString("N"), ["skill"] = skill.DeepClone(), ["deletedAt"] = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), ["expiresAt"] = DateTimeOffset.UtcNow.AddDays(30).ToUnixTimeMilliseconds() };
                    (state["deleted"] ??= new JsonArray()).AsArray().Add(receipt.DeepClone()); list.Remove(skill);
                }
                else skill["enabled"] = args.Flag("enabled"); return state;
            }, ct);
            return receipt ?? new JsonObject { ["id"] = id, ["enabled"] = args.Flag("enabled") };
        }
        if (method == "skills.deleted") return (await store.ReadAsync(ct))["deleted"]?.DeepClone() ?? new JsonArray();
        if (method == "skills.restore")
        {
            JsonObject? restored = null;
            await store.UpdateAsync(state =>
            {
                var deleted = (state["deleted"] ??= new JsonArray()).AsArray(); var receipt = deleted.OfType<JsonObject>().FirstOrDefault(x => x.Text("receipt") == args.Required("receipt")) ?? throw new KeyNotFoundException("Skill restore receipt not found.");
                restored = (JsonObject)receipt["skill"]!.DeepClone();
                if (!state["skills"]!.AsArray().OfType<JsonObject>().Any(x => x.Text("id") == restored.Text("id"))) state["skills"]!.AsArray().Add(restored.DeepClone()); deleted.Remove(receipt); return state;
            }, ct); return restored;
        }
        if (method == "skills.resolve")
        {
            var ids = (args["ids"] as JsonArray ?? []).Select(x => x!.GetValue<string>()).ToArray();
            if (ids.Length > 4 || ids.Distinct(StringComparer.Ordinal).Count() != ids.Length) throw new ArgumentException("Attach at most four distinct skills.");
            var available = (await store.ReadAsync(ct))["skills"]!.AsArray().OfType<JsonObject>().ToArray();
            var result = new JsonArray(); var total = 0;
            foreach (var id in ids)
            {
                var skill = available.FirstOrDefault(x => x.Text("id") == id && x.Flag("enabled")) ?? throw new KeyNotFoundException("An attached skill is disabled or no longer available.");
                var path = skill.Required("path");
                var body = await AgentTaskContext.ReadBoundedTextAsync(path, 32_000, ct); total += body.Length;
                if (total > 64_000) throw new IOException("Attached skill instructions exceed the request limit.");
                result.Add(new JsonObject { ["id"] = id, ["name"] = skill["name"]!.DeepClone(), ["description"] = skill["description"]?.DeepClone(), ["directory"] = Path.GetDirectoryName(path), ["body"] = body,
                    ["sha256"] = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(body))).ToLowerInvariant() });
            }
            return result;
        }
        if (method == "skills.instructions")
        {
            var text = new StringBuilder(); var active = new JsonArray();
            foreach (var skill in (await store.ReadAsync(ct))["skills"]!.AsArray().OfType<JsonObject>().Where(x => x.Flag("enabled")))
            {
                var path = skill.Required("path"); if (!File.Exists(path)) continue;
                var body = await File.ReadAllTextAsync(path, ct); if (body.Length > 131072) throw new IOException("Installed skill grew beyond the instruction size limit.");
                if (text.Length + body.Length > 262144) throw new IOException("Enabled skills exceed the combined instruction size limit. Disable unused skills in Settings.");
                text.AppendLine($"\n## Installed skill: {skill.Text("name")}\nSkill directory: {Path.GetDirectoryName(path)}\n{body}"); active.Add(skill.DeepClone());
            }
            return new JsonObject { ["instructions"] = text.ToString(), ["skills"] = active };
        }
        throw new NotSupportedException(method);
    }
}
