using System.Text;
using System.Text.Json.Nodes;
using Nawa.Presentation.Infrastructure;
using Nawa.Presentation.Localization;

namespace Nawa.Presentation.Models;

public sealed class AgentSkillChoice : ObservableObject
{
    private readonly Func<AgentSkillChoice, bool, bool> choose;
    private readonly UiText text;
    private bool selected;
    public AgentSkillChoice(string id, string name, string description, bool available, bool selected, UiText text, Func<AgentSkillChoice, bool, bool> choose)
    { Id = id; Name = name; Description = description; Available = available; this.selected = selected; this.text = text; this.choose = choose; }
    public string Id { get; }
    public string Name { get; }
    public string Description { get; }
    public bool Available { get; }
    public bool CanChoose => Available || Selected;
    public string AvailabilityLabel => Available ? "" : text["agentSkillUnavailable"];
    public bool Selected
    {
        get => selected;
        set
        {
            if (selected == value) return;
            if (value && !Available || !choose(this, value)) { Raise(); return; }
            if (Set(ref selected, value)) Raise(nameof(CanChoose));
        }
    }
    public void RefreshLabels() => RaiseAll();
}

public sealed class AgentArtifactItem : ObservableObject
{
    private readonly UiText text;
    private JsonObject record;
    private bool checking;
    public AgentArtifactItem(JsonObject record, UiText text) { this.record = record.Copy(); this.text = text; }
    public string Id => record.Text("id");
    public string RunId => record.Text("runId");
    public string Name => record.Text("name", System.IO.Path.GetFileName(Path));
    public string Path => record.Text("path");
    public bool CanOpen => record.Bool("canOpen");
    public string VerificationStatus => record.Text("verificationStatus", "not-checked");
    public string Availability => record.Text("availability");
    public bool IsChecking { get => checking; set { if (Set(ref checking, value)) Raise(nameof(StatusLabel)); } }
    public string StatusLabel => IsChecking ? text["agentOutputChecking"] : text[Availability switch
    {
        "missing" => "agentOutputMissing", "unavailable" => "agentOutputUnavailable",
        "changed" when VerificationStatus != "stale" => "agentOutputChanged", _ => StatusKey(VerificationStatus)
    }];
    public string DetailLabel => text[record.Text("operation") switch { "created" => "agentOutputCreated", "modified" => "agentOutputModified", _ => "agentOutputRegistered" }] + " · " + JsonValues.Bytes(record.Long("currentSize", record.Long("size")));
    public string Evidence
    {
        get
        {
            var checks = record["checks"].Objects().ToArray();
            if (checks.Length == 0) return text["agentOutputNoEvidence"];
            var output = new StringBuilder();
            foreach (var check in checks)
            {
                var key = check.Text("kind") switch { "readable" => "agentCheckReadable", "openxml-package" => "agentCheckOpenXml", "document-readability" => "agentCheckDocument", "image-decoding" => "agentCheckImage", "text-encoding" => "agentCheckEncoding", "json-syntax" => "agentCheckJson", "xml-syntax" => "agentCheckXml", "content-review" => "agentCheckContent", _ => "agentCheckFormat" };
                output.Append(text[key]).Append(": ").AppendLine(text[StatusKey(check.Text("status"))]);
                if (check.Text("fingerprint").Length > 0) output.Append("SHA-256: ").AppendLine(check.Text("fingerprint"));
                if (check.Text("status") == "failed") foreach (var detail in check["details"].Strings()) output.AppendLine(detail);
                output.AppendLine();
            }
            output.Append(text["agentOutputHint"]); return output.ToString();
        }
    }
    public void Update(JsonObject value) { record = value.Copy(); RaiseAll(); }
    public void RefreshLabels() => RaiseAll();
    private static string StatusKey(string value) => value switch { "passed" => "agentOutputPassed", "failed" => "agentOutputFailed", "stale" => "agentOutputStale", "partially-checked" => "agentOutputPartial", _ => "agentOutputNotChecked" };
}
