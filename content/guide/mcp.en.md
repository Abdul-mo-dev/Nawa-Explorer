# MCP integrations

MCP connects the Nawa agent to tools supplied by another application or service. Configure these connections in **Settings → Integrations → MCP servers**. Use **Connections** for the built-in Gmail, Drive and Microsoft account integrations; use MCP when a separate server provides the tools you need.

## Add a server

Choose **Add server**, give it a recognizable name and select its transport. Keep **Enabled** selected while you want the server's tools available.

Changes in this native settings form are drafts. Choose **Save** before discovering tools; **Discard changes** keeps the saved server configuration. Changing tabs or closing the window asks about unsaved edits.

| Transport | Fields | When to use it |
| --- | --- | --- |
| `stdio` — Standard input/output | Command, arguments, environment variables | A locally installed program that communicates through its input and output streams |
| `http` — Streamable HTTP | URL, optional bearer token | A service exposing a Streamable HTTP MCP endpoint |

For a local server, enter its installed executable or command. Add **one argument per line**, following that server's instructions. A native executable can run directly; a .NET server distributed as a DLL can use `dotnet` as its command and the DLL path as its first argument. Any additional runtime required by a server is installed separately for that server. Nawa's own UI, MCP client and agent are implemented in C#/.NET.

Put required environment values on separate `NAME=value` lines. Values are stored as protected credentials. When you reopen the form, Nawa shows saved variable names, not their secret values. Leaving the field untouched preserves the saved variables. Use **Clear stored environment variables** when you intend to remove them. Do not put secret values into the display name or command arguments.

For HTTP, use the complete MCP endpoint provided by the service, including its path. Enter a bearer token only when required. A blank token field while editing preserves the existing token. This form does not perform an MCP server's OAuth sign-in, and a legacy SSE URL is not interchangeable with a Streamable HTTP endpoint.

Save the configuration, then choose **Discover tools** on its card. Nawa connects, initializes the server and shows the tool names and descriptions it returns. For a local server, connecting starts the configured program. Install and enable only servers you intend to run; per-tool approval does not sandbox the server process.

## Use the tools in chat

Select an enabled model that supports tools and start a request describing the result you want. Enabled servers are discovered when a new agent run begins. If you add or edit a server during a run, use it in the next run.

Every MCP tool call displays an approval, including tools described by the server as read-only. Review the server/tool identity and the exact arguments. **Approve this action** permits that call. **Decline** returns a denial to the agent, which can explain or choose a different approach. Approval applies to the captured call; it is not a permanent permission for the server.

Tool outputs appear in expandable activity entries in the conversation and are supplied to the selected model. A tool's success message should describe the actual result. For an uncertain external write, inspect that service before repeating the request.

## Edit, disable or remove

Use **Edit** to change the transport or configuration, then save and discover tools again. Disable a server to stop offering its tools to future runs while keeping its configuration. Deleting a server removes the configuration and protected credentials and closes Nawa's client connection. Avoid changing a server while it has an operation in progress.

If discovery fails, check the program is installed, arguments and environment match its documentation, the HTTP endpoint accepts Streamable HTTP, and credentials are current. Local servers must reserve standard output for MCP messages; ordinary diagnostic logs belong on standard error. Remote servers can have their own availability, rate and permission limits.

These settings expose server **tools** to the agent. They do not provide a general browser for MCP resources or prompts. For built-in cloud account setup, see [Connected accounts](help://connections). For reviewing actions, see [The general agent](help://general-agent).

## Expose Nawa to another application

The native `nawa mcp` command also provides a **stdio MCP server**. Configure the other application's command as the published `nawa` executable, with arguments on separate lines:

```text
mcp
--root
C:\Work
```

Use a real folder on your platform. Without `--root`, the process's current directory is the only granted root. Add more `--root` arguments for explicit additional folders. Roots are pinned to their physical locations; paths escaping through links or a redirected root are rejected.

The server offers document info/read/extract/check/guide tools and operation-guide resources. Native extraction includes available paragraph, sheet/row, slide, page and OCR metadata. **Read-only is the default.** Add `--allow-write` only when the calling application should be able to create, edit or export within those roots. It is a startup permission; clients cannot enable writes in tool arguments. Create/export use new output paths. Apply validates a whole operation batch in memory before saving, and supports dry-run and a reviewed source hash.

Add `--profile` to enable reviewed analytics tools. The profile is locked exclusively, so close a desktop using the same profile. Analytical source paths and export destinations must also be within granted roots. Review an import's sample, columns, source hash and grain before committing its preview in the same running server session.

The server negotiates MCP 2025-11-25 and compatible 2025-06-18, 2025-03-26 and 2024-11-05 clients. It supports tool-call cancellation and shuts down on input closure. Requests are bounded to 2 MiB, outputs to 16 MiB, with at most 16 concurrent requests and a five-minute request timeout. Standard output is reserved for MCP JSON messages; diagnostic errors use standard error.

This server does not expose unrestricted application APIs, a network HTTP endpoint, or control over unsaved tabs in another desktop process. A granted mutation can still change real files: use the calling application's approval policy before sending it. See [Native CLI](cli) for terminal commands and profile requirements.
