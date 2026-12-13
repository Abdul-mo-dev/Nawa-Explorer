using System.Collections.ObjectModel;
using System.Text.Json.Nodes;
using Nawa.Presentation.Infrastructure;
using Nawa.Presentation.Models;

namespace Nawa.Presentation.ViewModels;

public sealed class GeneralSettingsViewModel : SettingsSectionViewModel
{
    private string _language = "en", _theme = "system", _pattern = "arabesque", _model = "", _folder = "", _instructions = "";
    private int _font = 14, _rounds = 24;
    public GeneralSettingsViewModel(ShellViewModel shell) : base(shell, "general", "general")
    { BrowseFolder = Command(async () => { var folder = await Dialogs.PickFolderAsync(Text["defaultSaveFolder"], DefaultSaveFolder); if (folder is not null) DefaultSaveFolder = folder; }); }
    public string Language { get => _language; set => Draft(ref _language, value); }
    public string Theme { get => _theme; set => Draft(ref _theme, value); }
    public string Pattern { get => _pattern; set => Draft(ref _pattern, value is "arabesque" or "floral" or "lattice" or "none" ? value : "arabesque"); }
    public string DefaultModelId { get => _model; set => Draft(ref _model, value); }
    public string DefaultSaveFolder { get => _folder; set => Draft(ref _folder, value); }
    public string AgentInstructions { get => _instructions; set => Draft(ref _instructions, value); }
    public int FontSize { get => _font; set => Draft(ref _font, Math.Clamp(value, 10, 32)); }
    public int MaximumToolRounds { get => _rounds; set => Draft(ref _rounds, Math.Clamp(value, 1, 100)); }
    public ObservableCollection<ModelItem> ChatModels => Shell.ChatModels;
    public IReadOnlyList<string> Languages { get; } = ["en", "ja", "ar"];
    public IReadOnlyList<string> Themes { get; } = ["system", "light", "dark"];
    public AsyncCommand BrowseFolder { get; }
    public override Task LoadAsync() { ReloadSavedValues(); return Task.CompletedTask; }
    public void ReloadSavedValues() => LoadValues(() => { Language = Shell.Preferences.Text("language", "en"); Theme = Shell.Preferences.Text("theme", "system"); Pattern = Shell.Preferences.Text("pattern", "arabesque"); FontSize = Shell.Preferences.Int("fontSize", 14); DefaultSaveFolder = Shell.Preferences.Text("defaultSaveDirectory"); DefaultModelId = Shell.Preferences.Text("defaultModelId"); AgentInstructions = Shell.Preferences.Text("systemPrompt"); MaximumToolRounds = Shell.Preferences.Int("maxToolRounds", 24); });
    public override async Task SaveAsync()
    {
        if (DefaultSaveFolder.Length > 0 && !System.IO.Path.IsPathFullyQualified(DefaultSaveFolder)) throw new ArgumentException(Text["absolutePathRequired"]);
        await Shell.UpdatePreferencesAsync(new() { ["language"] = Language, ["theme"] = Theme, ["pattern"] = Pattern, ["fontSize"] = FontSize, ["defaultSaveDirectory"] = DefaultSaveFolder, ["defaultModelId"] = DefaultModelId, ["systemPrompt"] = AgentInstructions, ["maxToolRounds"] = MaximumToolRounds });
        HasUnsavedChanges = false;
    }
}

public sealed class MediaSettingsViewModel(ShellViewModel shell) : SettingsSectionViewModel(shell, "media", "media")
{
    private string _model = "";
    public string ModelId { get => _model; set => Draft(ref _model, value); }
    public ObservableCollection<ModelItem> Models => Shell.ImageModels;
    public override Task LoadAsync() { ReloadSavedValues(); return Task.CompletedTask; }
    public void ReloadSavedValues() => LoadValues(() => ModelId = Shell.Preferences.Text("imageModelId"));
    public override async Task SaveAsync() { await Shell.UpdatePreferencesAsync(new() { ["imageModelId"] = ModelId }); HasUnsavedChanges = false; Shell.Media.InitializeDefaultModel(); }
}

public sealed class KnowledgeSettingsViewModel : SettingsSectionViewModel
{
    private string _model = "", _backend = "native", _url = "http://127.0.0.1:5187", _ocr = "auto", _key = "", _status = "";
    private int _size = 1600, _overlap = 200, _limit = 8, _timeout = 60;
    private bool _remote, _clearKey, _hasKey;
    private JsonObject savedConfiguration = new();
    public KnowledgeSettingsViewModel(ShellViewModel shell) : base(shell, "knowledge", "knowledge")
    {
        TestConnection = Command(async () => { if (HasUnsavedChanges) await SaveAsync(); var result = await CallAsync("knowledge.test"); ConnectionStatus = result.Text("backend") == "myagent" ? Text.Format("knowledgeMyAgentConnected", result.Int("sharedRoots")) : Text["knowledgeNativeReady"]; });
    }
    public string ModelId { get => _model; set => Draft(ref _model, value); }
    public string Backend { get => _backend; set { if (value is "native" or "myagent" && Draft(ref _backend, value)) { Raise(nameof(IsMyAgent)); Raise(nameof(IsNative)); } } }
    public bool IsMyAgent => Backend == "myagent";
    public bool IsNative => !IsMyAgent;
    public string ServerUrl { get => _url; set => Draft(ref _url, value); }
    public string OcrLanguage { get => _ocr; set => Draft(ref _ocr, value); }
    public string ApiKey { get => _key; set => Draft(ref _key, value); }
    public bool ClearKey { get => _clearKey; set => Draft(ref _clearKey, value); }
    public bool AllowRemote { get => _remote; set => Draft(ref _remote, value); }
    public bool HasKey { get => _hasKey; private set { if (Set(ref _hasKey, value)) Raise(nameof(KeyStatus)); } }
    public string KeyStatus => Text[HasKey ? "knowledgeKeySaved" : "knowledgeNoKey"];
    public int TimeoutSeconds { get => _timeout; set => Draft(ref _timeout, value); }
    public int ChunkSize { get => _size; set => Draft(ref _size, value); }
    public int ChunkOverlap { get => _overlap; set => Draft(ref _overlap, value); }
    public int RetrievalLimit { get => _limit; set => Draft(ref _limit, value); }
    public string ConnectionStatus { get => _status; private set => Set(ref _status, value); }
    public ObservableCollection<ModelItem> Models => Shell.EmbeddingModels;
    public AsyncCommand TestConnection { get; }
    public override async Task LoadAsync() { savedConfiguration = (await CallAsync("knowledge.settings")).Copy(); ReloadSavedValues(); }
    public void ReloadSavedValues() => LoadValues(() =>
    {
        ModelId = Shell.Preferences.Text("embeddingModelId"); ChunkSize = Shell.Preferences.Int("chunkSize", 1600); ChunkOverlap = Shell.Preferences.Int("chunkOverlap", 200); RetrievalLimit = Shell.Preferences.Int("retrievalLimit", 8);
        Backend = savedConfiguration.Text("backend", "native"); ServerUrl = savedConfiguration.Text("serverUrl", "http://127.0.0.1:5187"); AllowRemote = savedConfiguration.Bool("allowRemote"); OcrLanguage = savedConfiguration.Text("ocrLanguage", "auto"); TimeoutSeconds = savedConfiguration.Int("timeoutMs", 60000) / 1000; HasKey = savedConfiguration.Bool("hasKey"); ApiKey = ""; ClearKey = false;
    });
    public override async Task SaveAsync()
    {
        if (ChunkSize < 200 || ChunkSize > 16000 || ChunkOverlap < 0 || ChunkOverlap >= ChunkSize || RetrievalLimit < 1 || RetrievalLimit > 50) throw new ArgumentException(Text["invalidChunkSettings"]);
        if (TimeoutSeconds is < 5 or > 300) throw new ArgumentException(Text["knowledgeInvalidTimeout"]);
        var config = new JsonObject { ["backend"] = Backend, ["serverUrl"] = ServerUrl, ["allowRemote"] = AllowRemote, ["timeoutMs"] = TimeoutSeconds * 1000, ["ocrLanguage"] = OcrLanguage, ["apiKey"] = ApiKey, ["clearKey"] = ClearKey };
        savedConfiguration = (await CallAsync("knowledge.configure", config)).Copy();
        await Shell.UpdatePreferencesAsync(new() { ["embeddingModelId"] = ModelId, ["chunkSize"] = ChunkSize, ["chunkOverlap"] = ChunkOverlap, ["retrievalLimit"] = RetrievalLimit });
        ReloadSavedValues(); ConnectionStatus = "";
    }
}

public sealed class AboutSettingsViewModel : SettingsSectionViewModel
{
    private string _diagnostics = "", _dataPath = "", _migrationPath = "", _preview = "", _result = "";
    private bool _canImport;
    public AboutSettingsViewModel(ShellViewModel shell) : base(shell, "about", "about")
    {
        CopyDiagnostics = Command(() => Dialogs.CopyTextAsync(Diagnostics));
        RevealData = Command(() => Dialogs.RevealAsync(_dataPath), () => _dataPath.Length > 0);
        BrowseProfile = Command(async () => { var path = await Dialogs.PickFolderAsync(Text["legacyProfilePath"]); if (path is not null) MigrationPath = path; });
        PreviewImport = Command(async () => { var value = await CallAsync("migration.preview", new() { ["path"] = MigrationPath }); ImportPreview = string.Join('\n', value?["databases"].Objects().Select(database => database.Text("path") + " — " + database.Int("conversations") + " " + Text["conversationsCount"]) ?? []) + "\n" + Text[value.Bool("settings") ? "settingsAvailable" : "settingsUnavailable"] + "\n" + value.Text("notice"); _canImport = true; Import?.Refresh(); }, () => MigrationPath.Trim().Length > 0);
        Import = Command(async () => { if (await Dialogs.ConfirmAsync(Text["migrationTitle"], Text["migrationConfirm"])) { var result = await CallAsync("migration.import", new() { ["path"] = MigrationPath }); ImportResult = result.Text("notice") + "\n" + Text.Format("migrationResult", result.Int("imported"), result.Int("skipped")); await Shell.RefreshPreferencesAsync(); } }, () => _canImport);
    }
    public string Diagnostics { get => _diagnostics; private set => Set(ref _diagnostics, value); }
    public string MigrationPath { get => _migrationPath; set { if (Set(ref _migrationPath, value)) { _canImport = false; ImportPreview = ""; PreviewImport.Refresh(); Import.Refresh(); } } }
    public string ImportPreview { get => _preview; private set => Set(ref _preview, value); }
    public string ImportResult { get => _result; private set => Set(ref _result, value); }
    public AsyncCommand CopyDiagnostics { get; }
    public AsyncCommand RevealData { get; }
    public AsyncCommand BrowseProfile { get; }
    public AsyncCommand PreviewImport { get; }
    public AsyncCommand Import { get; }
    public override async Task LoadAsync() { var info = await CallAsync("system.info"); Diagnostics = info.Pretty(); _dataPath = info.Text("dataDirectory"); RevealData.Refresh(); }
    public override Task SaveAsync() => Task.CompletedTask;
}
