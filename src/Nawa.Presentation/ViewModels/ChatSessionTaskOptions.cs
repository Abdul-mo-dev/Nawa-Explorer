using System.Collections.ObjectModel;
using System.Text.Json.Nodes;
using Nawa.Presentation.Infrastructure;
using Nawa.Presentation.Models;

namespace Nawa.Presentation.ViewModels;

public sealed partial class ChatSessionViewModel
{
    private readonly List<string> _selectedSkillIds = [];
    private readonly SemaphoreSlim _optionsSaveGate = new(1, 1);
    private readonly HashSet<string> _selfSavedOptions = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _artifactAnchors = new(StringComparer.Ordinal);
    private bool _projectInstructions = true, _loadingTaskOptions, _taskOptionsChosen, _contextWasCondensed;
    private string _reasoning = "default", _readApproval = "ask", _taskOptionsError = "", _latestArtifactRun = "";
    private Task _optionsSaveTask = Task.CompletedTask;
    private long _optionsEditVersion;
    private JsonObject _taskContext = new();

    public string Reasoning { get => _reasoning; set { if (value is not ("default" or "off" or "low" or "medium" or "high")) return; if (Set(ref _reasoning, value)) TaskOptionsChanged(); } }
    public bool ProjectInstructions { get => _projectInstructions; set { if (Set(ref _projectInstructions, value)) TaskOptionsChanged(); } }
    public string ReadApproval { get => _readApproval; set { if (value is not ("ask" or "scoped-read")) return; if (Set(ref _readApproval, value)) TaskOptionsChanged(); } }
    public string TaskOptionsError { get => _taskOptionsError; private set => Set(ref _taskOptionsError, value); }
    public string SelectedSkillsLabel => Text.Format("agentSelectedSkills", _selectedSkillIds.Count);
    public bool HasTaskContext => _taskContext.Count > 0;
    public string TaskContextSummary => HasTaskContext ? Text.Format("agentCapturedSummary", _taskContext["instructions"].Array().Count, _taskContext["skills"].Array().Count) : Text["agentNoCapturedContext"];
    public string TaskContextDetails => _taskContext.Pretty();
    public bool ContextWasCondensed { get => _contextWasCondensed; private set => Set(ref _contextWasCondensed, value); }
    public ObservableCollection<AgentSkillChoice> TaskSkills { get; } = [];
    public ObservableCollection<AgentArtifactItem> Artifacts { get; } = [];
    public ObservableCollection<AgentArtifactItem> CurrentArtifacts { get; } = [];
    public IReadOnlyDictionary<string, IReadOnlyList<AgentArtifactItem>> SavedArtifacts { get; private set; } = new Dictionary<string, IReadOnlyList<AgentArtifactItem>>();
    public AsyncCommand RefreshTaskOptions { get; private set; } = null!;
    public AsyncCommand RefreshArtifacts { get; private set; } = null!;
    public AsyncCommand OpenArtifact { get; private set; } = null!;
    public AsyncCommand CheckArtifact { get; private set; } = null!;

    private void InitializeTaskOptions()
    {
        RefreshTaskOptions = Command(RefreshTaskOptionsAsync);
        RefreshArtifacts = Command(RefreshArtifactsAsync, () => ConversationId.Length > 0);
        OpenArtifact = Command(async (value, _) =>
        {
            if (value is not AgentArtifactItem item) return;
            await RefreshArtifactsAsync(); var current = Artifacts.FirstOrDefault(result => result.Id == item.Id);
            if (current is not { CanOpen: true }) throw new IOException(Text["agentOutputUnavailable"]);
            await Shell.OpenDocumentAsync(current.Path);
        }, value => value is AgentArtifactItem { CanOpen: true });
        CheckArtifact = Command(async (value, ct) =>
        {
            if (value is not AgentArtifactItem item) return;
            item.IsChecking = true;
            try
            {
                var result = await CallAsync("chat.results.check", new() { ["conversationId"] = ConversationId, ["artifactId"] = item.Id }, ct);
                item.Update(result.Object()); await RefreshArtifactsAsync();
            }
            finally { item.IsChecking = false; }
        }, value => value is AgentArtifactItem { CanOpen: true } && ConversationId.Length > 0);
    }

    public JsonObject TaskOptionsSnapshot() => new()
    {
        ["reasoning"] = Reasoning, ["projectInstructions"] = ProjectInstructions, ["approvalMode"] = ReadApproval,
        ["skillIds"] = _selectedSkillIds.ToJsonArray()
    };

    private void SetDefaultTaskMode()
    {
        if (_taskOptionsChosen || ConversationId.Length > 0) return;
        _readApproval = Mode == "workspace" ? "scoped-read" : "ask"; Raise(nameof(ReadApproval));
    }
    private void ApplyTaskOptions(JsonNode? source)
    {
        _loadingTaskOptions = true;
        try
        {
            _taskOptionsChosen = source is JsonObject { Count: > 0 };
            Reasoning = source.Text("reasoning", "default"); ProjectInstructions = source.Bool("projectInstructions", true);
            ReadApproval = source.Text("approvalMode", Mode == "workspace" ? "scoped-read" : "ask");
            _selectedSkillIds.Clear(); _selectedSkillIds.AddRange(source?["skillIds"].Strings() ?? []);
            Raise(nameof(SelectedSkillsLabel));
        }
        finally { _loadingTaskOptions = false; }
    }
    private void ApplyOptionsEvent(JsonNode? source)
    {
        if (source is not JsonObject options || _selfSavedOptions.Remove(OptionsKey(options))) return;
        if (!_optionsSaveTask.IsCompleted) return;
        ApplyTaskOptions(options);
    }
    private void TaskOptionsChanged()
    {
        if (_loadingTaskOptions) return;
        QueueDraftSave();
        _taskOptionsChosen = true; Interlocked.Increment(ref _optionsEditVersion); TaskOptionsError = "";
        Raise(nameof(SelectedSkillsLabel));
        if (ConversationId.Length == 0) return;
        var snapshot = TaskOptionsSnapshot(); var conversation = ConversationId;
        _optionsSaveTask = PersistTaskOptionsAsync(conversation, snapshot);
    }
    private async Task PersistTaskOptionsAsync(string conversation, JsonObject options)
    {
        await _optionsSaveGate.WaitAsync();
        try
        {
            if (_selfSavedOptions.Count > 64) _selfSavedOptions.Clear();
            _selfSavedOptions.Add(OptionsKey(options));
            await CallAsync("chat.options.set", new() { ["conversationId"] = conversation, ["options"] = options });
        }
        catch (Exception error) { TaskOptionsError = error.Message; }
        finally { _optionsSaveGate.Release(); }
    }
    public Task FlushTaskOptionsAsync() => _optionsSaveTask;
    private static string OptionsKey(JsonObject options) => options.Text("reasoning", "default") + "|" + options.Bool("projectInstructions", true) + "|" + options.Text("approvalMode", "ask") + "|" + string.Join(',', options["skillIds"].Strings());
    public async Task RefreshTaskOptionsAsync()
    {
        var version = Volatile.Read(ref _optionsEditVersion);
        await FlushTaskOptionsAsync();
        if (ConversationId.Length > 0)
        {
            var saved = await CallAsync("chat.options.get", new() { ["conversationId"] = ConversationId, ["mode"] = Mode });
            if (version == Volatile.Read(ref _optionsEditVersion)) ApplyTaskOptions(saved?["options"]);
        }
        var skills = (await CallAsync("skills.list")).Objects().ToArray();
        var choices = skills.Where(item => item.Bool("enabled") || _selectedSkillIds.Contains(item.Text("id"), StringComparer.Ordinal))
            .Select(item => new AgentSkillChoice(item.Text("id"), item.Text("name"), item.Text("description"), item.Bool("enabled"), _selectedSkillIds.Contains(item.Text("id"), StringComparer.Ordinal), Text, ChooseSkill)).ToList();
        foreach (var id in _selectedSkillIds.Where(id => !choices.Any(choice => choice.Id == id))) choices.Add(new(id, id, "", false, true, Text, ChooseSkill));
        TaskSkills.ReplaceWith(choices); Raise(nameof(SelectedSkillsLabel));
    }
    private bool ChooseSkill(AgentSkillChoice choice, bool selected)
    {
        if (selected)
        {
            if (_selectedSkillIds.Count >= 4) { TaskOptionsError = Text["agentSkillLimit"]; return false; }
            if (!_selectedSkillIds.Contains(choice.Id, StringComparer.Ordinal)) _selectedSkillIds.Add(choice.Id);
        }
        else _selectedSkillIds.Remove(choice.Id);
        TaskOptionsChanged(); return true;
    }

    public async Task RefreshArtifactsAsync()
    {
        if (ConversationId.Length == 0) { Artifacts.Clear(); RebuildArtifactGroups(); return; }
        var records = (await CallAsync("chat.results.list", new() { ["conversationId"] = ConversationId })).Objects().ToArray();
        var previous = Artifacts.ToDictionary(item => item.Id, StringComparer.Ordinal);
        var updated = records.Select(record =>
        {
            if (previous.TryGetValue(record.Text("id"), out var item)) { item.Update(record); return item; }
            return new AgentArtifactItem(record, Text);
        }).ToArray();
        Artifacts.ReplaceWith(updated); RebuildArtifactGroups();
        RefreshArtifacts.Refresh(); OpenArtifact.Refresh(); CheckArtifact.Refresh();
    }
    private void CaptureArtifactAnchors(JsonObject[] records)
    {
        _artifactAnchors.Clear(); var turn = new List<JsonObject>();
        void Finish()
        {
            var user = turn.FirstOrDefault(item => item.Text("role") == "user");
            var run = user?["metadata"].Text("runId", user?["metadata"]?["taskContext"].Text("taskId") ?? "") ?? "";
            if (run.Length > 0)
            {
                var response = turn.FirstOrDefault(item => item.Text("role") == "assistant" && item.Text("content").Length > 0) ?? user;
                if (response is not null) _artifactAnchors[run] = response.Text("id");
                _latestArtifactRun = run;
            }
            if (user?["metadata"]?["taskContext"] is JsonObject context) CaptureTaskContext(context);
            turn.Clear();
        }
        foreach (var record in records) { if (record.Text("role") == "user") Finish(); turn.Add(record); }
        Finish(); RebuildArtifactGroups();
    }
    private void RebuildArtifactGroups()
    {
        CurrentArtifacts.ReplaceWith(Artifacts.Where(item => item.RunId == _latestArtifactRun || !_artifactAnchors.ContainsKey(item.RunId)));
        SavedArtifacts = Artifacts.Where(item => item.RunId != _latestArtifactRun && _artifactAnchors.ContainsKey(item.RunId)).GroupBy(item => _artifactAnchors[item.RunId]).ToDictionary(group => group.Key, group => (IReadOnlyList<AgentArtifactItem>)group.ToArray());
        Raise(nameof(SavedArtifacts));
    }
    private void CaptureTaskContext(JsonNode? context)
    {
        if (context is not JsonObject) return;
        static JsonObject Fields(JsonNode? value, params string[] names)
        {
            var result = new JsonObject();
            foreach (var name in names) if (value?[name] is JsonValue scalar) result[name] = scalar.DeepClone();
            return result;
        }
        // The UI receives only public metadata, but it still excludes arbitrary bodies/secrets from diagnostics.
        _taskContext = Fields(context, "version", "taskId", "capturedAt", "cwd", "projectInstructions", "approvalMode", "maxToolRounds");
        _taskContext["model"] = Fields(context["model"], "profileId", "id", "name");
        _taskContext["reasoning"] = Fields(context["reasoning"], "requested", "effective", "protocol");
        _taskContext["skills"] = new JsonArray(context["skills"].Objects().Select(item => (JsonNode)Fields(item, "id", "name", "sha256")).ToArray());
        _taskContext["instructions"] = new JsonArray(context["instructions"].Objects().Select(item => (JsonNode)Fields(item, "name", "path", "scope", "sha256")).ToArray());
        Raise(nameof(HasTaskContext)); Raise(nameof(TaskContextSummary)); Raise(nameof(TaskContextDetails));
    }
    public void RefreshTaskLabels()
    {
        Raise(nameof(SelectedSkillsLabel)); Raise(nameof(TaskContextSummary));
        foreach (var skill in TaskSkills) skill.RefreshLabels();
        foreach (var artifact in Artifacts) artifact.RefreshLabels();
    }
}
