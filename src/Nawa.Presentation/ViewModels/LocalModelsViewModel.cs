using System.Collections.ObjectModel;
using System.Text.Json.Nodes;
using Nawa.Core.Models;
using Nawa.Presentation.Infrastructure;
using Nawa.Presentation.Models;

namespace Nawa.Presentation.ViewModels;

public sealed record LocalProfileItem(string Id, string Name, string Kind, string State, string ModelPath, string Endpoint, string Error, JsonObject Data);
public sealed record InstalledModelItem(string Name, string Path, long Bytes) { public string Size => JsonValues.Bytes(Bytes); }
public sealed record RemoteModelItem(string Name, string Repository, string Revision, string Sha256, long Bytes) { public string Size => JsonValues.Bytes(Bytes); }
public sealed record BinaryAssetItem(long Id, string Name, string Tag, long Bytes) { public string Size => JsonValues.Bytes(Bytes); }

public sealed class LocalModelsViewModel : SettingsSectionViewModel
{
    private readonly SemaphoreSlim refreshGate = new(1, 1);
    private string directory = "", id = "", name = "", alias = "", kind = "chat", modelPath = "", executable = "", gpu = "auto", pooling = "model", extra = "", status = "", query = "Nemotron", repository = RecommendedLocalModel.Repository, progress = "";
    private int port = 8080, context = 16384, threads;
    private long revision, editRevision;
    private bool editing, autoStart, downloading;
    private double percent;
    public LocalModelsViewModel(ShellViewModel shell) : base(shell, "localModels", "localModels")
    {
        Refresh = Command(RefreshAsync);
        AddProfile = Command(() => { Edit(null); return Task.CompletedTask; });
        RecommendedProfile = Command(async () => { await RefreshAsync(); Edit(null, true); });
        EditProfile = Command((value, _) => { if (value is LocalProfileItem item) Edit(item.Data); return Task.CompletedTask; });
        Start = Command(async (value, ct) => { if (value is LocalProfileItem item) await ControlAsync("start", item.Id, ct); });
        Stop = Command(async (value, ct) => { if (value is LocalProfileItem item) await ControlAsync("stop", item.Id, ct); });
        Restart = Command(async (value, ct) => { if (value is LocalProfileItem item) await ControlAsync("restart", item.Id, ct); });
        UseDefault = Command(async (value, _) => { if (value is LocalProfileItem item) { await CallAsync("localModels.default", new() { ["id"] = item.Id }); await Shell.RefreshPreferencesAsync(); await RefreshAsync(); } });
        ShowLogs = Command((value, _) => { if (value is LocalProfileItem item) Status = string.Join('\n', item.Data["logs"].Strings()); return Task.CompletedTask; });
        DeleteProfile = Command(async (value, _) => { if (value is LocalProfileItem item && await Dialogs.ConfirmAsync(Text["localModels"], Text["localDeleteProfileConfirm"])) { await CallAsync("localModels.delete", new() { ["id"] = item.Id, ["revision"] = revision }); if (id == item.Id) await DiscardAsync(); await RefreshAsync(); await Shell.RefreshModelsAsync(); } });
        BrowseModel = Command(async () => { var files = await Dialogs.OpenFilesAsync(new(Text["localGgufFile"])); if (files.Count > 0) { if (!IsEditing) Edit(null); ModelPath = files[0]; } });
        BrowseBinary = Command(async () => { var files = await Dialogs.OpenFilesAsync(new(Text["localServerBinary"])); if (files.Count > 0) { if (!IsEditing) Edit(null); Executable = files[0]; } });
        SelectInstalledModel = Command((value, _) => { if (value is InstalledModelItem item) { if (!IsEditing) Edit(null); ModelPath = item.Path; if (string.IsNullOrWhiteSpace(Name)) Name = Path.GetFileNameWithoutExtension(item.Name); } return Task.CompletedTask; });
        SelectBinary = Command((value, _) => { if (value is string path) { if (!IsEditing) Edit(null); Executable = path; } return Task.CompletedTask; });
        Search = Command(async () => { Repositories.ReplaceWith((await CallAsync("localModels.search", new() { ["query"] = Query })).Strings()); });
        SelectRepository = Command(async (value, _) => { if (value is string repo) { Repository = repo; await LoadFilesAsync(); } });
        LoadFiles = Command(LoadFilesAsync);
        Download = Command(async (value, _) => { if (value is RemoteModelItem item) { await CallAsync("localModels.download", new() { ["repository"] = item.Repository, ["revision"] = item.Revision, ["name"] = item.Name }); await RefreshAsync(); } });
        DownloadRecommended = Command(async () =>
        {
            Repository = RecommendedLocalModel.Repository; await LoadFilesAsync();
            var file = RemoteFiles.FirstOrDefault(x => x.Name == RecommendedLocalModel.FileName) ?? throw new InvalidOperationException(Text["localRecommendedMissing"]);
            if (!file.Sha256.Equals(RecommendedLocalModel.Sha256, StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException(Text["localRecommendedChanged"]);
            await CallAsync("localModels.download", new() { ["repository"] = file.Repository, ["revision"] = file.Revision, ["name"] = file.Name }); await RefreshAsync();
        });
        LoadReleases = Command(async () => { BinaryAssets.ReplaceWith((await CallAsync("localModels.releases")).Objects().Select(x => new BinaryAssetItem(x.Long("id"), x.Text("name"), x.Text("tag"), x.Long("bytes")))); });
        InstallBinary = Command(async (value, _) => { if (value is BinaryAssetItem item) { await CallAsync("localModels.installBinary", new() { ["assetId"] = item.Id }); await RefreshAsync(); } });
        CancelDownload = Command(async () => { await CallAsync("localModels.cancelDownload"); await RefreshAsync(); });
        RemoveModel = Command(async (value, _) => { if (value is InstalledModelItem item && await Dialogs.ConfirmAsync(Text["localModels"], Text["localRemoveFileConfirm"])) { await CallAsync("localModels.removeModel", new() { ["path"] = item.Path }); await RefreshAsync(); } });
        RemoveBinary = Command(async (value, _) => { if (value is string path && await Dialogs.ConfirmAsync(Text["localBinaries"], Text["localRemoveFileConfirm"])) { await CallAsync("localModels.removeBinary", new() { ["path"] = path }); await RefreshAsync(); } });
        Reveal = Command(() => Dialogs.RevealAsync(DirectoryPath), () => DirectoryPath.Length > 0);
        SaveProfile = Command(SaveAsync, () => IsEditing); CancelEdit = Command(DiscardAsync);
    }
    public ObservableCollection<LocalProfileItem> Profiles { get; } = [];
    public ObservableCollection<InstalledModelItem> InstalledModels { get; } = [];
    public ObservableCollection<string> Binaries { get; } = [];
    public ObservableCollection<RemoteModelItem> RemoteFiles { get; } = [];
    public ObservableCollection<string> Repositories { get; } = [];
    public ObservableCollection<BinaryAssetItem> BinaryAssets { get; } = [];
    public IReadOnlyList<string> Kinds { get; } = ["chat", "embedding"];
    public IReadOnlyList<string> PoolingModes { get; } = ["model", "mean", "cls", "last"];
    public string DirectoryPath { get => directory; private set => Set(ref directory, value); }
    public bool IsEditing { get => editing; private set { if (Set(ref editing, value)) SaveProfile?.Refresh(); } }
    public string Name { get => name; set => Draft(ref name, value); }
    public string Alias { get => alias; set => Draft(ref alias, value); }
    public string Kind { get => kind; set => Draft(ref kind, value); }
    public string ModelPath { get => modelPath; set => Draft(ref modelPath, value); }
    public string Executable { get => executable; set => Draft(ref executable, value); }
    public int Port { get => port; set => Draft(ref port, value); }
    public int ContextSize { get => context; set => Draft(ref context, value); }
    public int Threads { get => threads; set => Draft(ref threads, value); }
    public string GpuLayers { get => gpu; set => Draft(ref gpu, value); }
    public string Pooling { get => pooling; set => Draft(ref pooling, value); }
    public bool AutoStart { get => autoStart; set => Draft(ref autoStart, value); }
    public string ExtraArguments { get => extra; set => Draft(ref extra, value); }
    public string Status { get => status; private set => Set(ref status, value); }
    public string Query { get => query; set => Set(ref query, value); }
    public string Repository { get => repository; set => Set(ref repository, value); }
    public string DownloadStatus { get => progress; private set { if (Set(ref progress, value)) Raise(nameof(HasDownloadStatus)); } }
    public bool HasDownloadStatus => !string.IsNullOrEmpty(DownloadStatus);
    public double DownloadPercent { get => percent; private set => Set(ref percent, value); }
    public bool IsDownloading { get => downloading; private set => Set(ref downloading, value); }
    public string RecommendedName => RecommendedLocalModel.Name;
    public string RecommendedFile => RecommendedLocalModel.FileName;
    public AsyncCommand Refresh { get; }
    public AsyncCommand AddProfile { get; }
    public AsyncCommand RecommendedProfile { get; }
    public AsyncCommand EditProfile { get; }
    public AsyncCommand Start { get; }
    public AsyncCommand Stop { get; }
    public AsyncCommand Restart { get; }
    public AsyncCommand UseDefault { get; }
    public AsyncCommand ShowLogs { get; }
    public AsyncCommand DeleteProfile { get; }
    public AsyncCommand BrowseModel { get; }
    public AsyncCommand BrowseBinary { get; }
    public AsyncCommand SelectInstalledModel { get; }
    public AsyncCommand SelectBinary { get; }
    public AsyncCommand Search { get; }
    public AsyncCommand SelectRepository { get; }
    public AsyncCommand LoadFiles { get; }
    public AsyncCommand Download { get; }
    public AsyncCommand DownloadRecommended { get; }
    public AsyncCommand LoadReleases { get; }
    public AsyncCommand InstallBinary { get; }
    public AsyncCommand CancelDownload { get; }
    public AsyncCommand RemoveModel { get; }
    public AsyncCommand RemoveBinary { get; }
    public AsyncCommand Reveal { get; }
    public AsyncCommand SaveProfile { get; }
    public AsyncCommand CancelEdit { get; }
    public override Task LoadAsync() => RefreshAsync();
    public async Task RefreshAsync()
    {
        if (!await refreshGate.WaitAsync(0)) return;
        try
        {
            var snapshot = await CallAsync("localModels.inspect");
            revision = snapshot.Long("revision"); DirectoryPath = snapshot.Text("directory");
            Profiles.ReplaceWith(snapshot?["profiles"].Objects().Select(x => new LocalProfileItem(x.Text("id"), x.Text("name"), x.Text("kind"), x.Text("state"), x.Text("modelPath"), x.Text("baseUrl"), x.Text("error"), x.Copy())) ?? []);
            InstalledModels.ReplaceWith(snapshot?["models"].Objects().Select(x => new InstalledModelItem(x.Text("name"), x.Text("path"), x.Long("bytes"))) ?? []);
            Binaries.ReplaceWith(snapshot?["binaries"].Strings() ?? []);
            var download = snapshot?["download"]; var state = download.Text("state", "idle");
            IsDownloading = state == "downloading";
            DownloadPercent = download.Long("total") > 0 ? 100d * download.Long("received") / download.Long("total") : 0;
            DownloadStatus = state == "idle" ? "" : $"{download.Text("name")} · {Text["localDownload_" + state]} · {JsonValues.Bytes(download.Long("received"))} / {JsonValues.Bytes(download.Long("total"))}" + (download.Text("error").Length > 0 ? "\n" + download.Text("error") : "");
            Reveal.Refresh();
        }
        finally { refreshGate.Release(); }
    }
    private void Edit(JsonObject? item, bool recommended = false)
    {
        if (HasUnsavedChanges) throw new InvalidOperationException(Text["localSaveDraftFirst"]);
        editRevision = revision;
        LoadValues(() =>
        {
            id = item.Text("id", Guid.NewGuid().ToString("N")); Name = item.Text("name", recommended ? RecommendedLocalModel.Name : "");
            Alias = item.Text("alias", recommended ? RecommendedLocalModel.Alias : "");
            Kind = item.Text("kind", "chat");
            ModelPath = item.Text("modelPath", recommended ? Path.Combine(DirectoryPath, "models", RecommendedLocalModel.Repository.Replace('/', '_'), RecommendedLocalModel.FileName) : "");
            Executable = item.Text("executablePath", Binaries.FirstOrDefault() ?? "");
            Port = item.Int("port", Profiles.Select(x => x.Data.Int("port")).Contains(8080) ? Enumerable.Range(8081, 1000).First(p => Profiles.All(x => x.Data.Int("port") != p)) : 8080);
            ContextSize = item.Int("contextSize", 16384); GpuLayers = item.Text("gpuLayers", "auto"); Threads = item.Int("threads"); Pooling = item.Text("pooling", "model");
            AutoStart = item.Bool("autoStart"); ExtraArguments = string.Join('\n', item?["extraArguments"].Strings() ?? []); IsEditing = true;
        });
        if (item is null) HasUnsavedChanges = true;
    }
    public override async Task SaveAsync()
    {
        if (!IsEditing) return;
        var profile = new JsonObject
        {
            ["id"] = id, ["name"] = Name, ["alias"] = Alias, ["kind"] = Kind, ["modelPath"] = ModelPath, ["executablePath"] = Executable,
            ["port"] = Port, ["contextSize"] = ContextSize, ["gpuLayers"] = GpuLayers, ["threads"] = Threads, ["pooling"] = Pooling, ["autoStart"] = AutoStart,
            ["extraArguments"] = ExtraArguments.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).ToJsonArray()
        };
        await CallAsync("localModels.save", new() { ["revision"] = editRevision, ["profile"] = profile });
        HasUnsavedChanges = false; IsEditing = false; Status = Text["saved"]; await RefreshAsync(); await Shell.RefreshModelsAsync();
    }
    public override Task DiscardAsync() { HasUnsavedChanges = false; IsEditing = false; return Task.CompletedTask; }
    private async Task LoadFilesAsync()
    {
        RemoteFiles.ReplaceWith((await CallAsync("localModels.files", new() { ["repository"] = Repository })).Objects().Select(x => new RemoteModelItem(x.Text("name"), x.Text("repository"), x.Text("revision"), x.Text("sha256"), x.Long("bytes"))));
    }
    private async Task ControlAsync(string action, string profileId, CancellationToken ct)
    {
        Status = Text["localWorking"]; await CallAsync("localModels." + action, new() { ["id"] = profileId }, ct); await RefreshAsync(); await Shell.RefreshModelsAsync(); Status = Text["localComplete"];
    }
}
