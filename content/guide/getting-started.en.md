# Getting started

Nawa is a native desktop workspace for conversations, local files, visual document editing, connected services, searchable knowledge, and analytics. This guide describes the standalone Avalonia/C# edition. Word pages, spreadsheet grids, slide canvases, and PDF tools are native; each format guide explains its exact supported operations and fidelity limits.

## Set up your workspace

Open **Settings** from the navigation pane. Settings opens in the main content panel with seven sections; section drafts remain available when you navigate away and return. In **General**, choose English, Japanese, or Arabic and a light, dark, or system appearance, then select **Save**. Arabic changes the direction of the interface. It does not translate your files.

Open **AI models**, select **Add model**, and enter a name, API protocol, base URL, exact model identifier, and any API key. Choose only capabilities the model supports. Save the form and use **Test connection**. A chat-capable profile appears in the conversation composer; image and embedding profiles have their own settings.

Start in **Home** or **This PC**, or use **Pin a folder** to register a working directory. Files stay in their original location. The address/search row sits above the command bar. Single-click opens a file and its right chat sidebar; double-click opens a folder. Use Ctrl or Shift to select files for file operations. Use **New** for a folder or document. Folder tabs keep independent navigation history and view state. Each row has a separate source checkbox for the next folder-chat message, plus search-index and analytical-readiness status. **Index selected sources** uses the checked sources; **Index workspace** targets the registered workspace folder.

## Start a conversation

Open **Nawa Agent** in the navigation pane. Choose the model and either General agent or Workspace chat from the row above the message field. Workspace chat requires a working folder. Write a request, optionally attach files, and choose **Send message** or press Enter. Shift+Enter adds a new line; Ctrl+Enter also sends. Switching modes keeps each conversation’s draft.

Responses arrive progressively. One expandable activity summary above the current response shows what the agent is doing. When an action changes files or connected services, review the tool and arguments in the approval card. Choose **Approve this action** or **Decline**. Approval applies to that request, not to all future actions.

Use **Stop** or Esc in the composer to cancel further work. Actions already completed remain. If saving a result fails, use **Retry save**; do not repeat the task merely to save its receipt. See [General agent](general-agent).

## Work with documents and knowledge

Open files appear as tabs above the main page. Changing pages keeps each document session and its unsaved changes. Use the editor's supported native controls, then **Apply** when offered and **Save**. Closing a changed document offers Save, Discard, or Cancel. Read the format's guide before expecting Office layout fidelity.

Use **File chat** from an open document to ask about its current in-memory content. Open **Knowledge** in the navigation pane to index a workspace and search extracted passages. Model embeddings are optional; keyword search remains available. Indexes must be rebuilt after changing the embedding model or chunk settings.

## Next steps

**History** opens saved conversations. **Media** searches Openverse and generates images through a configured image provider. **Settings → Connections** links Gmail, Drive, Outlook, OneDrive, and Teams with explicitly granted services.

For the full layout, read [Navigation](home-screen), [Files](file-ops), and [Settings](settings-integrations). The guide follows the selected interface language and distinguishes supported native features from unavailable legacy capabilities.

## Analytics, indexing, and recovery

**Analytics** imports reviewed CSV/TSV/XLSX datasets, then provides filters, grouping, joins, statistics, read-only SQL, and reviewed-dataset export. Supported agent statistics operations also provide correlation and a simple regression slope/intercept; these have no separate controls on the Analytics page. The Knowledge index menu offers either the selected workspace or files chosen in a picker; chat attachment checkboxes are a different selection. **Recover unsaved documents** reviews stored drafts after interruption. See [Knowledge and analytics](knowledge-analytics) and [Tabs and windows](tabs-and-windows).
