using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Nawa.Core.Contracts;

namespace Nawa.Core.Guide;

public sealed class GuideService(NawaEnvironment environment) : INawaModule
{
    private static readonly string[] TopicOrder = ["getting-started", "home-screen", "tabs-and-windows", "shortcuts", "install", "troubleshooting", "workspace-chat", "general-agent", "ai-panel", "conversation-history", "file-ops", "knowledge-analytics", "docs", "sheets", "slides", "pdf", "markdown", "html", "ai-models", "local-models", "connections", "mcp", "settings-integrations", "fonts", "browser-access", "cli"];
    private IEnumerable<string> Directories() => new[] { Path.Combine(environment.AssetsDirectory,"Guide"),Path.Combine(environment.ApplicationDirectory,"Content","Guide") }.Distinct();
    public bool CanHandle(string method) => method.StartsWith("guide.", StringComparison.Ordinal);
    private string Locate(string topic, string language)
    {
        if (!Regex.IsMatch(topic, "^[a-z][a-z-]{1,60}$", RegexOptions.CultureInvariant) || language is not ("en" or "ja" or "ar")) throw new ArgumentException("Unknown guide topic or language.");
        var name = $"{topic}.{language}.md";
        foreach (var directory in Directories())
        { var path = Path.Combine(directory, name); if (File.Exists(path)) return path; }
        throw new FileNotFoundException("This guide translation is missing.", name);
    }
    public async Task<JsonNode?> InvokeAsync(string method, JsonObject args, CancellationToken ct = default)
    {
        var language = args.Text("language") ?? "en";
        if (method == "guide.topics")
        {
            if (language is not ("en" or "ja" or "ar")) throw new ArgumentException("Unsupported guide language.");
            var result = new JsonArray();
            var suffix = "." + language + ".md";
            var available = Directories().Where(Directory.Exists).SelectMany(directory => Directory.EnumerateFiles(directory,"*" + suffix)).Select(path => Path.GetFileName(path)[..^suffix.Length]).Where(topic => Regex.IsMatch(topic,"^[a-z][a-z-]{1,60}$",RegexOptions.CultureInvariant)).Distinct().ToArray();
            foreach (var topic in TopicOrder.Where(available.Contains).Concat(available.Except(TopicOrder).Order(StringComparer.Ordinal)))
            {
                var content = await File.ReadAllTextAsync(Locate(topic, language), ct);
                var lines = content.Split('\n'); var title = lines.FirstOrDefault(x => x.StartsWith("# ", StringComparison.Ordinal))?[2..].Trim() ?? topic;
                result.Add(new JsonObject { ["id"] = topic, ["title"] = title, ["category"] = Category(topic), ["summary"] = string.Join(' ', lines.Where(x => x.Length > 0 && !x.StartsWith('#')).Take(2)), ["searchText"] = content });
            }
            return result;
        }
        if (method == "guide.get")
        {
            var topic = args.Required("topic"); var content = await File.ReadAllTextAsync(Locate(topic, language), ct);
            return new JsonObject { ["id"] = topic, ["title"] = content.Split('\n').FirstOrDefault(x => x.StartsWith("# ", StringComparison.Ordinal))?[2..].Trim() ?? topic, ["markdown"] = content, ["language"] = language };
        }
        throw new NotSupportedException(method);
    }
    private static string Category(string topic) => topic switch
    {
        "getting-started" or "home-screen" or "tabs-and-windows" or "shortcuts" or "install" or "troubleshooting" => "start",
        "workspace-chat" or "general-agent" or "ai-panel" or "conversation-history" => "chat",
        "file-ops" or "knowledge-analytics" => "files",
        "docs" or "sheets" or "slides" or "pdf" or "markdown" or "html" => "apps",
        "browser-access" or "cli" => "advanced", _ => "configure"
    };
}
