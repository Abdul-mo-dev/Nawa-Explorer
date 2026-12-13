using System.Collections.ObjectModel;
using System.Text.Json.Nodes;
using Nawa.Presentation.Infrastructure;
using Nawa.Presentation.Localization;

namespace Nawa.Presentation.Models;

public sealed record WorkspaceItem(string Id, string Name, string Path)
{
    public static WorkspaceItem From(JsonNode? value) => new(value.Text("id"), value.Text("name"), value.Text("path"));
}

public sealed record ModelItem(string Id, string Name, string Model, string Protocol, string BaseUrl, bool Enabled, IReadOnlyList<string> Capabilities, JsonObject Data)
{
    public bool CanChat => Enabled && Capabilities.Contains("chat");
    public bool CanGenerateImages => Enabled && Capabilities.Contains("images");
    public bool CanEmbed => Enabled && (Capabilities.Contains("embedding") || Data.Text("embeddingModel").Length > 0);
    public bool HasApiKey => Data.Bool("hasApiKey");
    public static ModelItem From(JsonObject value) => new(value.Text("id"), value.Text("name"), value.Text("model"), value.Text("protocol", "openai"), value.Text("baseUrl"), value.Bool("enabled", true), value["capabilities"].Strings(), value.Copy());
}

public sealed record FileItem(string Name, string Path, bool IsDirectory, string Kind, long Size, string ModifiedAt, bool Starred = false)
{
    public string SizeLabel => IsDirectory ? "" : JsonValues.Bytes(Size);
    public static FileItem From(JsonNode? value) => new(value.Text("name"), value.Text("path"), value.Bool("isDirectory"), value.Text("kind", "text"), value.Long("size"), value.Text("modifiedAt"), value.Bool("starred"));
}

public sealed record ConversationItem(string Id, string Title, string Mode, string WorkspaceId, string FilePath, string UpdatedAt, bool Starred, JsonObject Data)
{
    public static ConversationItem From(JsonObject value) => new(value.Text("id"), value.Text("title"), value.Text("mode", "agent"), value.Text("workspaceId"), value["metadata"].Text("filePath", value.Text("filePath")), value.Text("updatedAt"), value.Bool("starred"), value.Copy());
}

public sealed record ServiceGrant(string Service, string Access);
public sealed record AccountItem(string Id, string Provider, string DisplayName, string Email, string Status, string LastError, IReadOnlyList<ServiceGrant> Services)
{
    public string AccountLabel => string.IsNullOrWhiteSpace(Email) ? DisplayName : $"{DisplayName} · {Email}";
    public string AccessSummary => string.Join(" · ", Services.Select(service => $"{service.Service} ({service.Access})"));
    public static AccountItem From(JsonObject value) => new(value.Text("id"), value.Text("provider"), value.Text("displayName", value.Text("name")), value.Text("email"), value.Text("status", "connected"), value.Text("lastError"), value["services"].Objects().Select(service => new ServiceGrant(service.Text("service"), service.Text("access"))).ToArray());
}

public sealed class ChatMessageViewModel : ObservableObject
{
    private string _content;
    private bool _streaming;
    public ChatMessageViewModel(string id, string role, string content, string createdAt = "", bool streaming = false)
    { Id = id; Role = role; _content = content; CreatedAt = createdAt; _streaming = streaming; }
    public string Id { get; set; }
    public string Role { get; }
    public string Content { get => _content; set => Set(ref _content, value); }
    public string CreatedAt { get; }
    public bool IsStreaming { get => _streaming; set => Set(ref _streaming, value); }
    public bool IsUser => Role == "user";
    public static ChatMessageViewModel From(JsonNode? value) => new(value.Text("id"), value.Text("role"), value.Text("content"), value.Text("createdAt"));
}

public sealed class ToolActivityViewModel : ObservableObject
{
    private string _status = "", _details = "";
    public ToolActivityViewModel(JsonObject value) { Id = value.Text("id", value.Text("toolCallId")); Tool = value.Text("tool"); Update(value); }
    public string Id { get; }
    public string Tool { get; }
    public string Status { get => _status; private set => Set(ref _status, value); }
    public string Details { get => _details; private set => Set(ref _details, value); }
    public void Update(JsonObject value) { Status = value.Text("status"); Details = (value["result"] ?? value["arguments"]).Pretty(); }
}

public sealed class ApprovalViewModel : ObservableObject
{
    public ApprovalViewModel(JsonObject data, Func<string, bool, Task> decide, Action<Exception> error)
    {
        Id = data.Text("id"); RunId = data.Text("runId"); Tool = data.Text("tool"); Arguments = data["arguments"].Pretty();
        Approve = new(() => decide(Id, true), onError: error);
        Decline = new(() => decide(Id, false), onError: error);
    }
    public string Id { get; }
    public string RunId { get; }
    public string Tool { get; }
    public string Arguments { get; }
    public AsyncCommand Approve { get; }
    public AsyncCommand Decline { get; }
}

public sealed class NavigationItem(string key, string icon, UiText text)
{
    public string Key { get; } = key;
    public string Icon { get; } = icon;
    public string Label => text[Key];
}

public sealed record GuideTopic(string Id, string Title, string Category, string Summary, string SearchText)
{
    public static GuideTopic From(JsonNode? value) => new(value.Text("id"), value.Text("title"), value.Text("category"), value.Text("summary"), value.Text("searchText"));
}

public sealed record MediaItem(string Title, string Url, string Thumbnail, string Source, string License, string LicenseUrl, string Attribution, string Base64 = "", string RevisedPrompt = "")
{
    public static MediaItem From(JsonNode? value) => new(value.Text("title"), value.Text("url"), value.Text("thumbnail"), value.Text("sourceUrl", value.Text("source")), value.Text("license"), value.Text("licenseUrl"), value.Text("attribution"), value.Text("base64"), value.Text("revisedPrompt"));
}

public sealed class SelectableService(string key, string name) : ObservableObject
{
    private bool _selected;
    private string _access = "read";
    public string Key { get; } = key;
    public string Name { get; } = name;
    public bool Selected { get => _selected; set => Set(ref _selected, value); }
    public string Access { get => _access; set => Set(ref _access, value == "read-write" ? "read-write" : "read"); }
}
