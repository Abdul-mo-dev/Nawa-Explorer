using System.Collections.ObjectModel;
using System.Text.Json.Nodes;
using Nawa.Presentation.Infrastructure;
using Nawa.Presentation.Services;

namespace Nawa.Presentation.ViewModels;

public sealed record McpServerItem(string Id, string Name, string Transport, string Command, string Url, bool Enabled, bool HasSecretEnvironment, JsonObject Data)
{
    public static McpServerItem From(JsonObject value) => new(value.Text("id"), value.Text("name"), value.Text("transport"), value.Text("command"), value.Text("url"), value.Bool("enabled", true), value["environmentKeys"].Array().Count > 0, value.Copy());
}
public sealed record SkillItem(string Id, string Name, string Description, string Path, bool Enabled)
{
    public static SkillItem From(JsonNode? value) => new(value.Text("id"), value.Text("name"), value.Text("description"), value.Text("path"), value.Bool("enabled"));
}

public sealed class IntegrationsSettingsViewModel : SettingsSectionViewModel
{
    private string _id = "", _name = "", _transport = "stdio", _command = "", _arguments = "", _url = "", _token = "", _environment = "", _skillPath = "", _status = "";
    private bool _editing, _enabled = true, _clearEnvironment, _environmentChanged;
    public IntegrationsSettingsViewModel(ShellViewModel shell) : base(shell, "integrations", "integrations")
    {
        AddServer = Command(async () => { if (await ResolveDraftAsync()) SetForm(null); });
        EditServer = Command(async (value, _) => { if (value is McpServerItem server && await ResolveDraftAsync()) SetForm(server.Data); });
        SaveServer = Command(SaveAsync, () => IsEditing && Name.Trim().Length > 0);
        CancelEdit = Command(DiscardAsync);
        TestServer = Command(async (value, _) =>
        {
            if (value is not McpServerItem server) return;
            var result = await CallAsync("mcp.test", new() { ["id"] = server.Id });
            Status = result.Bool("ok") ? Text["connectionSuccess"] + "\n" + string.Join('\n', result?["tools"].Objects().Select(tool => tool.Text("name") + " — " + tool.Text("description")) ?? []) : result.Text("error", Text["failed"]);
        });
        DeleteServer = Command(async (value, _) => { if (value is McpServerItem server && await Dialogs.ConfirmAsync(Text["integrations"], Text["deleteServerConfirm"])) { await CallAsync("mcp.delete", new() { ["id"] = server.Id }); await LoadAsync(); } });
        BrowseSkill = Command(async () => { var path = await Dialogs.PickFolderAsync(Text["skillPath"]); if (path is not null) SkillPath = path; });
        AddSkill = Command(async () => { await CallAsync("skills.install", new() { ["path"] = SkillPath }); SkillPath = ""; await LoadAsync(); }, () => SkillPath.Trim().Length > 0);
        ToggleSkill = Command(async (value, _) => { if (value is SkillItem skill) { await CallAsync("skills.enable", new() { ["id"] = skill.Id, ["enabled"] = !skill.Enabled }); await LoadAsync(); } });
        RemoveSkill = Command(async (value, _) => { if (value is SkillItem skill && await Dialogs.ConfirmAsync(Text["skills"], Text["deleteSkillConfirm"])) { await CallAsync("skills.remove", new() { ["id"] = skill.Id }); await LoadAsync(); } });
    }
    public ObservableCollection<McpServerItem> Servers { get; } = [];
    public ObservableCollection<SkillItem> Skills { get; } = [];
    public IReadOnlyList<string> Transports { get; } = ["stdio", "http"];
    public bool IsEditing { get => _editing; private set { if (Set(ref _editing, value)) SaveServer.Refresh(); } }
    public string EditingId { get => _id; private set => Set(ref _id, value); }
    public string Name { get => _name; set { if (Draft(ref _name, value)) SaveServer.Refresh(); } }
    public string Transport { get => _transport; set => Draft(ref _transport, value); }
    public string CommandLine { get => _command; set => Draft(ref _command, value); }
    public string Arguments { get => _arguments; set => Draft(ref _arguments, value); }
    public string Url { get => _url; set => Draft(ref _url, value); }
    public string BearerToken { get => _token; set => Draft(ref _token, value); }
    public string EnvironmentVariables { get => _environment; set { if (Draft(ref _environment, value)) _environmentChanged = true; } }
    public bool ClearEnvironment { get => _clearEnvironment; set => Draft(ref _clearEnvironment, value); }
    public bool Enabled { get => _enabled; set => Draft(ref _enabled, value); }
    public string SkillPath { get => _skillPath; set { if (Set(ref _skillPath, value)) AddSkill.Refresh(); } }
    public string Status { get => _status; private set => Set(ref _status, value); }
    public AsyncCommand AddServer { get; }
    public AsyncCommand EditServer { get; }
    public AsyncCommand SaveServer { get; }
    public AsyncCommand CancelEdit { get; }
    public AsyncCommand TestServer { get; }
    public AsyncCommand DeleteServer { get; }
    public AsyncCommand BrowseSkill { get; }
    public AsyncCommand AddSkill { get; }
    public AsyncCommand ToggleSkill { get; }
    public AsyncCommand RemoveSkill { get; }
    public override async Task LoadAsync()
    {
        Servers.ReplaceWith((await CallAsync("mcp.list")).Objects().Select(McpServerItem.From));
        Skills.ReplaceWith((await CallAsync("skills.list")).Objects().Select(SkillItem.From));
    }
    private void SetForm(JsonObject? value)
    {
        LoadValues(() => { EditingId = value.Text("id"); Name = value.Text("name"); Transport = value.Text("transport", "stdio"); CommandLine = value.Text("command"); Arguments = string.Join('\n', value?["arguments"].Strings() ?? []); Url = value.Text("url"); BearerToken = ""; EnvironmentVariables = ""; ClearEnvironment = false; Enabled = value.Bool("enabled", true); IsEditing = true; });
        _environmentChanged = false;
    }
    private async Task<bool> ResolveDraftAsync()
    {
        if (!HasUnsavedChanges) return true;
        switch (await Dialogs.ConfirmSaveAsync(Text["integrations"], Text["unsavedSettingsHint"]))
        {
            case SaveChangesDecision.Save: await SaveAsync(); return true;
            case SaveChangesDecision.Discard: await DiscardAsync(); return true;
            default: return false;
        }
    }
    public override async Task SaveAsync()
    {
        if (!IsEditing) return;
        var value = new JsonObject { ["id"] = EditingId, ["name"] = Name, ["transport"] = Transport, ["command"] = CommandLine, ["arguments"] = Arguments.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToJsonArray(), ["url"] = Url, ["enabled"] = Enabled };
        if (BearerToken.Length > 0) value["bearerToken"] = BearerToken;
        if (_environmentChanged || ClearEnvironment)
        {
            var environment = new JsonObject();
            if (!ClearEnvironment)
                foreach (var line in EnvironmentVariables.Split('\n', StringSplitOptions.RemoveEmptyEntries))
                {
                    var equals = line.IndexOf('='); if (equals <= 0) throw new ArgumentException(Text["environmentHint"]);
                    environment[line[..equals].Trim()] = line[(equals + 1)..];
                }
            value["environment"] = environment;
            if (ClearEnvironment) value["clearEnvironment"] = true;
        }
        await CallAsync("mcp.save", value); await LoadAsync(); await DiscardAsync(); Status = Text["saved"];
    }
    public override Task DiscardAsync() { BearerToken = ""; EnvironmentVariables = ""; IsEditing = false; HasUnsavedChanges = false; _environmentChanged = false; return Task.CompletedTask; }
}
