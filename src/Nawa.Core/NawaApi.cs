using System.Text.Json.Nodes;
using Nawa.Core.Contracts;

namespace Nawa.Core;

public sealed class NawaApi : INawaApi
{
    private int stopping;
    private readonly IReadOnlyList<INawaModule> modules;
    private readonly IConversationStore conversations;
    private readonly INativeHost native;
    private readonly NawaEventBus events;
    private readonly NawaEnvironment environment;
    private readonly INawaAccessPolicy? accessPolicy;
    public NawaApi(IEnumerable<INawaModule> modules, IConversationStore conversations, INativeHost native, NawaEventBus events, NawaEnvironment environment, INawaAccessPolicy? accessPolicy = null)
    { this.modules = modules.ToArray(); this.conversations = conversations; this.native = native; this.events = events; this.environment = environment; this.accessPolicy = accessPolicy; }
    public event Action<NawaEvent>? Event { add => events.Published += value; remove => events.Published -= value; }
    public async Task<JsonNode?> InvokeAsync(string method, JsonObject? args = null, CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref stopping) != 0,this);
        if (string.IsNullOrWhiteSpace(method)) throw new ArgumentException("An application operation is required.",nameof(method));
        ct.ThrowIfCancellationRequested();
        args ??= new();
        if (accessPolicy is not null) args = accessPolicy.PrepareOperation(method, args);
        foreach (var module in modules) if (module.CanHandle(method)) return await module.InvokeAsync(method, args, ct);
        switch (method)
        {
            case "conversations.list": return await conversations.ListAsync(ct);
            case "conversations.create": return await conversations.CreateAsync(args.Text("title") ?? "New conversation", args.Text("mode") ?? "agent", args.Text("workspaceId"), ct);
            case "conversations.get": return await conversations.GetAsync(args.Required("id"), ct);
            case "conversations.update": await conversations.UpdateAsync(args.Required("id"), args["patch"] as JsonObject ?? args, ct); events.Publish("conversations.changed"); return JsonValue.Create(true);
            case "conversations.delete": await conversations.DeleteAsync(args.Required("id"), ct); events.Publish("conversations.changed"); return JsonValue.Create(true);
            case "dialogs.open": return await native.InvokeAsync("dialog.open", args, ct);
            case "dialogs.folder": args["properties"] = new JsonArray("openDirectory"); return await native.InvokeAsync("dialog.open", args, ct);
            case "dialogs.save": return await native.InvokeAsync("dialog.save", args, ct);
            case "shell.reveal": return await native.InvokeAsync("shell.reveal", args, ct);
            case "shell.openExternal": return await native.InvokeAsync("shell.openExternal", args, ct);
            case "system.info": return new JsonObject { ["name"] = "Nawa", ["version"] = typeof(NawaApi).Assembly.GetName().Version?.ToString(3) ?? "1.0.0", ["runtime"] = System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription, ["platform"] = System.Runtime.InteropServices.RuntimeInformation.OSDescription, ["dataDirectory"] = environment.DataDirectory, ["languages"] = new JsonArray("en", "ja", "ar"), ["desktop"] = native.IsDesktop, ["agentRuntime"] = "Microsoft.Copilot.SDK 2.0.12", ["documentRuntime"] = "C#", ["externalRuntimes"] = new JsonArray("SDK-pinned Copilot runtime"), ["containmentSdk"] = "Microsoft.Mxc.Sdk 1.2.0" };
            default: throw new NotSupportedException($"Unknown Nawa operation: {method}");
        }
    }
    internal void BeginShutdown() => Interlocked.Exchange(ref stopping,1);
}
