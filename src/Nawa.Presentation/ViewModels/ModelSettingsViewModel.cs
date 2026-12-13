using System.Collections.ObjectModel;
using System.Text.Json.Nodes;
using Nawa.Presentation.Infrastructure;
using Nawa.Presentation.Models;
using Nawa.Presentation.Services;

namespace Nawa.Presentation.ViewModels;

public sealed class ModelSettingsViewModel : SettingsSectionViewModel
{
    private string _id = "", _name = "", _model = "", _protocol = "openai", _url = "", _key = "", _embedding = "", _embeddingRevision = "", _reasoning = "", _executable = "", _arguments = "", _status = "";
    private bool _editing, _enabled = true, _chat = true, _tools = true, _vision, _embeddings, _images, _omitTemperature, _hasKey, _geminiInteractions;
    private int _maxOutput = 4096, _context = 32768, _thinking;
    private double _temperature = .7;
    private JsonObject? _saved;
    public ModelSettingsViewModel(ShellViewModel shell) : base(shell, "models", "models")
    {
        LocalManager = new(shell);
        Shell.Models.CollectionChanged += (_, _) => Raise(nameof(Models));
        LocalManager.Profiles.CollectionChanged += (_, _) => Raise(nameof(Models));
        LocalManager.DirtyChanged += NotifyUnsavedChanges;
        AddModel = Command(async () => { if (await ResolveFormAsync()) SetForm(null); });
        EditModel = Command(async (value, _) => { if (value is ModelItem item && await ResolveFormAsync()) SetForm(item.Data); });
        SaveModel = Command(SaveAsync, () => IsEditing && Name.Trim().Length > 0 && Model.Trim().Length > 0 && BaseUrl.Trim().Length > 0);
        CancelEdit = Command(DiscardAsync);
        TestModel = Command(async (value, _) => { if (value is ModelItem item) { var result = await CallAsync("models.test", new() { ["id"] = item.Id }); Status = result.Bool("ok") ? Text["connectionSuccess"] : result.Text("error", Text["failed"]); } });
        DeleteModel = Command(async (value, _) => { if (value is ModelItem item && await Dialogs.ConfirmAsync(Text["models"], Text["deleteModelConfirm"])) { await CallAsync("models.delete", new() { ["id"] = item.Id }); if (EditingId == item.Id) await DiscardAsync(); await Shell.RefreshModelsAsync(); } });
        StartLocal = Command(async (value, _) => { if (value is ModelItem item) { var result = await CallAsync("models.start", new() { ["id"] = item.Id }); Status = result.Text("status", Text["started"]); } });
        StopLocal = Command(async (value, _) => { if (value is ModelItem item) { await CallAsync("models.stop", new() { ["id"] = item.Id }); Status = Text["stopped"]; } });
        ViewLogs = Command(async (value, _) => { if (value is ModelItem item) { var result = await CallAsync("models.logs", new() { ["id"] = item.Id }); Status = result is JsonValue ? result.ToString() : result.Text("logs", result.Pretty()); } });
        BrowseExecutable = Command(async () => { var files = await Dialogs.OpenFilesAsync(new(Text["executable"])); if (files.Count > 0) LocalExecutable = files[0]; });
    }
    public IEnumerable<ModelItem> Models => Shell.Models.Where(x => LocalManager.Profiles.All(local => local.Id != x.Id));
    public LocalModelsViewModel LocalManager { get; }
    protected override bool AdditionalUnsavedChanges => LocalManager?.HasUnsavedChanges ?? false;
    public IReadOnlyList<string> Protocols { get; } = ["openai", "responses", "anthropic", "gemini"];
    public IReadOnlyList<string> ReasoningOptions { get; } = ["", "none", "minimal", "low", "medium", "high", "xhigh"];
    public bool IsEditing { get => _editing; private set { if (Set(ref _editing, value)) SaveModel.Refresh(); } }
    public string EditingId { get => _id; private set => Set(ref _id, value); }
    public string Name { get => _name; set { if (Draft(ref _name, value)) SaveModel.Refresh(); } }
    public string Model { get => _model; set { if (Draft(ref _model, value)) SaveModel.Refresh(); } }
    public string Protocol { get => _protocol; set { if (Draft(ref _protocol, value)) Raise(nameof(IsGemini)); } }
    public bool IsGemini => Protocol == "gemini";
    public bool CopilotGeminiInteractionsConfirmed { get => _geminiInteractions; set => Draft(ref _geminiInteractions, value); }
    public string BaseUrl { get => _url; set { if (Draft(ref _url, value)) SaveModel.Refresh(); } }
    public string ApiKey { get => _key; set => Draft(ref _key, value); }
    public bool HasApiKey { get => _hasKey; private set => Set(ref _hasKey, value); }
    public bool Enabled { get => _enabled; set => Draft(ref _enabled, value); }
    public bool CanChat { get => _chat; set => Draft(ref _chat, value); }
    public bool CanUseTools { get => _tools; set => Draft(ref _tools, value); }
    public bool CanSeeImages { get => _vision; set => Draft(ref _vision, value); }
    public bool CanEmbed { get => _embeddings; set => Draft(ref _embeddings, value); }
    public bool CanGenerateImages { get => _images; set => Draft(ref _images, value); }
    public double Temperature { get => _temperature; set => Draft(ref _temperature, value); }
    public bool OmitTemperature { get => _omitTemperature; set => Draft(ref _omitTemperature, value); }
    public int MaximumOutputTokens { get => _maxOutput; set => Draft(ref _maxOutput, value); }
    public int ContextWindow { get => _context; set => Draft(ref _context, value); }
    public string ReasoningEffort { get => _reasoning; set => Draft(ref _reasoning, value); }
    public int ThinkingBudgetTokens { get => _thinking; set => Draft(ref _thinking, value); }
    public string EmbeddingModel { get => _embedding; set => Draft(ref _embedding, value); }
    public string EmbeddingRevision { get => _embeddingRevision; set => Draft(ref _embeddingRevision, value); }
    public string LocalExecutable { get => _executable; set => Draft(ref _executable, value); }
    public string LocalArguments { get => _arguments; set => Draft(ref _arguments, value); }
    public string Status { get => _status; private set => Set(ref _status, value); }
    public AsyncCommand AddModel { get; }
    public AsyncCommand EditModel { get; }
    public AsyncCommand SaveModel { get; }
    public AsyncCommand CancelEdit { get; }
    public AsyncCommand TestModel { get; }
    public AsyncCommand DeleteModel { get; }
    public AsyncCommand StartLocal { get; }
    public AsyncCommand StopLocal { get; }
    public AsyncCommand ViewLogs { get; }
    public AsyncCommand BrowseExecutable { get; }

    public override async Task LoadAsync() { await Shell.RefreshModelsAsync(); await LocalManager.LoadAsync(); }
    private void SetForm(JsonObject? item)
    {
        _saved = item?.Copy();
        LoadValues(() =>
        {
            EditingId = item.Text("id"); Name = item.Text("name"); Model = item.Text("model"); Protocol = item.Text("protocol", "openai"); CopilotGeminiInteractionsConfirmed = item.Bool("copilotGeminiInteractionsConfirmed"); BaseUrl = item.Text("baseUrl"); ApiKey = ""; HasApiKey = item.Bool("hasApiKey"); Enabled = item.Bool("enabled", true);
            var caps = item?["capabilities"].Strings() ?? ["chat", "tools"]; CanChat = caps.Contains("chat"); CanUseTools = caps.Contains("tools"); CanSeeImages = caps.Contains("vision"); CanEmbed = caps.Contains("embedding"); CanGenerateImages = caps.Contains("images");
            Temperature = item.Number("temperature", .7); MaximumOutputTokens = item.Int("maxOutputTokens", 4096); ContextWindow = item.Int("contextWindow", 32768); OmitTemperature = item.Bool("omitTemperature"); ReasoningEffort = item.Text("reasoningEffort"); ThinkingBudgetTokens = item.Int("thinkingBudgetTokens"); EmbeddingModel = item.Text("embeddingModel"); EmbeddingRevision = item.Text("embeddingRevision"); LocalExecutable = item.Text("localExecutable"); LocalArguments = string.Join('\n', item?["localArguments"].Strings() ?? []);
            IsEditing = true;
        });
    }
    private async Task<bool> ResolveFormAsync()
    {
        if (!HasUnsavedChanges) return true;
        switch (await Dialogs.ConfirmSaveAsync(Text["models"], Text["unsavedSettingsHint"]))
        {
            case SaveChangesDecision.Save: await SaveAsync(); return true;
            case SaveChangesDecision.Discard: await DiscardAsync(); return true;
            default: return false;
        }
    }
    public override async Task SaveAsync()
    {
        if (LocalManager.HasUnsavedChanges) await LocalManager.SaveAsync();
        if (!IsEditing) return;
        if (Name.Trim().Length == 0 || Model.Trim().Length == 0 || !Uri.TryCreate(BaseUrl, UriKind.Absolute, out var uri) || uri.Scheme is not ("https" or "http")) throw new ArgumentException(Text["invalidModelSettings"]);
        var caps = new List<string>(); if (CanChat) caps.Add("chat"); if (CanUseTools) caps.Add("tools"); if (CanSeeImages) caps.Add("vision"); if (CanEmbed) caps.Add("embedding"); if (CanGenerateImages) caps.Add("images");
        if (caps.Count == 0) throw new ArgumentException(Text["chooseCapability"]);
        var value = new JsonObject
        {
            ["id"] = EditingId, ["name"] = Name.Trim(), ["model"] = Model.Trim(), ["protocol"] = Protocol, ["baseUrl"] = BaseUrl.Trim(), ["enabled"] = Enabled, ["capabilities"] = caps.ToJsonArray(),
            ["temperature"] = Temperature, ["omitTemperature"] = OmitTemperature, ["maxOutputTokens"] = MaximumOutputTokens, ["contextWindow"] = ContextWindow, ["reasoningEffort"] = ReasoningEffort, ["thinkingBudgetTokens"] = ThinkingBudgetTokens,
            ["copilotGeminiInteractionsConfirmed"] = CopilotGeminiInteractionsConfirmed,
            ["embeddingModel"] = EmbeddingModel, ["embeddingRevision"] = EmbeddingRevision, ["localExecutable"] = LocalExecutable, ["localArguments"] = LocalArguments.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToJsonArray()
        };
        if (ApiKey.Length > 0) value["apiKey"] = ApiKey;
        var saved = await CallAsync("models.save", value); await Shell.RefreshModelsAsync();
        HasUnsavedChanges = false; IsEditing = false; ApiKey = ""; HasUnsavedChanges = false; _saved = saved.Copy(); Status = Text["saved"];
    }
    public override async Task DiscardAsync() { await LocalManager.DiscardAsync(); ApiKey = ""; HasUnsavedChanges = false; IsEditing = false; }
}
