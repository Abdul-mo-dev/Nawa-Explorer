using System.Text.Json.Nodes;
using Nawa.Presentation.Infrastructure;
using Nawa.Presentation.Localization;

namespace Nawa.Presentation.Models;

public sealed class KnowledgeSourceItem(JsonObject data, UiText text, Action<KnowledgeSourceItem> selected) : ObservableObject
{
    private bool _selected;
    public JsonObject Data { get; } = data.Copy();
    public string Path => Data.Text("path");
    public string Name => System.IO.Path.GetFileName(Path);
    public string WorkspaceId => Data.Text("workspaceId");
    public string Status => Data.Text("status", "not-indexed");
    public string StatusLabel => KnowledgeLabels.Status(text, Status);
    public string Details => string.Join(" · ", new[] { StatusLabel, Data.Int("chunks") > 0 ? text.Format("knowledgePassages", Data.Int("chunks")) : "", Data.Text("backend") == "myagent" ? "MyAgent" : "", Data["metadata"].Bool("partial") ? text["knowledgePartialExtraction"] : "" }.Where(x => x.Length > 0));
    public string Error => Data.Text("error");
    public string Warnings => string.Join('\n', (Data["metadata"]?["warnings"]).Strings());
    public bool CanOpen => Data.Bool("canOpen", Status is not ("unavailable" or "detached"));
    public bool CanSelect => Status is not ("unavailable" or "detached" or "unsupported");
    public bool Selected { get => _selected; set { if (Set(ref _selected, value)) selected(this); } }
    public void NotifyLanguageChanged() { Raise(nameof(StatusLabel)); Raise(nameof(Details)); }
}
public sealed class KnowledgeHitItem(JsonObject data, UiText text) : ObservableObject
{
    private string _verification = "";
    private bool _canOpen = true;
    public JsonObject Data { get; } = data.Copy();
    public string Path => Data.Text("path");
    public string Name => System.IO.Path.GetFileName(Path);
    public string Text => Data.Text("text");
    public bool HasNeighbors => Data["neighbors"] is JsonArray { Count: > 0 };
    public string NeighborText => string.Join("\n\n", Data["neighbors"].Objects().Select(item => new KnowledgeHitItem(item, text).Citation + "\n" + item.Text("text")));
    public string Citation
    {
        get
        {
            var value = Data["citation"]; var pieces = new List<string>();
            if (value.Int("pageNumber") > 0) pieces.Add(text.Format("knowledgePage", value.Int("pageNumber")));
            if (value.Int("slideNumber") > 0) pieces.Add(text.Format("knowledgeSlide", value.Int("slideNumber")));
            if (value.Text("sheetName").Length > 0) pieces.Add(value.Text("sheetName"));
            if (value.Int("rowStart") > 0) pieces.Add(text.Format("knowledgeRows", value.Int("rowStart"), value.Int("rowEnd", value.Int("rowStart"))));
            if (value.Text("sectionPath").Length > 0) pieces.Add(value.Text("sectionPath"));
            if (value.Text("type") == "ocr") pieces.Add("OCR" + (value.Text("language").Length > 0 ? " · " + value.Text("language") : ""));
            if (pieces.Count == 0) pieces.Add(text.Format("knowledgePassage", Data.Int("chunkIndex") + 1));
            return string.Join(" · ", pieces);
        }
    }
    public string Warnings => string.Join('\n', Data["warnings"].Strings());
    public string Fingerprint => Data.Text("sourceHash");
    public string Verification { get => _verification; private set => Set(ref _verification, value); }
    public bool CanOpen { get => _canOpen; private set => Set(ref _canOpen, value); }
    public JsonObject Snapshot() => new() { ["workspaceId"] = Data.Text("workspaceId"), ["path"] = Path, ["sourceHash"] = Fingerprint, ["profile"] = Data["profile"]?.DeepClone(), ["indexRevision"] = Data["indexRevision"]?.DeepClone() };
    public void ApplyVerification(JsonObject value) { Verification = value.Bool("verified") ? text["knowledgeVerified"] : KnowledgeLabels.Status(text, value.Text("status")); CanOpen = value.Bool("canOpen", value.Text("status") is not ("detached" or "unavailable")); }
    public void NotifyLanguageChanged() { Raise(nameof(Citation)); Raise(nameof(NeighborText)); }
}
internal static class KnowledgeLabels
{
    public static string Status(UiText text, string status) => text[status switch { "indexed" => "knowledgeIndexed", "changed" => "knowledgeChanged", "failed" => "knowledgeFailed", "unavailable" => "knowledgeUnavailable", "detached" => "knowledgeDetached", "needs-refresh" => "knowledgeNeedsRefresh", "unsupported" => "knowledgeUnsupported", _ => "knowledgeNotIndexed" }];
}
