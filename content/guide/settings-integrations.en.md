# Settings, media, skills, and profile import

Open Settings from the navigation pane or with Ctrl+,. Settings occupies the main content panel and has General, Connections, AI models, Search & media, Knowledge, Integrations, and About Nawa sections. Section changes retain drafts. Use Save or Discard changes; closing the application checks unsaved settings. Documents and conversations remain available in their tabs.

## MXC protection

In General, enable **MXC protection** to apply a captured policy to new agent tasks. Protection is initially disabled to preserve existing workflows. The setting controls the actual execution boundary, not just whether approval cards are shown.

The active workspace and selected files become read grants. Add explicit read-only or writable folders as needed. Denied folders take precedence, and Nawa's credentials, approval records and runtime profile remain inaccessible through agent file tools. A write still requires its normal approval; approving a tool does not expand its filesystem grants. Commands and stdio MCP servers run through the real MXC backend: ProcessContainer on Windows, Bubblewrap on Linux, and Seatbelt on supported macOS hosts. C# host tools independently enforce the same file/network policy.

Choose blocked or allowed network access for agent tools. Allowed access includes local-network destinations. The explicitly configured model API is a separate host connection, so it remains usable while tool networking is blocked. This does not sandbox the entire desktop application or the administrator-managed local model server.

Set the command deadline and UTF-8 output limit. The limit applies separately to stdout, stderr and each MCP response. Desktop/clipboard isolation is requested on Windows and macOS; the Linux backend does not support that policy. The selected process API does not expose CPU or memory quotas; those are not claimed by this setting. **Check availability** inspects the native backend, while **Save and test isolation** saves the settings and attempts a contained no-network probe. A successful launch probe is not a complete filesystem/network escape test. If enabled protection cannot be enforced, the operation fails with a diagnostic; it never retries without containment. Changes apply to the next task.

## General

Choose English, Japanese, or Arabic; light, dark, or system appearance; the base chat font size; default save folder; and default chat model. **Background pattern** offers Arabesque, Floral, Lattice, and None. Save applies the pattern to the native chat decoration. The Explorer file browser keeps its neutral background, and the ornament is not inserted into documents or exports. Arabic changes the UI direction and guide language, not file contents.

Expand **Agent preferences** to edit instructions and tool-round limits. Agent instructions guide new C# agent runs. Maximum tool rounds bounds their tool loop. These preferences do not grant unsupported model features or bypass per-action approvals. The selected composer still identifies the model used for its task.

## Connections and models

Connections holds Google/Microsoft application registration and connected accounts. Save the client registration, choose services and read or read/write access, then connect through the system browser. Inspect the granted services and actual account status. Use reconnect after access changes; cancel a pending sign-in when no longer needed. See [Connections](connections).

AI models manages named profiles, protocols, identifiers, credentials, capabilities, limits, reasoning settings, embeddings, and optional local runtime commands. Save before Test connection. Blank saved-secret fields retain stored credentials. An image-only or embedding-only profile does not appear as a chat model. See [AI models](ai-models) and [Local models](local-models).

## Search & media settings

Choose the default image profile in this section; it is stored as `imageModelId`. The enabled profile must have Generate images capability and support the OpenAI-compatible `/images/generations` endpoint at its saved base URL. Requests with references require compatible `/images/edits` support. Native chat protocol support alone does not provide an image API.

The main Search & media page has two tabs. Search media queries Openverse for images or audio, displays available preview/source/license/attribution, and offers Save and Open externally. Open externally opens the publisher's source page when one is available. To play an audio file, save it and use an appropriate player on your computer. Check the source's terms before reuse.

Generate images accepts a prompt, image model, and size. You can choose up to four local PNG, JPEG, or WebP reference images, each no larger than 16 MB. Remove a reference before adding a replacement if the limit is reached. Reference requests upload actual image data as multipart content to `/images/edits`; requests without references use `/images/generations`.

Transparent background requests send `background=transparent`. The selected provider/model determines whether it supports the parameter and actually returns transparency. Inspect the result before using it as a cutout. Sizes, edits, quality, costs, and account access are provider-dependent. Save writes the generated image to a chosen path.

## Knowledge

Choose **Native** or **MyAgent** as the knowledge backend. Native indexing works with keywords alone; an enabled embedding profile adds semantic retrieval. Set chunk size, overlap, result count and the OCR language (`auto` or one installed Windows language tag), then save. Reindex affected files after changing the embedding model/revision, chunking or OCR language.

For MyAgent, enter its server URL and API key, timeout and, when needed, explicit remote-service access. Remote service URLs require HTTPS. A local loopback service may use HTTP. The server must expose compatible roots, indexing, search and document-tool endpoints, and its allowed roots must contain your selected workspace files. **Save** and **Test** before indexing. The key is kept in protected storage and is not included in chat or diagnostics; changing the endpoint does not send the old endpoint's key to the new one.

The main Knowledge page owns the source inventory, whole-workspace or selected-file indexing, Stop, Search, Verify and index removal. Removing local records leaves original files and remote source data intact. See [Knowledge](knowledge-analytics).

## Integrations: MCP and skills

MCP uses a stdio command with one argument per line, or an HTTP server URL. Supply required environment variables or a bearer token, save, then Discover tools. Environment values remain hidden after saving; unchanged fields preserve them, and the explicit clear option removes them. See [MCP](mcp).

Add a local folder containing `SKILL.md`, or enter that file's path, then choose Add skill folder. Enabled skills are available in the composer’s **Task options**. Select up to four for each conversation; enabling a registration does not apply every skill to every task. Toggle enablement or remove a registration from its card. Removing it leaves the original source files. Installation does not automatically download every dependency mentioned by a skill; review its content first.

## Task settings and recovery

Per-conversation reasoning, project instructions, local-read policy and selected skills live together in **Task options** beside the chat composer. They are captured when a message starts. Global agent preferences remain in General; credentials and service registrations remain in their dedicated settings tabs.

**Recover documents** is available from the application menu and, after an interruption, at startup when drafts exist. Select what to restore or discard. Recovery uses separate bounded checkpoints of actual dirty documents and editor drafts, normally every 30 seconds. Restoring opens a draft without overwriting its source. Changed or imported originals require Save As. See [File chat](ai-panel).

## About Nawa and migration

About Nawa contains application information, expandable diagnostics, Copy diagnostics, and the data-folder command. Review private paths before sharing diagnostics.

To import a supported earlier profile, close the old application, select its folder, and Preview import. Read the databases, conversation counts, and compatibility notice. Import this profile asks for confirmation before copying supported records. The source is read-only during import; repeated imports skip records already imported.

Imported conversations are readable transcripts. Earlier hidden runtime context is not converted. Reconnect accounts, enter model credentials again, and rebuild knowledge indexes. This native edition uses its own profile and document engines. See [Install](install) and [History](conversation-history).
