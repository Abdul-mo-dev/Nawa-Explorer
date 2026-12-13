using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Channels;
using Nawa.Core.Contracts;

namespace Nawa.Cli;

public static class CliRunner
{
    public const string Help = """
        Nawa native C# command line

        nawa info|read|extract|check <file> [--json]
        nawa extract <file> [--language auto|installed-language-tag] [--json]
        nawa docs|sheet|slides|pdf read|check <file> [--json]
        nawa pdf objects <file> --page <one-based-page> [--expected-file-revision <sha256>] [--json]
        nawa sheet trace <file> --sheet <worksheet-id> --cell <A1-address> [--direction precedents|dependents] [--expected-file-revision <sha256>] [--json]
        nawa guide <docs|sheets|slides|pdf|markdown|html|text> [--json]
        nawa create --type <kind> --out <new-file> [--content <text> | --from <text-file>] [--ops <json-file|inline-json|->]
        nawa apply <file> --ops <json-file|inline-json|-> [--dry-run] [--out <copy>] [--overwrite] [--expected-file-revision <sha256>]
        nawa docs|sheet|slides|pdf apply <file> --ops <json-file|inline-json|-> [--dry-run] [--out <copy>]
        nawa export <file> --out <new-file> [--format pdf|txt|csv|tsv|docx|xlsx|pptx] [--sheet <worksheet-id-or-name>] [--formulas] [--ocr --language <installed-language-tag>]
        nawa docs|sheet|slides|pdf export <file> --out <new-file> [--format <format>] [--sheet <worksheet-id-or-name>]
        nawa mailmerge import <csv|tsv|xlsx> [--sheet <worksheet-name>] [--delimiter <character>] [--json]
        nawa mailmerge preview <word-template> --record <json-file|inline-json|-> [--expected-file-revision <sha256>] [--json]
        nawa mailmerge export <word-template> --records <json-file|inline-json|-> --out <new.docx|new.zip> --expected-file-revision <sha256> [--mode combined|archive]
        nawa api <application.method> [--args <json-file|inline-json|->] [--profile <directory>] [--json]
        nawa chat <message> [--model <profile-id>] [--conversation <id>] [--workspace <directory>] [--skills <id,id>] [--reasoning <default|off|low|medium|high>] [--profile <directory>] [--json]
        nawa analytics <catalog|dataset|query|statistics|sql|previewImport|import|export|remove> [--args <json>] [--profile <directory>] [--json]
        nawa mcp [--root <directory>]... [--allow-write] [--profile <directory>]

        Document commands use the same native engines as the desktop, with no Node, npm, Rust, Office or browser process.
        Operation JSON is [{"operation":"name","args":{...}}]; guide is the current operation catalog.
        Creation and operation batches publish only after all operations succeed. Check reports parser/hash checks, not visual fidelity.
        MCP is stdio (2025-11-25 and compatible older revisions). It defaults to the current directory and read-only tools.
        --allow-write grants MCP writes inside --root directories; it is a process-startup grant, not an argument a tool can change.
        A --profile enables reviewed analytics tools in MCP. Profile commands exclusively lock that profile; close the desktop first.
        analytics import accepts {source:{path,...previewOptions},review:{sourceHash,reviewed:true,grain,columns,...}} and checks the reviewed hash before committing.
        On Linux/macOS the encrypted profile vault needs NAWA_VAULT_PASSWORD, or a hidden prompt in an interactive terminal.
        Agent actions still use explicit per-action approvals. Redirected input denies them. Ctrl+C stops active work.
        api calls are trusted local-user application operations; API access is not exposed as an unrestricted MCP tool.
        The native CLI does not control unsaved GUI tabs, install other agents, run an HTTP server, or silently emulate unsupported conversions.
        """;

    public static async Task<int> RunAsync(string[] argv, TextReader input, TextWriter output, TextWriter diagnostics, bool interactive = false, CancellationToken ct = default)
    {
        var isMcp = argv.FirstOrDefault() == "mcp";
        var json = argv.Contains("--json", StringComparer.Ordinal);
        try
        {
            var arguments = Arguments.Parse(argv); json = arguments.Flag("json");
            if (arguments.Flag("version")) { var version = typeof(CliRunner).Assembly.GetName().Version?.ToString(3); await output.WriteLineAsync(json ? new JsonObject { ["status"] = "ok", ["version"] = version }.ToJsonString() : "nawa native " + version); return 0; }
            if (arguments.Flag("help") || arguments.Positionals.Count == 0 || arguments.Positionals[0] == "help") { await output.WriteLineAsync(Help); return 0; }
            var command = arguments.Positionals[0]; isMcp = command == "mcp";
            if (isMcp)
            {
                arguments.Allow("root", "allow-write", "profile"); arguments.ExpectPositionals(1);
                var roots = arguments.Values("root");
                if (roots.Count == 0) roots = [Environment.CurrentDirectory];
                await using var runtime = arguments.Value("profile") is { } profile ? await CliProfile.OpenAsync(profile, diagnostics, interactive: false, ct) : null;
                var host = new NativeToolHost(new PathPolicy(roots, arguments.Flag("allow-write")), runtime?.Application);
                await new McpStdioServer(host).RunAsync(input, output, ct); return 0;
            }
            if (command is "api" or "chat" or "analytics")
            {
                if (command == "chat") arguments.Allow("profile", "model", "conversation", "workspace", "skills", "reasoning");
                else arguments.Allow("args", "profile");
                arguments.ExpectPositionals(2);
                await using var runtime = await CliProfile.OpenAsync(arguments.Value("profile"), diagnostics, interactive, ct);
                JsonNode? detail;
                if (command == "chat")
                {
                    arguments.ExpectPositionals(2); var request = new JsonObject { ["message"] = arguments.Positionals[1] };
                    if (arguments.Value("model") is { } model) request["modelId"] = model;
                    if (arguments.Value("conversation") is { } conversation) request["conversationId"] = conversation;
                    if (arguments.Value("workspace") is { } workspace) { request["workspacePath"] = Path.GetFullPath(workspace); request["mode"] = "workspace"; }
                    var options = new JsonObject();
                    if (arguments.Value("reasoning") is { } reasoning) options["reasoning"] = reasoning;
                    if (arguments.Value("skills") is { } skills) options["skillIds"] = new JsonArray(skills.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(x => (JsonNode?)JsonValue.Create(x)).ToArray());
                    if (options.Count > 0) request["options"] = options;
                    detail = await WithApprovalsAsync(runtime.Application, () => ChatAsync(runtime.Application, request, json ? diagnostics : output, ct), input, diagnostics, interactive, ct);
                }
                else
                {
                    arguments.ExpectPositionals(2);
                    var method = command == "analytics" ? "analytics." + arguments.Positionals[1] : arguments.Positionals[1];
                    var payload = arguments.Value("args") is { } value ? await JsonInputAsync(value, input, ct) as JsonObject ?? throw new ArgumentException("--args must be a JSON object.") : new JsonObject();
                    if (method.StartsWith("chat.", StringComparison.Ordinal) && method == "chat.send") throw new ArgumentException("Use nawa chat to wait for completion and handle tool approvals.");
                    if (method == "analytics.commitImport") throw new ArgumentException("Preview IDs belong to one live process. For a separate terminal command use analytics import with source and reviewed schema/hash, or use previewImport/commitImport in one MCP session.");
                    detail = await WithApprovalsAsync(runtime.Application, () => method == "analytics.import" ? ReviewedAnalyticsImport.RunAsync(runtime.Application, payload, ct) : runtime.Application.InvokeAsync(method, payload, ct), input, diagnostics, interactive && arguments.Value("args") != "-", ct);
                }
                await PrintAsync(output, command, detail, json); return 0;
            }
            var name = command; var argumentIndex = 1;
            if (command is "docs" or "sheet" or "slides" or "pdf" or "mailmerge")
            {
                if (arguments.Positionals.Count < 2) throw new ArgumentException("Choose read, apply, check, or export.");
                name += "_" + arguments.Positionals[1]; argumentIndex++;
            }
            if (name == "create") arguments.Allow("out", "ops", "content", "from", "type", "title", "root");
            else if (name == "apply" || name.EndsWith("_apply", StringComparison.Ordinal)) arguments.Allow("out", "ops", "dry-run", "overwrite", "expected-file-revision", "root");
            else if (name == "mailmerge_import") arguments.Allow("sheet", "delimiter", "root");
            else if (name == "mailmerge_preview") arguments.Allow("record", "expected-file-revision", "root");
            else if (name == "mailmerge_export") arguments.Allow("records", "out", "mode", "expected-file-revision", "root");
            else if (name == "export" || name.EndsWith("_export", StringComparison.Ordinal)) arguments.Allow("out", "format", "sheet", "formulas", "ocr", "language", "expected-file-revision", "root");
            else if (name == "pdf_objects") arguments.Allow("page", "expected-file-revision", "root");
            else if (name == "sheet_trace") arguments.Allow("sheet", "cell", "direction", "expected-file-revision", "root");
            else if (name == "extract") arguments.Allow("language", "root");
            else arguments.Allow("root");
            var payloadArgs = new JsonObject();
            if (name == "guide") { arguments.ExpectPositionals(2); payloadArgs["kind"] = arguments.Positionals[1]; }
            else if (name == "create")
            {
                arguments.ExpectPositionals(1); payloadArgs["kind"] = arguments.Require("type"); payloadArgs["path"] = arguments.Require("out");
                if (arguments.Value("content") is not null && arguments.Value("from") is not null) throw new ArgumentException("Choose either --content or --from.");
                payloadArgs["content"] = arguments.Value("from") is { } from ? await ReadTextAsync(from, ct) : arguments.Value("content") ?? "";
                if (arguments.Value("title") is { } title) payloadArgs["title"] = title;
                if (arguments.Value("ops") is { } operations) payloadArgs["ops"] = Operations(await JsonInputAsync(operations, input, ct));
            }
            else
            {
                arguments.ExpectPositionals(argumentIndex + 1); payloadArgs["path"] = arguments.Positionals[argumentIndex];
                if (name == "extract" && arguments.Value("language") is { } ocrLanguage) payloadArgs["language"] = ocrLanguage;
                if (name == "sheet_trace")
                {
                    payloadArgs["sheetId"] = arguments.Require("sheet"); payloadArgs["address"] = arguments.Require("cell");
                    if (arguments.Value("direction") is { } direction) payloadArgs["direction"] = direction;
                    if (arguments.Value("expected-file-revision") is { } expected) payloadArgs["expectedFileRevision"] = expected;
                }
                if (name == "pdf_objects")
                {
                    if (!int.TryParse(arguments.Require("page"), out var page) || page < 1) throw new ArgumentException("--page must be a positive one-based page number.");
                    payloadArgs["page"] = page;
                    if (arguments.Value("expected-file-revision") is { } expected) payloadArgs["expectedFileRevision"] = expected;
                }
                if (name == "apply" || name.EndsWith("_apply", StringComparison.Ordinal))
                {
                    payloadArgs["ops"] = Operations(await JsonInputAsync(arguments.Require("ops"), input, ct));
                    payloadArgs["dryRun"] = arguments.Flag("dry-run"); payloadArgs["overwrite"] = arguments.Flag("overwrite");
                    if (arguments.Value("out") is { } destination) payloadArgs["out"] = destination;
                    if (arguments.Value("expected-file-revision") is { } expected) payloadArgs["expectedFileRevision"] = expected;
                }
                else if (name == "mailmerge_import")
                {
                    if (arguments.Value("sheet") is { } sheet) payloadArgs["sheet"] = sheet;
                    if (arguments.Value("delimiter") is { } delimiter) payloadArgs["delimiter"] = delimiter;
                }
                else if (name == "mailmerge_preview")
                {
                    payloadArgs["record"] = await JsonInputAsync(arguments.Require("record"), input, ct) as JsonObject ?? throw new ArgumentException("--record must be one JSON recipient object.");
                    if (arguments.Value("expected-file-revision") is { } expected) payloadArgs["expectedFileRevision"] = expected;
                }
                else if (name == "mailmerge_export")
                {
                    payloadArgs["records"] = await JsonInputAsync(arguments.Require("records"), input, ct) as JsonArray ?? throw new ArgumentException("--records must be a JSON array of recipients.");
                    payloadArgs["out"] = arguments.Require("out"); payloadArgs["expectedFileRevision"] = arguments.Require("expected-file-revision");
                    if (arguments.Value("mode") is { } mode) payloadArgs["mode"] = mode;
                }
                else if (name == "export" || name.EndsWith("_export", StringComparison.Ordinal))
                {
                    payloadArgs["out"] = arguments.Require("out");
                    if (arguments.Value("format") is { } format) payloadArgs["format"] = format;
                    if (arguments.Value("sheet") is { } sheet) payloadArgs["sheetId"] = sheet;
                    if (arguments.Flag("formulas")) payloadArgs["formulas"] = true;
                    if (arguments.Flag("ocr")) payloadArgs["ocr"] = true;
                    if (arguments.Value("language") is { } language) payloadArgs["language"] = language;
                    if (arguments.Value("expected-file-revision") is { } expected) payloadArgs["expectedFileRevision"] = expected;
                }
            }
            var toolHost = new NativeToolHost(new PathPolicy(arguments.Values("root"), allowWrite: true));
            var result = await toolHost.InvokeAsync(name, payloadArgs, ct);
            await PrintAsync(output, command, result, json); return 0;
        }
        catch (Exception error)
        {
            if (error is OutOfMemoryException or StackOverflowException) throw;
            if (json && !isMcp) await output.WriteLineAsync(CliErrors.Describe(error).ToJsonString());
            else await diagnostics.WriteLineAsync(error.Message);
            return CliErrors.ExitCode(error);
        }
    }

    private static async Task<JsonNode?> ChatAsync(INawaApi api, JsonObject args, TextWriter output, CancellationToken ct)
    {
        var events = Channel.CreateUnbounded<NawaEvent>(new UnboundedChannelOptions { SingleReader = true, SingleWriter = false });
        void Event(NawaEvent item) { if (item.Type.StartsWith("chat.", StringComparison.Ordinal)) events.Writer.TryWrite(item); }
        api.Event += Event; string? runId = null;
        try
        {
            var started = await api.InvokeAsync("chat.send", args, ct) ?? throw new InvalidOperationException("The agent did not start."); runId = started["runId"]!.GetValue<string>();
            await foreach (var item in events.Reader.ReadAllAsync(ct))
            {
                if (item.Data?["runId"]?.GetValue<string>() != runId) continue;
                if (item.Type == "chat.delta") { await output.WriteAsync(item.Data?["text"]?.GetValue<string>() ?? ""); await output.FlushAsync(); }
                if (item.Type == "chat.error") await output.WriteLineAsync(item.Data?["error"]?.GetValue<string>());
                if (item.Type == "chat.completed")
                {
                    await output.WriteLineAsync(); var result = (JsonObject)item.Data!.DeepClone();
                    result["conversation"] = await api.InvokeAsync("conversations.get", new JsonObject { ["id"] = started["conversationId"]!.DeepClone() }, ct);
                    if (result.Text("status") is "failed" or "cancelled") throw new InvalidOperationException("The agent run ended with status " + result.Text("status") + ". Its conversation and completed action receipts were retained.");
                    return result;
                }
            }
            throw new InvalidOperationException("The agent event stream ended before completion.");
        }
        finally
        {
            api.Event -= Event;
            if (runId is not null && ct.IsCancellationRequested) await api.InvokeAsync("chat.cancel", new JsonObject { ["runId"] = runId }, CancellationToken.None);
        }
    }

    private static async Task<JsonNode?> WithApprovalsAsync(INawaApi api, Func<Task<JsonNode?>> action, TextReader input, TextWriter diagnostics, bool interactive, CancellationToken ct)
    {
        var pending = Channel.CreateUnbounded<JsonObject>();
        void Event(NawaEvent item) { if (item.Type == "approval.requested" && item.Data is JsonObject approval) pending.Writer.TryWrite((JsonObject)approval.DeepClone()); }
        api.Event += Event;
        try
        {
            var operation = action(); var next = pending.Reader.ReadAsync(ct).AsTask();
            while (!operation.IsCompleted)
            {
                if (await Task.WhenAny(operation, next) == operation) break;
                var approval = await next; var allowed = false;
                await diagnostics.WriteLineAsync("Review " + approval.Text("tool") + ": " + approval["arguments"]?.ToJsonString());
                await diagnostics.WriteLineAsync(approval.Text("reason"));
                if (interactive)
                {
                    await diagnostics.WriteAsync("Approve this exact action? [y/N] "); await diagnostics.FlushAsync();
                    var answer = await input.ReadLineAsync(ct); allowed = answer?.Trim().Equals("y", StringComparison.OrdinalIgnoreCase) == true || answer?.Trim().Equals("yes", StringComparison.OrdinalIgnoreCase) == true;
                }
                else await diagnostics.WriteLineAsync("Denied: this invocation has no interactive approval input.");
                await api.InvokeAsync("approvals.decide", new JsonObject { ["id"] = approval["id"]!.DeepClone(), ["approved"] = allowed }, ct);
                next = pending.Reader.ReadAsync(ct).AsTask();
            }
            return await operation;
        }
        finally { api.Event -= Event; pending.Writer.TryComplete(); }
    }

    private static JsonArray Operations(JsonNode? node) => node as JsonArray ?? (node as JsonObject)?["ops"] as JsonArray ?? throw new ArgumentException("Operation input must be an array or an object containing ops.");
    private static async Task<JsonNode?> JsonInputAsync(string value, TextReader input, CancellationToken ct)
    {
        string content;
        if (value == "-")
        {
            var buffer = new char[4096]; var builder = new StringBuilder(); int count;
            while ((count = await input.ReadAsync(buffer.AsMemory(), ct)) > 0) { if (builder.Length + count > 2 * 1024 * 1024) throw new ArgumentException("JSON input exceeds 2 MiB."); builder.Append(buffer.AsSpan(0, count)); }
            content = builder.ToString();
        }
        else content = value.TrimStart().StartsWith('{') || value.TrimStart().StartsWith('[') ? value : await ReadTextAsync(value, ct);
        if (content.Length > 2 * 1024 * 1024) throw new ArgumentException("JSON input exceeds 2 MiB.");
        return JsonNode.Parse(content, documentOptions: new JsonDocumentOptions { MaxDepth = 64 });
    }
    private static async Task<string> ReadTextAsync(string path, CancellationToken ct)
    {
        using var input = new StreamReader(new FileStream(Path.GetFullPath(path), FileMode.Open, FileAccess.Read, FileShare.Read), new UTF8Encoding(false, true), detectEncodingFromByteOrderMarks: true);
        if (input.BaseStream.Length > 2 * 1024 * 1024) throw new ArgumentException("Text/JSON input exceeds 2 MiB.");
        var buffer = new char[4096]; var result = new StringBuilder(); int count;
        while ((count = await input.ReadAsync(buffer.AsMemory(), ct)) > 0) { if (result.Length + count > 2 * 1024 * 1024) throw new ArgumentException("Text input grew beyond 2 MiB."); result.Append(buffer.AsSpan(0, count)); }
        return result.ToString();
    }
    private static Task PrintAsync(TextWriter output, string command, JsonNode? detail, bool json)
    {
        var envelope = new JsonObject { ["status"] = "ok", ["command"] = command, ["summary"] = "Completed native " + command + ".", ["detail"] = detail };
        if (detail is JsonObject obj && obj.Text("path") is { } path) envelope["output_path"] = path;
        return output.WriteLineAsync(json ? envelope.ToJsonString() : envelope["summary"]!.GetValue<string>() + Environment.NewLine + detail?.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
    }

    private sealed class Arguments
    {
        private static readonly HashSet<string> BooleanNames = ["json", "help", "version", "allow-write", "dry-run", "overwrite", "formulas", "ocr"];
        private static readonly HashSet<string> ValueNames = ["root", "profile", "out", "ops", "content", "from", "type", "title", "expected-file-revision", "args", "model", "conversation", "workspace", "skills", "reasoning", "format", "sheet", "cell", "direction", "page", "language", "record", "records", "mode", "delimiter"];
        private readonly Dictionary<string, List<string>> values = new(StringComparer.Ordinal);
        public List<string> Positionals { get; } = [];
        public bool Flag(string name) => Value(name) == "true";
        public string? Value(string name) => values.TryGetValue(name, out var list) ? list[^1] : null;
        public IReadOnlyList<string> Values(string name) => values.TryGetValue(name, out var list) ? list : [];
        public string Require(string name) => Value(name) ?? throw new ArgumentException("--" + name + " is required.");
        public void Allow(params string[] names)
        {
            var allowed = names.Concat(["json", "help", "version"]).ToHashSet(StringComparer.Ordinal);
            foreach (var key in values.Keys) if (!allowed.Contains(key)) throw new ArgumentException("This command does not accept --" + key + ".");
        }
        public void ExpectPositionals(int count) { if (Positionals.Count != count) throw new ArgumentException("Unexpected or missing command arguments. Run nawa help for usage."); }
        public static Arguments Parse(string[] args)
        {
            var result = new Arguments(); var literal = false;
            for (var index = 0; index < args.Length; index++)
            {
                var argument = args[index];
                if (literal || !argument.StartsWith("--", StringComparison.Ordinal)) { result.Positionals.Add(argument); continue; }
                if (argument == "--") { literal = true; continue; }
                var split = argument[2..].Split('=', 2); var name = split[0]; string value;
                if (BooleanNames.Contains(name)) { value = split.Length == 1 ? "true" : split[1]; if (value is not ("true" or "false")) throw new ArgumentException("--" + name + " expects true or false."); }
                else if (ValueNames.Contains(name))
                {
                    value = split.Length == 2 ? split[1] : index + 1 < args.Length && !args[index + 1].StartsWith("--", StringComparison.Ordinal) ? args[++index] : throw new ArgumentException("--" + name + " requires a value.");
                    if (value.Length == 0) throw new ArgumentException("--" + name + " requires a nonempty value.");
                }
                else throw new ArgumentException("Unknown option --" + name + ".");
                if (!result.values.TryGetValue(name, out var list)) result.values[name] = list = [];
                else if (name != "root") throw new ArgumentException("--" + name + " was supplied more than once.");
                list.Add(value);
            }
            return result;
        }
    }
}
