using System.Collections.ObjectModel;
using System.Text.Json.Nodes;
using NawaEvent = Nawa.Core.Contracts.NawaEvent;
using Nawa.Presentation.Infrastructure;
using Nawa.Presentation.Models;
using Nawa.Presentation.Services;

namespace Nawa.Presentation.ViewModels;

public sealed record ProviderRegistration(string Provider, string ClientId, string Tenant, bool HasClientSecret);

public sealed class ConnectionSettingsViewModel : SettingsSectionViewModel
{
    private string _provider = "google", _clientId = "", _tenant = "common", _secret = "", _connectProvider = "google", _connectionId = "", _reconnect = "", _status = "";
    private bool _editing;
    private JsonObject[] _registrations = [];
    public ConnectionSettingsViewModel(ShellViewModel shell) : base(shell, "connections", "connections")
    {
        Configure = Command(async (value, _) => { if (await ResolveRegistrationAsync()) EditRegistration(value?.ToString() ?? "google"); });
        SaveRegistration = Command(SaveAsync, () => IsEditing && ClientId.Trim().Length > 0);
        CancelRegistration = Command(DiscardAsync);
        Connect = Command(ConnectAsync, () => ConnectionId.Length == 0 && Services.Any(service => service.Selected));
        CancelConnect = Command(async () => { await CallAsync("connections.cancel", new() { ["id"] = ConnectionId }); ConnectionId = ""; Status = Text["cancelled"]; }, () => ConnectionId.Length > 0);
        Reconnect = Command(async (value, _) => { if (value is AccountItem account) { ConnectProvider = account.Provider; _reconnect = account.Id; foreach (var service in Services) { var grant = account.Services.FirstOrDefault(item => item.Service == service.Key); service.Selected = grant is not null; service.Access = grant?.Access ?? "read"; } } });
        Disconnect = Command(async (value, _) => { if (value is AccountItem account && await Dialogs.ConfirmAsync(Text["connections"], Text["disconnectConfirm"])) { await CallAsync("connections.disconnect", new() { ["accountId"] = account.Id }); await LoadAsync(); } });
        SelectServices();
    }
    public ObservableCollection<ProviderRegistration> Registrations { get; } = [];
    public ObservableCollection<AccountItem> Accounts { get; } = [];
    public ObservableCollection<SelectableService> Services { get; } = [];
    public IReadOnlyList<string> Providers { get; } = ["google", "microsoft"];
    public string EditingProvider { get => _provider; private set => Set(ref _provider, value); }
    public bool IsEditing { get => _editing; private set { if (Set(ref _editing, value)) SaveRegistration.Refresh(); } }
    public string ClientId { get => _clientId; set { if (Draft(ref _clientId, value)) SaveRegistration.Refresh(); } }
    public string Tenant { get => _tenant; set => Draft(ref _tenant, value); }
    public string ClientSecret { get => _secret; set => Draft(ref _secret, value); }
    public string ConnectProvider { get => _connectProvider; set { if (Set(ref _connectProvider, value)) { _reconnect = ""; SelectServices(); } } }
    public string ConnectionId { get => _connectionId; private set { if (Set(ref _connectionId, value)) { Raise(nameof(IsConnecting)); Connect.Refresh(); CancelConnect.Refresh(); } } }
    public bool IsConnecting => ConnectionId.Length > 0;
    public string Status { get => _status; private set => Set(ref _status, value); }
    public AsyncCommand Configure { get; }
    public AsyncCommand SaveRegistration { get; }
    public AsyncCommand CancelRegistration { get; }
    public AsyncCommand Connect { get; }
    public AsyncCommand CancelConnect { get; }
    public AsyncCommand Reconnect { get; }
    public AsyncCommand Disconnect { get; }
    public override async Task LoadAsync()
    {
        _registrations = (await CallAsync("connections.providers")).Objects().Select(item => item.Copy()).ToArray();
        Registrations.ReplaceWith(_registrations.Select(item => new ProviderRegistration(item.Text("provider"), item.Text("clientId"), item.Text("tenant", "common"), item.Bool("hasClientSecret"))));
        Accounts.ReplaceWith((await CallAsync("connections.accounts")).Objects().Select(AccountItem.From));
    }
    private void EditRegistration(string provider)
    {
        var value = _registrations.FirstOrDefault(item => item.Text("provider") == provider);
        LoadValues(() => { EditingProvider = provider; ClientId = value.Text("clientId"); Tenant = value.Text("tenant", "common"); ClientSecret = ""; IsEditing = true; });
    }
    private async Task<bool> ResolveRegistrationAsync()
    {
        if (!HasUnsavedChanges) return true;
        switch (await Dialogs.ConfirmSaveAsync(Text["connections"], Text["unsavedSettingsHint"]))
        {
            case SaveChangesDecision.Save: await SaveAsync(); return true;
            case SaveChangesDecision.Discard: await DiscardAsync(); return true;
            default: return false;
        }
    }
    public override async Task SaveAsync()
    {
        if (!IsEditing) return;
        if (ClientId.Trim().Length == 0) throw new ArgumentException(Text["clientIdRequired"]);
        var config = new JsonObject { ["provider"] = EditingProvider, ["clientId"] = ClientId.Trim(), ["tenant"] = Tenant.Trim() };
        if (ClientSecret.Length > 0) config["clientSecret"] = ClientSecret;
        await CallAsync("connections.configure", config); await LoadAsync(); await DiscardAsync(); Status = Text["saved"];
    }
    public override Task DiscardAsync() { ClientSecret = ""; IsEditing = false; HasUnsavedChanges = false; return Task.CompletedTask; }
    private void SelectServices()
    {
        Services.ReplaceWith(ConnectProvider == "microsoft" ? [new("outlook", "Outlook Mail"), new("onedrive", "OneDrive"), new("teams", "Microsoft Teams")] : [new("gmail", "Gmail"), new("google-drive", "Google Drive")]);
        foreach (var service in Services) service.PropertyChanged += (_, _) => Connect.Refresh();
        Connect?.Refresh();
    }
    private async Task ConnectAsync()
    {
        var result = await CallAsync("connections.connect", new()
        {
            ["provider"] = ConnectProvider, ["accountId"] = _reconnect.Length > 0 ? _reconnect : null,
            ["services"] = new JsonArray(Services.Where(service => service.Selected).Select(service => (JsonNode)new JsonObject { ["service"] = service.Key, ["access"] = service.Access }).ToArray())
        });
        ConnectionId = result.Text("id");
        if (Uri.TryCreate(result.Text("authorizationUrl"), UriKind.Absolute, out var uri)) await Dialogs.OpenExternalAsync(uri);
        Status = Text["authorizeBrowser"];
    }
    public async Task ApplyEventAsync(NawaEvent value)
    {
        var state = value.Data.Text("status");
        if (state is "connected" or "failed" or "cancelled" or "error") { ConnectionId = ""; Status = value.Data.Text("error", state); }
        await LoadAsync();
    }
}
