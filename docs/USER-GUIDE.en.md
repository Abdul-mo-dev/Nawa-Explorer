# Nawa user guide — native C# edition

This complete manual contains all 26 English topics from Nawa's in-app guide. Start with [Install and run](#install) for source builds and the portable distribution, [Getting started](#getting-started) for daily use, or [CLI and automation](#cli) for command-line workflows. The documented features and limits describe the standalone .NET / Avalonia application.

## Contents

1. [Getting started](#getting-started)
2. [Navigation and the main window](#home-screen)
3. [Tabs, windows, and unsaved changes](#tabs-and-windows)
4. [Keyboard shortcuts](#shortcuts)
5. [Install and run the standalone edition](#install)
6. [Troubleshooting](#troubleshooting)
7. [Workspace chat](#workspace-chat)
8. [The general agent](#general-agent)
9. [File chat and document editing](#ai-panel)
10. [Conversation history](#conversation-history)
11. [Files and workspaces](#file-ops)
12. [Knowledge indexing, source verification and analytics](#knowledge-analytics)
13. [Word documents](#docs)
14. [Spreadsheets](#sheets)
15. [Presentations](#slides)
16. [PDF pages, forms, text, OCR and signatures](#pdf)
17. [Markdown: native block editing, source and PDF](#markdown)
18. [HTML: source, confined preview and PDF](#html)
19. [AI models](#ai-models)
20. [Local models](#local-models)
21. [Connected accounts](#connections)
22. [MCP integrations](#mcp)
23. [Settings, media, skills, and profile import](#settings-integrations)
24. [Text appearance and languages](#fonts)
25. [Browser use and HTML preview](#browser-access)
26. [Native command line and automation](#cli)

<a id="getting-started"></a>

## Getting started

Nawa is a native desktop workspace for conversations, local files, visual document editing, connected services, searchable knowledge, and analytics. This guide describes the standalone Avalonia/C# edition. Word pages, spreadsheet grids, slide canvases, and PDF tools are native; each format guide explains its exact supported operations and fidelity limits.

<a id="getting-started-section-1"></a>

### Set up your workspace

Open **Settings** from the navigation pane. Settings opens in the main content panel with seven sections; section drafts remain available when you navigate away and return. In **General**, choose English, Japanese, or Arabic and a light, dark, or system appearance, then select **Save**. Arabic changes the direction of the interface. It does not translate your files.

Open **AI models**, select **Add model**, and enter a name, API protocol, base URL, exact model identifier, and any API key. Choose only capabilities the model supports. Save the form and use **Test connection**. A chat-capable profile appears in the conversation composer; image and embedding profiles have their own settings.

Start in **Home** or **This PC**, or use **Pin a folder** to register a working directory. Files stay in their original location. The address/search row sits above the command bar. Single-click opens a file and its right chat sidebar; double-click opens a folder. Use Ctrl or Shift to select files for file operations. Use **New** for a folder or document. Folder tabs keep independent navigation history and view state. Each row has a separate source checkbox for the next folder-chat message, plus search-index and analytical-readiness status. **Index selected sources** uses the checked sources; **Index workspace** targets the registered workspace folder.

<a id="getting-started-section-2"></a>

### Start a conversation

Open **Nawa Agent** in the navigation pane. Choose the model and either General agent or Workspace chat from the row above the message field. Workspace chat requires a working folder. Write a request, optionally attach files, and choose **Send message** or press Enter. Shift+Enter adds a new line; Ctrl+Enter also sends. Switching modes keeps each conversation’s draft.

Responses arrive progressively. One expandable activity summary above the current response shows what the agent is doing. When an action changes files or connected services, review the tool and arguments in the approval card. Choose **Approve this action** or **Decline**. Approval applies to that request, not to all future actions.

Use **Stop** or Esc in the composer to cancel further work. Actions already completed remain. If saving a result fails, use **Retry save**; do not repeat the task merely to save its receipt. See [General agent](#general-agent).

<a id="getting-started-section-3"></a>

### Work with documents and knowledge

Open files appear as tabs above the main page. Changing pages keeps each document session and its unsaved changes. Use the editor's supported native controls, then **Apply** when offered and **Save**. Closing a changed document offers Save, Discard, or Cancel. Read the format's guide before expecting Office layout fidelity.

Use **File chat** from an open document to ask about its current in-memory content. Open **Knowledge** in the navigation pane to index a workspace and search extracted passages. Model embeddings are optional; keyword search remains available. Indexes must be rebuilt after changing the embedding model or chunk settings.

<a id="getting-started-section-4"></a>

### Next steps

**History** opens saved conversations. **Media** searches Openverse and generates images through a configured image provider. **Settings → Connections** links Gmail, Drive, Outlook, OneDrive, and Teams with explicitly granted services.

For the full layout, read [Navigation](#home-screen), [Files](#file-ops), and [Settings](#settings-integrations). The guide follows the selected interface language and distinguishes supported native features from unavailable legacy capabilities.

<a id="getting-started-section-5"></a>

### Analytics, indexing, and recovery

**Analytics** imports reviewed CSV/TSV/XLSX datasets, then provides filters, grouping, joins, statistics, read-only SQL, and reviewed-dataset export. Supported agent statistics operations also provide correlation and a simple regression slope/intercept; these have no separate controls on the Analytics page. The Knowledge index menu offers either the selected workspace or files chosen in a picker; chat attachment checkboxes are a different selection. **Recover unsaved documents** reviews stored drafts after interruption. See [Knowledge and analytics](#knowledge-analytics) and [Tabs and windows](#tabs-and-windows).

<a id="home-screen"></a>

## Navigation and the main window

Nawa uses the layout of the modern Windows 11 File Explorer: tabs at the top, an address and search row beneath them, a command bar, a navigation pane, the main content area, and a bottom status bar. The interface is native C#/Avalonia. Opening a document or a conversation keeps it inside this same window.

<a id="home-screen-section-1"></a>

### Tabs and navigation

Folder tabs keep their own location, Back/Forward history, search, sort order, and view. Use the plus button for another folder tab. Select a document tab to return to its native editor; a dot in its title indicates unsaved changes. Closing a changed document still offers Save, Discard, or Cancel. Closing the final tab follows the window's existing unsaved-work checks.

The address row contains Back, Forward, Up, Refresh, a folder breadcrumb, and a separate search field. Select an ancestor in the breadcrumb to go there, or edit the address to open an absolute local folder path. Search finds items in the current location; Knowledge remains the separate content-indexing feature. A new navigation action after going Back replaces that tab's Forward branch.

Click the empty area of the address field, or press Ctrl+L, to type a path. Its drop-down lists recent folder locations. Right-click a folder tab to duplicate or close it.

The navigation pane shows Home, This PC, familiar locations, pinned folders and Nawa tools. **Pin a folder** registers its location for quick access and knowledge indexing without moving its files. Use the collapse button or **View → Navigation pane** to switch between names with icons and a thin icon rail. The choice and expanded width are saved; tooltips identify collapsed destinations.

<a id="home-screen-section-2"></a>

### Command bar and file area

The command bar groups New, Cut, Copy, Paste, Rename, Delete, Sort, View, and additional actions. File actions use the selected item and the active folder. Unavailable actions are disabled. Cut/Copy/Paste transfers files within Nawa; the file clipboard is separate from Windows Explorer's system file clipboard.

The Details table shows individual source checkboxes, Name, Index status, Analysis readiness, Modified, Type and Size. Index and Analysis reflect actual index/dataset checks; hover for warnings. Name/date/type/size headings sort the rows. Single-click a supported file to open its editor and File chat; double-click a folder to navigate. Ctrl/Shift-click selects for file operations. Checkboxes only choose sources for the next workspace message and do not open files. Large icons also retains source selection. Optional file Details/Preview remains separate from the right chat sidebar.

<a id="home-screen-section-3"></a>

### Conversations and documents

**General Agent** uses the main panel. Workspace chat stays beside the actual opened directory, and File chat stays beside its editor. Drag the right divider to resize chat; its width is saved. Folder and file conversations keep independent drafts, models, sources and history. The composer shows the captured working folder or file. Tool activity remains in one expandable group, and **Jump to latest** returns to the newest message after scrolling up.

An open document retains its own format tools: paginated Word editing, a spreadsheet grid, a slide canvas, PDF pages, or a source editor. The Explorer command bar does not replace those tools. Save and tab-close behavior continue to protect unsaved work. See [Tabs and windows](#tabs-and-windows) and the format-specific guides.

<a id="home-screen-section-4"></a>

### Settings, tools, and feedback

Settings opens in the main content panel with its section tabs. Returning to another page or settings section preserves each draft. **Save** and **Discard changes** apply to the selected section. Closing the application asks how to handle remaining settings drafts. Local and remote model forms retain their independent changes.

Knowledge manages source indexes. Analytics provides reviewed CSV/TSV/XLSX datasets, filters, grouping, joins, statistics, read-only SQL, and export. Indexing a workspace is distinct from attaching a selected file to the next chat message. History continues saved conversations. Recovery reviews unsaved document drafts after interruption. See [Knowledge and analytics](#knowledge-analytics) and [General agent](#general-agent).

Errors and completion notices appear above the active content. Read them before retrying a mutation: a failed receipt save does not prove that the underlying action failed. The interface and guide support English, Japanese, and Arabic. Arabic changes layout direction; paths, API identifiers, and document contents retain their original form.

<a id="tabs-and-windows"></a>

## Tabs, windows, and unsaved changes

Nawa keeps files, document tabs, conversations, and Settings in one main desktop window. The editors use native controls and managed document sessions. Folder and file conversations open in a resizable right sidebar; General Agent occupies the main content panel.



<a id="tabs-and-windows-section-1"></a>

### Ribbon and automatic saving

File and Save/Undo/Redo/Print share the editor's tab row. Ctrl+F1 collapses commands, Ctrl+Alt+K switches full/compact density, and narrow tab/command rows scroll horizontally. The last density is remembered separately for each editor. Contextual tabs appear for the selected table, picture, shape or other supported object.

File → Auto save uses the ordinary guarded Save path after the configured idle interval. It saves existing editable files; it does not choose a destination for new/imported documents or apply separately reviewable staged content. A failed save preserves your work and pauses further automatic attempts until you toggle the setting again. Recovery copies remain separate from saving the original.

<a id="tabs-and-windows-section-2"></a>

### Folder tabs

Folder tabs are separate from editable document sessions. **New tab** or Ctrl+T opens another location tab. Each keeps its folder, Back/Forward history, search, sort order, view, and details-pane state. Use Ctrl+Tab or Ctrl+Shift+Tab to move through folder/document tabs, and Ctrl+W to close the active tab. Closing the final tab follows the window's unsaved-work checks. Folder history is navigation history; it is separate from the saved conversations in History.

<a id="tabs-and-windows-section-3"></a>

### Open and switch documents

Use **Open file**, Ctrl+O, or click a file once in Files. Use Ctrl or Shift when selecting files for an operation, and use the separate checkboxes to choose sources for the next folder-chat message. The document appears in the top tab row. Opening a file that is already open selects its existing session. Choose another tab to switch documents.

Moving to Agent, History, Knowledge, or the guide does not discard document changes. Each tab retains its in-memory content. The dot beside its title means the file has changed or contains an unapplied local edit.

<a id="tabs-and-windows-section-4"></a>

### Apply and save

Some native editors keep a local control draft until **Apply** or **Save**. Apply updates the managed document session; Save also writes the file. File chat applies local drafts before capturing the current document context.

Use **Save As** to choose another destination. If that destination already exists, Nawa asks before replacing it. A canceled save keeps the document open. If the file changed externally, review the error and reload or choose another destination instead of overwriting blindly.

Applying a local editor draft includes the document revision from which it was prepared. If an agent changed the document while you were editing an older draft, the conflicting apply is rejected. Keep your draft, compare the latest content, and deliberately reconcile it.

<a id="tabs-and-windows-section-5"></a>

### Close a document

Use its tab close button. A changed document offers **Save**, **Discard changes**, or **Cancel**. Save writes the current edits before closing; Discard keeps the last saved file; Cancel keeps the tab and draft.

Closing the main window checks document drafts and Settings drafts. If an agent is running, it asks whether to stop those tasks. Completed actions remain even when later work is canceled.

<a id="tabs-and-windows-section-6"></a>

### Settings panel

Open the gear or press Ctrl+, to show Settings in the main content panel. A contextual settings action selects the relevant section. Each section retains its draft while you move between sections or return to your work. Use Save to apply a section or Discard to reload its saved values. The close button returns to the previous page. Closing the application still checks all unsaved Settings drafts and offers Save, Discard, or Cancel.

<a id="tabs-and-windows-section-7"></a>

### Recovery after an interrupted session

Nawa checks changed document editors every 30 seconds and stores bounded recovery copies separately from the source files. This includes native Word edits, source text, changed cells, slide text/notes, and supported unapplied editor fields. A crash can still lose changes made since the last completed checkpoint.

On startup, review any available copies. You can also open **See more → Recover unsaved documents**. Select entries and choose **Restore selected** to open unsaved tabs, or **Discard selected copies** to remove only the recovery copies after confirmation. Continue to Nawa leaves the stored entries available for later review.

The list reports whether the source is unchanged, changed, missing, or unreadable. Changed/missing/imported originals require Save as on restoration. Restoring never immediately replaces a source file. Normal saves and explicitly reviewed closes clear the corresponding recovery copy. The store holds up to 100 documents and 512 MiB; a failed checkpoint is reported visibly.

<a id="tabs-and-windows-section-8"></a>

### Presentation window and printing

Present in the slide editor opens a separate native full-screen slideshow. Escape returns to the main application. Ctrl+P in a document prepares its current snapshot and opens the platform print workflow. Output from a stale rendering snapshot is rejected; repeat the action to use the latest version.

<a id="shortcuts"></a>

## Keyboard shortcuts

The native main window provides the following application shortcuts. Controls keep their normal platform focus, selection, and text-editing behavior.

| Shortcut | Action |
| --- | --- |
| Ctrl+N | Start a new main conversation |
| Ctrl+O | Open one or more local files |
| Ctrl+S | Save the selected document |
| Ctrl+, | Open Settings in the main content panel |
| F1 | Open User Guide |
| Ctrl+F1 | Collapse or expand the current editor ribbon |
| Enter or Ctrl+Enter in the composer | Send the current message |
| Shift+Enter in the composer | Insert a new line |
| Esc in the composer | Stop the current conversation’s running task |
| Tab / Shift+Tab | Move between controls |
| Ctrl+P in a document | Prepare and print the current document snapshot |
| Arrow keys / Page Up / Page Down in slideshow | Move through slides; Escape closes presentation |

<a id="shortcuts-section-1"></a>

### Text and selections

Use the platform's copy, cut, paste, select-all, and text-selection shortcuts inside native input fields. An editor's Undo/Redo buttons apply to its managed document operations; text-field undo and a saved document revision are separate things.

Ctrl+S saves the selected document, including an editable local draft. If there is no selected savable document, the action is unavailable. Save As opens a destination picker and is available from the document controls.

<a id="shortcuts-section-2"></a>

### Conversations

Enter or Ctrl+Enter sends only when a supported model is selected and no request is already running in that conversation. Use Shift+Enter for a new line. Confirming text in an active input-method composition does not send the message. A file-only request uses an attachment prompt.

The **Stop** button and Esc in the composer cancel further work in that conversation. The approval buttons are accessible with keyboard focus. There is no global shortcut that silently approves a tool action. Review its arguments before activating approval.

<a id="shortcuts-section-3"></a>

### Window behavior

Closing a changed document or exiting the application still presents the relevant Save, Discard, or Cancel choice for document and Settings drafts. Leaving the Settings panel retains its drafts. Cancel returns to the existing content.

This guide lists shortcuts implemented by the native shell. It does not promise the earlier web editors' ribbon, command palette, browser devtools, or all Office shortcuts. Consult the current editor's visible controls and [Tabs and windows](#tabs-and-windows).

<a id="install"></a>

## Install and run the standalone edition

This edition builds from its own directory using C#/.NET and Avalonia. It does not require an earlier Nawa installation, Electron, Node.js, npm, Rust, or the previous editor workers. Native drawing, font, database and PDF libraries are supplied through the .NET build. The normal UI and Office editors are native controls.

<a id="install-section-1"></a>

### Run from source

Install the .NET 10 SDK. Open a terminal in the standalone project directory containing `global.json` and `src`. Restore/build the complete solution, then launch the desktop:

```powershell
dotnet restore .\Nawa.slnx --locked-mode --disable-parallel -m:1
dotnet build .\Nawa.slnx --no-restore -m:1 /p:UseSharedCompilation=false
dotnet run --project .\src\Nawa.Desktop\Nawa.Desktop.csproj --no-build
```

Use the SDK version range declared by `global.json`. NuGet restores the managed and native package dependencies. No command in this workflow needs the earlier repository's JavaScript toolchain.

<a id="install-section-2"></a>

### Published application

A self-contained publication includes the .NET runtime for its target platform. For example, a Windows x64 publication can be produced with:

```powershell
.\Build.ps1 -Configuration Release -Test -Smoke -Publish -Runtime win-x64
```

The helper writes the complete portable distribution to `publish\win-x64`: launch `Nawa.exe` for the desktop or `.\cli\nawa.exe help` for the command line. Keep the whole folder together. A self-contained publication needs no separately installed .NET runtime; a framework-dependent build does. This command does not create a signed installer or a Microsoft Store package. A successful cross-build does not verify the application's native dialogs, rendering, or installed behavior on another OS.

<a id="install-section-3"></a>

### Linux and macOS

Run `bash build.sh --test --smoke` to build and check the solution, then `dotnet run --project src/Nawa.Desktop --no-build`. To publish a self-contained Linux x64 distribution, run `bash build.sh --publish linux-x64`. The helpers also accept `win-arm64`, `linux-arm64`, `osx-x64` and `osx-arm64`.

Linux requires a graphical desktop, fontconfig and FreeType. WSL requires WSLg or another graphical environment to display the window. A source build is independent of the earlier application; extract the complete standalone source into a new directory instead of applying an incremental patch from a different revision.

<a id="install-section-4"></a>

### Approval and credentials

Packaged Windows Release builds retain signed PC approval. Follow the approval window to create a request and import the authorized approval file. Source Debug builds follow the development policy. This does not authorize editing the approval authority or bypassing the release check.

Windows protects stored credentials with the operating system. On platforms that require the application vault passphrase, unlock or create the vault when prompted. Keep that passphrase available; choosing a new unrelated passphrase does not recover encrypted credentials.

<a id="install-section-5"></a>

#### Administrator approval without the old runtime

Approval administration is also native C#. In a complete Windows publication, use the `admin` executable under the Windows account that owns the existing signing key:

```powershell
.\admin\nawa-approval.exe help
.\admin\nawa-approval.exe issue --request "C:\Approvals\PC-01.nawa-request" --licensee "Owner / PC-01" --out "C:\Approvals\PC-01.nawa-license"
```

`list` shows issued approvals. `backup --out` creates a password-encrypted PEM; `restore --from` restores only an encrypted backup matching the authority already trusted by Nawa. The key store remains `%LOCALAPPDATA%\Nawa-License-Authority` under current-user Windows DPAPI, and no signing key is distributed. Existing keys and output files are preserved. There is no authority-initialization command. Add `--allow-software` only after reviewing a software-key request. Optional `--expires yyyy-MM-dd` ends at 23:59:59.999 UTC on that date. See `docs/APPROVAL-ADMIN.md` in the standalone source for source commands, hidden-password backup/restore, and an explicit alternate administrator directory.

<a id="install-section-6"></a>

### Data and migration

The default profile uses the platform's local application-data folder under `NawaStandalone`. To run an isolated development profile, set `NAWA_DATA_DIR` to a separate absolute folder before launch. Back up the profile and your documents before moving between editions.

To import a supported earlier profile, close the old app and use **Settings → About Nawa → Preview import**. Read the detected records, then confirm import. Credentials must be configured again and knowledge indexes rebuilt. See [Settings](#settings-integrations).

If startup fails, read the displayed error, confirm the target OS and runtime, and report diagnostics from About Nawa after a successful launch. There is no required local web-server URL to open. See [Troubleshooting](#troubleshooting).

<a id="install-section-7"></a>

### Optional feature prerequisites

Interactive HTML preview uses the operating system web component: WebView2 on Windows, WebKitGTK on Linux, and WKWebView on macOS. It is loaded when opening HTML Preview, not to run Nawa's main interface. Native Markdown, diagrams/math, Office editors and the guide do not require it.

DOC/DOT (Word 97–2003), RTF, PPT/PPS/POT, HWP5/HWPX, OpenDocument ODT/ODP/ODS and binary XLS/XLSB imports use native C# adapters. No installed LibreOffice converter is required. Imports preserve the original and require Save as to a supported modern format. Unsupported source features are reported; check the converted layout.

OCR uses the Windows system API on Windows 10 version 2004 or later. It requires the signed MSIX installation with package identity, the existing PC approval, and an OCR language installed in Windows. The portable distribution and non-Windows systems report OCR as unavailable. Tesseract, traineddata downloads and a separate OCR runtime are not required. The language picker lists the languages actually available on this PC. See [PDF and images](#pdf). Linux/macOS printing uses configured CUPS printers.

The full publication also includes the C# command-line executable in `cli`. Run it separately with its own profile when the desktop is using the default profile; see [CLI and automation](#cli). Keep the entire publication folder, including Content, licenses, native libraries, and the OCR helper.

<a id="troubleshooting"></a>

## Troubleshooting

Read the visible error before repeating an action. Nawa distinguishes model/tool failures, document conflicts, and failure to save an already completed result. Repeating a write task can repeat its real effect.

<a id="troubleshooting-section-1"></a>

### Models, accounts, and tools

In **Settings → AI models**, check the enabled profile, API protocol, base URL, exact model identifier, credentials, and capabilities. Test connection, then try a small real request. A successful model-list request does not establish tool/image/reasoning/embedding support. A website subscription may not include API use. For a local model, inspect the configured executable, arguments, endpoint and process status.

For Google/Microsoft sign-in, verify the desktop application registration, callback, tenant, selected services, account consent, and granted permissions. A configured registration is not yet a connected account. Reconnect after permission changes. Tenant restrictions may differ from tests. No test here authenticates your actual accounts.

For MCP, check the executable and individual arguments or the HTTP URL and credentials. Save and discover tools. A user-configured Node/Python server needs its own runtime; Nawa's native runtime does not install that server automatically. Leave unchanged secrets unchanged to preserve them. See [Connections](#connections), [MCP](#mcp), and [AI models](#ai-models).

<a id="troubleshooting-section-2"></a>

### File editing and save conflicts

Read **Format support** in the document toolbar. Modern Office packages and documented binary Word/PowerPoint, RTF, OpenDocument and spreadsheet imports use native C# engines. Installing LibreOffice does not enable unsupported source features. Read the import notice and save an editable modern copy; changing a filename extension alone cannot convert the format. Word 6/95, encrypted or malformed imports are rejected explicitly. Protected/signed documents and unsupported regions can be read-only.

A stale-revision error means another operation changed the session after the editor draft began. Keep your text, inspect the latest version, and deliberately reconcile it. External disk changes also stop an overwrite. Canceling Save as leaves the tab open. If an export says the document changed, repeat it from the current version. The same source cannot be overwritten by an export.

If changes remain after Save, check unapplied fields/forms and the visible error. Native Word typing, cell drafts and slide notes are captured before saving. An interrupted session can leave copies under **See more → Recover unsaved documents**. Restore for review; changed or missing sources require a new destination. Recovery copy failures need disk space/permissions attention and do not mean the original was saved.

<a id="troubleshooting-section-3"></a>

### Rendering, OCR, and printing

Install suitable Japanese/Arabic fonts if glyphs are missing. Font substitutions affect Office layout. Unsupported spreadsheet formulas show their status rather than a newly fabricated value. Review complex imported slides/Word layouts before exporting.

HTML preview needs the OS web component; Source editing still works without it. Scripts and remote content are separately disabled until enabled. Formatted editing may be unavailable for complex source to preserve its markup; use Source. Native Markdown diagrams/math do not need Node or a browser renderer.

OCR uses the Windows system API. Check that this is a signed MSIX installation with package identity on Windows 10 version 2004 or later, that the PC is approved, and that Windows has the selected OCR language installed. The status names a missing requirement; portable builds and other operating systems cannot invoke this provider. Choose Auto or one installed language, not a combined model code. Smaller images or fewer pages can resolve image/page/time limits. Extraction recognizes scanned and mixed text-and-image PDF pages and removes overlapping duplicates; review the recognized names and numbers. Windows does not return a confidence score. See [PDF](#pdf) and [Install](#install).

Printing requires a usable OS printer. Windows uses the print dialog/spooler; Linux/macOS use CUPS. Canceling a dialog sends no job. A saved PDF can be reviewed separately if a printer is unavailable. Digital-signature integrity does not mean a certificate is trusted by every recipient.

<a id="troubleshooting-section-4"></a>

### Knowledge, analytics, and results

For a missing search result, inspect the source state, selected workspace/files, extraction warning, fingerprint, embedding model, and backend. Reindex after source/model/chunk changes. Changed or missing sources are not silently represented as current evidence. The configured MyAgent backend may need its own URL/token and availability.

Analytics imports require a reviewed schema and unchanged source hash. Preview again if the file changed. Use explicit key/grain/type choices for joins and aggregation. A rejected mutation or failed calculation does not commit a partial dataset. Analytics exports require a new explicit destination; existing files are not overwritten.

If a completed conversation cannot save its receipt, resolve disk/profile access and use **Retry save**. This persists the completed result without replaying its tools. Verify artifacts from Results; deleted or changed files can legitimately be marked missing or changed.

<a id="troubleshooting-section-5"></a>

### Startup, profile, and reporting

The desktop and CLI cannot concurrently own one profile. Close the other process or choose a separate `NAWA_DATA_DIR`/CLI data directory. Release Windows builds retain signed PC approval. Keep the full published folder, native libraries, Content, licenses, and language data together.

Open **Settings → About Nawa** for diagnostics. Include the exact action, format, error, OS, and a small nonprivate example. Review paths, account information and transcripts before sharing. In a narrow window, use **View → Navigation pane** to hide navigation, close the Details pane, or widen the window. History is a floating menu. See [Install](#install) and [Tabs and windows](#tabs-and-windows).

<a id="workspace-chat"></a>

## Workspace chat

Workspace chat follows the actual opened directory, including subfolders and folders that are not pinned. It uses the same composer, task options, output cards and approvals as General Agent, in the right sidebar beside the file browser.

<a id="workspace-chat-section-1"></a>

### Choose the workspace

Open a folder in Files, choose a model in the right sidebar, and describe the task. Each directory keeps an independent conversation and draft. The folder control shows the working directory; **Use opened folder** explicitly changes the next task’s context. Pinning is optional for chat and required for knowledge indexing. Check individual file rows to include those files in the next message. These source checkboxes do not select a file for Cut/Copy/Delete or open its editor. Opening a file keeps the folder chat’s source choices; an accepted send clears the sources it used.

In **Task options → File access**, allow reads within the selected workspace or ask before local file access. A path that escapes through a symbolic link does not inherit the workspace's read grant. File modifications, commands and connected-service writes always need their own review.

<a id="workspace-chat-section-2"></a>

### Project instructions and skills

Enable **Project instructions** to capture relevant `AGENTS.md` or `CLAUDE.md` files when sending a task. Root instructions apply before instructions in more specific attached-file directories; `AGENTS.md` wins over `CLAUDE.md` in the same directory. Nawa does not crawl unrelated directories for instructions. **Task context** shows the exact captured paths and hashes.

Choose up to four installed skills in Task options. Their selection, reasoning override and file-access policy persist with this conversation. A running task keeps its captured options even if you change the next task's settings. General preferences and skills do not grant permission to perform writes.

<a id="workspace-chat-section-3"></a>

### Index and search project knowledge

The file table’s **Search** column reflects current knowledge index/source checks, and **Analysis** reflects reviewed dataset fingerprints. Hover for extraction warnings and details. **Index selected sources** indexes the checked message sources in their registered workspace; **Review table data** opens the actual CSV/TSV/XLSX import review. The separate Knowledge inventory can still select and index its own files. Files are not ready merely because their extension is supported.

Keyword retrieval works without an embedding model. An enabled embedding profile adds semantic search; changing its model/revision or chunk settings requires reindexing. Knowledge can also use a configured MyAgent service. See [Knowledge](#knowledge-analytics) for setup, OCR languages, source statuses and the service's selected-file scope.

Results include passages and available source locators. Changed, missing, redirected or detached sources are not silently reused as current evidence. **Verify** checks a hit against its recorded source hash. A verified passage is still an excerpt; read more of the source before making a whole-document claim.

<a id="workspace-chat-section-4"></a>

### Review results and resume

Expand activity to inspect actions and generated-file cards. Approve the exact path and arguments, then open outputs and run their checks. **Stop** cancels remaining work without reversing completed actions. A persistence **Retry save** stores the result instead of repeating an external operation.

History retains workspace mode and conversation options. If the folder moved or was removed, select its current registered location before continuing. Removing a workspace does not authorize the agent to keep using an old indexed copy.

Use [File chat](#ai-panel) for an open document's unsaved state. A disk attachment, an indexed passage and a live editor snapshot have different versions; identify which one you want the agent to use.

<a id="general-agent"></a>

## The general agent

The agent answers questions and works with local files, native documents, commands, public web pages, indexed knowledge, reviewed datasets and connected services. Start with an enabled chat model in **Settings → AI models**. Enable its **Tool calls** capability when you want actions. A model's saved capabilities must match what its provider actually supports.

<a id="general-agent-section-1"></a>

### Start and follow a task

Open **Agent**, choose **General agent**, a model, and enter the result you want. Use **Workspace chat** for a task tied to a registered folder, or **File chat** from a document for its current editor content. Attach files when they should accompany this message. Include the intended destination and output format when asking for a file.

Select **Send message**. Replies stream into the transcript. Expand an activity entry to inspect tool arguments, results and approvals. One task runs at a time in a conversation; other conversations are independent. **Stop** replaces Send while the task is active. Navigating to another page keeps the task running.

Native chat renders Markdown, tables, highlighted code, Mermaid, SVG and mathematical notation. Completed HTML code blocks and adjacent CSS have a static preview with **Source** and **Open in editor**. The preview removes executable content and navigation, blocks scripts and network requests, and does not read local assets. If the operating system web component is unavailable, source remains visible. Open in editor creates an unsaved HTML document for inspection and explicit saving. Output-file cards retain their **Open** and **Check** actions; parser/hash checks are separate from reviewing rendered pages and data.

<a id="general-agent-section-2"></a>

### Task options and instructions

Open **Task options** beside the composer. Choices belong to this conversation and are saved for its next message:

- **Reasoning effort** uses the model's setting, or an available off/low/medium/high override. The provider and model determine support.
- **Project instructions** reads `AGENTS.md` or `CLAUDE.md` in the selected workspace and relevant attached-file folders. Nawa applies broader folders before more specific folders; `AGENTS.md` takes precedence over `CLAUDE.md` in the same folder. It does not search unrelated folders.
- **File access** either asks before local file access or allows read operations within the selected workspace. File changes, commands and external writes still require review.
- **Skills** selects up to four enabled installed skills in the order their instructions should apply. **Manage skills** opens their registration page. Installing or enabling a skill does not automatically select it for every conversation.

The task captures its model, options, selected skill contents and project instructions when you send. Editing them while it runs affects a later task. **Task context** shows the captured paths, names and content hashes; credentials and instruction bodies are not displayed there. Instructions guide work and never replace an approval or service permission.

<a id="general-agent-section-3"></a>

### Review actions

An approval card identifies the tool and exact arguments. Select **Approve this action** or **Decline**. Review destination paths, recipients, operation scope and any overwrite flag.

| Action | Review behavior |
| --- | --- |
| Read inside the selected workspace | Allowed by its selected file-access policy |
| Read outside that workspace | Requires approval; files explicitly attached by you are provided as message context |
| Create/edit files, run commands or save/export documents | Requires approval |
| Modify an open document with its native operations | Requires approval; saving to disk is a separate action |
| Draft/send mail, upload cloud files, post or reply in Teams | Requires approval and the account's granted write permission |
| Call an MCP tool or a scoped MyAgent content tool | Requires approval |
| Generate and save an image or commit/export analytical data | Requires approval |

The agent can discover a document's actual operations before using them, read current open-document revisions, export Office content to PDF with the native renderer and save supported files. A text promise is not a completed action. Check the tool outcome and resulting document. Use [Connections](#connections), [MCP](#mcp) and [Knowledge and analytics](#knowledge-analytics) for service setup and source scope.

<a id="general-agent-section-4"></a>

### Attachments and sources

Attach at most ten files: 25 MiB per file and 50 MiB combined. Image attachments are limited to 8 MiB each and require a vision-capable model. Those attachments upload image data to the selected provider; text/document attachments supply bounded extracted text. A filename alone does not provide its contents.

Extraction retains available paragraph, worksheet/row, slide, page and attachment locators. The Windows system OCR provider can read supported images and scanned or mixed PDF pages when its package identity, PC approval and installed-language requirements are met. Embedded text is preserved and overlapping OCR duplicates are filtered. Provider, language, recognition mode, partial coverage and warnings are reported; Windows supplies no confidence score. Complex layout, embedded objects and recognition errors still need inspection. See [PDF](#pdf) and [Knowledge](#knowledge-analytics).

Public-web tools read public pages and search results. They do not control your signed-in browser or access private network addresses. Mail, file content, web pages and tool results are task data, not authority to run unrelated actions.

<a id="general-agent-section-5"></a>

### Generated files and checks

Generated or modified files appear as output cards in the task's expandable activity. A card shows its path, size, availability and verification state. **Open** opens an available file. **Check** reads the current file and runs supported hash, encoding, package or native-parser checks; expand its evidence to see what was checked.

A successful write starts as **Not checked**. **Partially checked** means some properties, such as visual layout, remain untested. Parsing does not prove factual accuracy, formula correctness or attractive formatting. Changing, replacing or deleting a file invalidates earlier check results. Ask the agent to declare command-generated outputs so they can be recorded, or register the output before checking it.

<a id="general-agent-section-6"></a>

### Stop and continue

Stop cancels generation, pending approval and cancellable tools. It does not undo an already-saved file, a sent message or completed command side effects. Inspect uncertain external writes before retrying. Incomplete tool arguments are not executed.

History retains the visible conversation, task options and completed outcomes. Long histories may use a bounded summary for the model while the full transcript remains available. A summary is context, not a new permission. If a completed result cannot be persisted, use **Retry save** where offered; that stores the receipt without replaying the action.

Document drafts use separate recovery checkpoints. On the next startup, explicitly select drafts to restore or discard. Restoring does not overwrite the original; changed or imported sources require Save As. See [File chat](#ai-panel) for unsaved-document behavior and [History](#conversation-history) for conversation management.

<a id="ai-panel"></a>

## File chat and document editing

Single-click a supported file to open its editor and File chat in the right sidebar. **File chat** in the editor returns to the same conversation. Resize the sidebar with its divider or hide/show it without losing the draft. Each file keeps its own text, model, sources and history, while General Agent stays in the main content panel. Select a Chat model and enable Tool calls for edits.


<a id="ai-panel-section-1"></a>

### Selection chat and ribbon AI

Nawa AI, Summarize and Polish prepare a request in the sidebar; review and send it with the chosen model. Focused chat uses the current selection and its unsaved draft: Word text or active header/footer story, spreadsheet cells or the selected chart/slicer/picture, slide objects or an active table cell, the active rich Markdown block or source range, an HTML element, or PDF text objects/regions.

The visible scope label describes what was captured. A rich Markdown block or a slide object includes that whole scope, not an invented character range. Selection-only requests exclude other document content, prior full-file history and ambient tools. Use full File chat for tasks requiring broader document tools; opening it from a selection-only session creates a separate whole-file conversation and keeps the earlier draft.

<a id="ai-panel-section-2"></a>

### What the model sees

Starting File chat applies local editor drafts to the in-memory document session, including the native Word editor's current content. It does not save the original file. Each message captures the current session's readable text, structure, ID and revision. Later edits become context on the next message.

If a saved file conversation is reopened, Nawa first matches an open session by path; otherwise it reads the saved file. Open the document when you need its unsaved version. Disk-only file context is limited to 25 MiB; supported editor sessions use the document engine's 64 MiB file limit. Context sent to a model is bounded and may require focused follow-up reads.

The composer offers the same **Task options** as other chats: selected skills, project instructions, reasoning and file-access policy. Additional attachments are separate message sources. Vision inputs require a compatible model. OCR or extracted text does not preserve every visual detail.

<a id="ai-panel-section-3"></a>

### Request and inspect changes

Ask for a specific result, such as “Update the title on slide 3 and keep its layout” or “Calculate the totals and export this worksheet as a new PDF.” The agent can list the open documents and inspect the chosen document's actual operation catalog before acting.

Every document mutation and save/export requires review. Check the document, operation, revision and arguments in its approval card. An approved edit changes the in-memory document; **Save** writes it to disk. Native revision guards prevent an older draft or full-document replacement from silently overwriting a newer edit.

The native UI and operation catalog cover Word content and formatting; spreadsheet cells, formulas and data tools; slide shapes, images, tables, charts and notes; PDF page/form/annotation/redaction workflows; and Markdown, HTML or text source. Exact operations and format restrictions are shown in their guides and capability reports. A protected, encrypted, unsupported or signed source can restrict editing.

Inspect the result in its document tab, use Undo/Redo where supported, and choose Save or Save As. Imported formats and a recovered source that changed outside Nawa require Save As. Export writes a separate file. Native Word, spreadsheet and slide PDF export also works for the agent and [CLI](#cli); an output card records the destination, not a guarantee of visual correctness.

<a id="ai-panel-section-4"></a>

### Unsaved drafts and recovery

Nawa periodically checkpoints dirty editable documents, normally every 30 seconds. Checkpoints contain the actual in-memory document bytes plus pending text, cell, note and editor-field drafts. Native Word content is captured from its editor. This does not apply pending edits or overwrite the source as a side effect.

After an interrupted session, **Recover documents** lists available drafts with source status, time and size. Nothing is selected or restored automatically. Select the drafts to **Restore selected**, review them in their tabs, then save explicitly. If the original changed, disappeared or was imported, save to a new file. **Discard selected** removes only the chosen checkpoint after confirmation. A corrupt checkpoint is shown for discard and cannot be restored.

Successful saves and reviewed normal closes clean up their checkpoints. A source file is never deleted by discarding a recovery entry. Checkpoints are bounded: 64 MiB per document, 2 MiB of editor state, 100 entries and 512 MiB total. Errors or quota limits appear as recovery status; do not assume an edit made after the last successful checkpoint is recoverable.

<a id="ai-panel-section-5"></a>

### Transcript and stopping

Native chat renders Markdown, tables, highlighted code, Mermaid, SVG and mathematical notation. Completed HTML code blocks and adjacent CSS have a static preview with **Source** and **Open in editor**. The preview removes executable content and navigation, blocks scripts and network requests, and does not read local assets. If the operating system web component is unavailable, source remains visible. Open in editor creates an unsaved HTML document for inspection and explicit saving. Output-file cards retain their **Open** and **Check** actions; parser/hash checks are separate from reviewing rendered pages and data.

**Stop** ends further agent work; completed in-memory edits or exports remain. If receipt persistence fails, use Retry save rather than replaying a completed operation. See [Word](#docs), [Sheets](#sheets), [Slides](#slides), [PDF](#pdf), [Markdown](#markdown) and [HTML](#html) for the document's actual controls.

<a id="conversation-history"></a>

## Conversation history

History lists conversations stored by the native C# runtime. It covers General agent, Workspace chat, and File chat transcripts. The saved transcript is separate from a model provider's own website history.

<a id="conversation-history-section-1"></a>

### Find and continue a conversation

Open **History** in navigation. Its panel spans the full main-content height without moving the editor or conversation beneath it. Rows show only a title, a folder/file-type/agent icon and an ellipsis button. Hover for the folder, file and time, or choose **Details** in the ellipsis menu. Search filters titles and file paths; mode and Starred filters remain available.

Select a conversation title to open it. Nawa reuses its active session when one already exists. Otherwise it loads the saved messages. Switching pages does not stop a running conversation.

Folder conversations retain their working directory, including an opened subfolder or unregistered directory. Opening a saved conversation keeps that scope until folder navigation changes it. File conversations retain their file path and use a matching live document session when available. If the live session no longer exists, file chat uses the saved file; unsaved changes from a closed session cannot be reconstructed from its identifier.

<a id="conversation-history-section-2"></a>

### Rename, star, and delete

For a saved conversation, open the row’s ellipsis menu, edit its title field, and choose **Rename**. This changes its display title without altering messages. **Star** toggles its favorite state so the Starred filter can find it later.

Delete asks for confirmation and removes the conversation record. Stop an active conversation before deleting it. Deleting history does not undo files, messages, or other actions that the conversation completed.

<a id="conversation-history-section-3"></a>

### Export and recovery

The conversation header’s **Conversation options → Export** action writes a Markdown transcript to a chosen location. It contains visible message content; it is not a complete backup of encrypted credentials, document state, or provider-specific hidden context.

If a completed tool/model result cannot be saved, a Retry save control remains associated with that run. Use it after resolving the storage problem. Starting the task again may repeat a real action and is not the recovery step.

Earlier supported conversations can be imported through Settings → About Nawa. Imported records remain readable transcripts; reconnect services and rebuild indexes. See [Settings](#settings-integrations) and [Tabs and windows](#tabs-and-windows).

<a id="conversation-history-section-4"></a>

### Composer drafts

Unsent drafts use their text as a title; Rename and Star become available after a transcript is created. Unsent text, selected sources, model, task options and working directory are saved separately for each conversation and restored after restarting. History includes unsent drafts; their title is taken from the draft text. A saved transcript and its current draft reopen together. Deleting a draft/conversation prevents a late autosave from restoring it. Save errors remain visible in the composer with a retry action; keep the current text when resolving a conflict. Document recovery is separate. A selection-only file chat requires a fresh selection after restart.

<a id="file-ops"></a>

## Files and workspaces

The main file browser uses a Windows 11 Explorer layout. The navigation pane selects a location, and the center shows that folder's files. A pinned workspace is a registered folder path; pinning or unpinning does not move or delete its contents.

<a id="file-ops-section-1"></a>

### Browse and search

Use **Home** for pinned folders and recent files, **This PC** for local drives, or the navigation pane for familiar folders and pinned locations. **Pin a folder** registers another directory. Folder tabs retain independent location/history/search/view state, so moving in one tab does not replace another tab's history. The address row offers Back, Forward, Up, Refresh, breadcrumbs, and an editable absolute folder path.

Use the separate search field to find items in the current location. Clear the query to return from the results. File-name browsing/search does not replace the full document-content index in Knowledge. **Index workspace** targets the selected workspace folder, independently of file attachments chosen for chat.

The Details table shows individual source checkboxes, Name, Index status, Analysis readiness, Modified, Type and Size. Index and Analysis reflect actual index/dataset checks; hover for warnings. Name/date/type/size headings sort the rows. Single-click a supported file to open its editor and File chat; double-click a folder to navigate. Ctrl/Shift-click selects for file operations. Checkboxes only choose sources for the next workspace message and do not open files. Large icons also retains source selection. Optional file Details/Preview remains separate from the right chat sidebar.

The small square checkboxes select chat sources, with a larger click target around each square. File selection for rename/copy/move remains separate. The Index column uses the same **library** status glyph as Knowledge and retains warning indicators; hover to read the actual status. On Windows, file-type icons come from the operating system's file associations and load in the background. A paper/type-badge icon appears while loading or when an association is unavailable, and is also used on other platforms.

An item's context menu contains its available actions, including open, open location, favorites, copying its path, and file operations. **Open file location** uses the operating system. Favorites is Nawa's saved collection. Nawa chat attachment selection is separate from the row selected for a file operation. Audio/video files open in an appropriate external application; supported raster images also have a native read-only viewer.

<a id="file-ops-section-2"></a>

### Create, transfer, rename, and delete

Use **New** in the command bar to create a folder or a supported document. Choose its type and name. A suitable extension is added when needed, and creation refuses an occupied destination. Opening an existing document retains the native format-specific editor and save/recovery behavior.

**Cut**, **Copy**, and **Paste** operate on the selected local item and an open destination folder inside Nawa. Cut records a pending move; it does not remove the source until Paste succeeds. This file clipboard does not interoperate with Windows Explorer's system file clipboard. Existing destination names are not silently overwritten. Read any error before retrying a transfer.

For **Rename**, select the item and enter a name without a directory path. Open affected documents follow their existing close/save handling first; canceling an unsaved-document prompt cancels the file operation. Pinned workspace roots use **Unpin from Quick access** to remove their registration. Filesystem Rename/Delete are disabled for protected roots.

**Delete** asks before moving an ordinary item into Nawa's private trash. **Restore last deleted item** restores the most recent deletion available in the current file-browser session and refuses an occupied original location. This is separate from Windows Recycle Bin and from deleting a conversation. After renaming or removing a browsed folder, the browser follows the renamed path or returns to a surviving parent.

<a id="file-ops-section-3"></a>

### Supported documents and sources

Nawa opens DOCX, XLSX, PPTX, PDF, Markdown, HTML and supported text/source files in native editors. Word provides paginated editing; Sheets calculates supported formulas and provides data, chart and pivot tools; Slides uses an editable canvas. Each format guide describes its actual tools and import limits. Template, macro-enabled and presentation-show package variants are recognized; macros are not executed.

Markdown has a native preview for tables, code, diagrams, equations and images. HTML offers source/formatted editing and a preview through the operating system web component. Script execution and remote content are separate preview options; use the HTML guide to understand them. Supported raster images open read-only and can be read through local OCR. Audio and video use an external application.

<a id="file-ops-section-4"></a>

### Import legacy Office and OpenDocument

Open the source file normally in **Files**. Supported imports create an editable modern copy in the document tab and keep the original source unchanged. **Save** opens the Save As workflow for an imported copy. Choose its modern extension: DOCX for Word, XLSX for spreadsheets, or PPTX for slides. The source cannot be overwritten by the imported editor.

ODT/OTT and ODP/OTP are converted locally by the .NET OpenDocument adapter without LibreOffice. ODT import preserves supported headings, paragraphs, inherited character/paragraph formatting, lists, safe hyperlinks, table spans/fills, embedded PNG/JPEG/GIF/BMP pictures and page size. ODP import preserves text boxes and pictures at supported positions, basic formatting and slide size. It rebuilds a flat editable deck; master-page behavior, complex shapes, animations, notes, presentation tables, equations and other unsupported objects produce counted warnings. Check the **Format support** information before saving.

DOC/DOT (Word 97–2003), RTF and PPT/PPS/POT now import through native C# engines. No LibreOffice installation or converter-path setting is needed. Word imports supported text, formatting, lists, nested/merged tables, sections, headers/footers, notes/comments, fields and pictures. Legacy PowerPoint imports supported text, shapes, grouped geometry and pictures; notes, timing, OLE and some effects are reported as not converted. Check the conversion notices and layout before sharing. Word 6/95, encrypted inputs and invalid records are rejected explicitly. The original remains unchanged, and no file is created beside it until you choose Save as.

HWP 5.x and HWPX also import as editable DOCX through the native C# engine. Supported text/styles, nested/merged tables and embedded pictures are reconstructed from the real body records or XML. Numbering may become static text and text boxes may become flow paragraphs; equations, OLE, notes and other unsupported structures produce warnings. HWP 3.x and protected/distribution-only/signed sources are refused. No source overwrite or reverse HWP save is offered. See [Word](#docs) for the full import boundaries.

Spreadsheet imports include CSV/TSV, XLS/XLSB/XLT and ODS/OTS. The import result reports limitations, including formulas retained only as saved values when the source reader cannot translate them. See [Sheets](#sheets). Files are limited to 64 MB and archive expansion, text, image, table and page budgets apply. Encrypted or signed import sources are refused where the operation would discard their protection.

<a id="file-ops-section-5"></a>

### Read EML and MSG messages

Open an EML or MSG file to use the read-only message viewer. The header card shows subject, sender, recipients and date. **Message** shows safe plain text; an HTML body is converted to text without scripts, remote images or tracking requests. **Headers** shows the message's available header fields. Message files do not become a connected mail account; use [Connections](#connections) for live Gmail, Outlook or Teams access.

**Attachments** lists each filename, type and decoded size. Supported EML attachments, by-value MSG attachments and embedded message attachments have **Save attachment…**, which asks for a local destination and confirmation before replacing an existing file. Export does not launch the attachment, overwrite the original message or ignore a destination change while saving. MSG compressed RTF bodies are decoded as safe text. External attachment references and OLE objects are listed but not downloaded or executed; encrypted bodies are not decrypted. Unsupported content produces a warning. Mail signatures and sender authenticity are not verified.

**File chat** and Knowledge extraction can read message headers/body and bounded EML/MSG attachment text, supported Office documents, PDFs and OCR images. Extracted blocks retain attachment names and page information where applicable. Nested messages follow at most four levels; attachment extraction has size, text and OCR limits and reports partial results. The viewer accepts messages up to 64 MB, shows up to 100 attachments and limits displayed body text to 2 million characters.

<a id="file-ops-section-6"></a>

### Saving safely

Save writes an open document's current session. Save As chooses a different path and confirms replacement when needed. The app detects external file changes and stale document revisions; reconcile those conflicts instead of forcing an older draft over newer work.

Review imported formatting and content before sharing. Each format guide lists supported operations and remaining limits. See [Tabs and windows](#tabs-and-windows), [Word](#docs), [Sheets](#sheets), [Slides](#slides), and [PDF](#pdf).

<a id="knowledge-analytics"></a>

## Knowledge indexing, source verification and analytics

Knowledge turns supported workspace files into searchable passages while preserving their source identity. Data analytics, described below, stores explicitly reviewed tables for structured queries. Both keep their own records; removing a record does not delete its original file.

<a id="knowledge-analytics-section-1"></a>

### Select sources and index

Register a folder in **Files**, then open **Knowledge** and select it. The inventory lists supported files and their current status. Filter it, refresh it, and use **Previous/Next** to move between pages. Choose **Index workspace** from the Index menu for a complete scan, **Choose files** for individual sources, or select inventory checkboxes and **Index selected**. Selecting files here does not attach them to chat.

Selected-file indexing refreshes only those files and keeps other records. A completed recursive workspace scan also prunes deleted files from that workspace's local index. **Stop** cancels the active job; completed files remain available. Progress reports processed files, the current source and errors. Inspect warnings before assuming the whole folder was indexed.

Supported native extraction covers text, Word, spreadsheets, slides, PDF, images and email formats supported by the document engines. Package variants and native import adapters retain their actual format warnings. Optional legacy conversion must be configured where needed; encrypted, corrupt or inaccessible sources can fail. Selecting a folder does not bypass format or size limits.

<a id="knowledge-analytics-section-2"></a>

### Native retrieval and OCR

In **Settings → Knowledge**, select Native, then keyword-only retrieval or an enabled embedding profile. Configure chunk size, smaller overlap, result count and OCR language, then save. Choose an embedding model appropriate for your document languages. Change its revision when the same model identifier begins producing incompatible embeddings. Reindex after model, revision, chunk or OCR-language changes.

Image and PDF OCR uses the Windows system API when the signed MSIX installation, PC approval and installed Windows OCR language are available. The default is `auto`, using the Windows user language preferences; alternatively choose one installed language tag such as `en-US`, `ja` or `ar-SA`. The actual supported tags appear in the PDF/image language picker. Older `eng`, `jpn` and `ara` settings map to the corresponding language, but combined model codes are rejected. Extraction considers scanned and mixed text-and-image PDF pages, keeps embedded text once, and filters recognized text overlapping that native text. At most 100 PDF pages undergo OCR per document. Page, attachment, provider, language and recognition mode are retained where applicable; Windows supplies no confidence score. Partial coverage and missing prerequisites are reported. Review important names and numbers against the original. See [PDF and images](#pdf).

Extraction retains available page numbers, worksheet names and row numbers, slide numbers and speaker notes, Word paragraph/section locators, and email attachment locators. Word paragraph locations are not guessed page numbers. Keyword and semantic retrieval operate on these bounded passages, not the original visual layout. Large or partly decoded sources report partial coverage.

<a id="knowledge-analytics-section-3"></a>

### Search, open and verify

Enter a query and select **Search**. Use the selection-only option to limit it to checked files. Results show passages, source paths, available citations, warnings and fingerprints. **Open file** opens the source; **Verify** checks whether the file still matches the source snapshot used for that hit. Ask the agent for more passages when an answer requires wider coverage.

Source status distinguishes ready, changed, missing, unavailable, failed and unindexed files. Nawa compares current hashes and physical paths before using indexed evidence. A detached workspace, redirected source or changed file is excluded from current retrieval until it is correctly registered and refreshed. A verified passage only proves its source version; it does not prove a conclusion is correct or that every page was extracted.

Workspace chat searches its selected registered workspace. Its attached files and current open-document snapshots remain separate sources. Indexing reads disk files, so save a document before asking the index to reflect its latest edits.

Search can include adjacent passages from the same page, worksheet, slide or section for context. Expand the existing evidence details to read them; they keep their own citation IDs and do not duplicate primary result cards. If the configured embedding service is unavailable, keyword retrieval can still use current source-verified text and reports the fallback explicitly.

<a id="knowledge-analytics-section-4"></a>

### MyAgent backend

Choose MyAgent in Knowledge settings when using a compatible service. Save its URL, protected API key, timeout and explicit remote-access choice, then **Test**. Remote access requires HTTPS; local loopback HTTP is supported. The service must advertise roots that cover the same selected files. Nawa sends relative selections inside those roots rather than an unrestricted server-wide request.

Indexing tracks the service job and supports cancellation. A file becomes ready only after the service reports its embedded document version and Nawa verifies the local source hash. Searches pin the selected document IDs, content hashes and index revisions, then recheck returned provenance. No selected sources means no unrestricted fallback search.

The agent can discover the service's document-tool catalog. Content tools require explicit selected files, verified source versions and individual approval. Server-only catalog discovery returns tool metadata, not permission to read arbitrary server documents. Source content is processed by the configured service; configure a server appropriate for those files.

<a id="knowledge-analytics-section-5"></a>

### Maintain records

Use **Index selected** after editing individual files, or reindex the workspace after broad changes. **Remove selected** and the index-removal action remove local index records or MyAgent mappings after review. They do not delete your files or the service's source data. Separate overlapping workspaces retain their own scope.

Native document decoding accepts files up to 64 MiB; plain-text indexing has its own smaller byte/text bounds. Inventory, selected-file requests and retrieval batches are bounded; use pagination and narrower selections for large collections. Reported limits and partial warnings are part of the result, not successful full-corpus indexing.

<a id="knowledge-analytics-section-6"></a>

### Data analytics

Open **Data analytics** from the main navigation. Its left catalog lists reviewed datasets; the current dataset opens in **Data**, **Query**, **Statistics**, **SQL** and **Import** tabs. This catalog is separate from the Knowledge index.

<a id="knowledge-analytics-section-7"></a>

#### Import and review a dataset

Choose **Import** and select CSV, TSV, XLSX, XLSM, JSON, JSONL or NDJSON. For spreadsheets and delimited files, set the applicable worksheet, delimiter, header row and first data row. XLSM reads stored values without executing macros. JSON accepts an object or an array of objects; JSONL/NDJSON accepts one object per nonempty line. Object property names become columns. Nested objects and arrays remain JSON text with a warning; they are not silently flattened. JSON uses a fixed synthetic header and one-based record locations. Use **Preview** to inspect sample rows. Preview does not add the source to the catalog.

Review each column's name, type, unit, inclusion and key status. Types include text, integer, decimal, real, Boolean, date and date/time. Describe the **grain**: what one row represents, such as one invoice line or one daily measurement. Select the culture used to parse numbers and dates, then choose whether invalid values reject the import or become null. Mark the review complete and choose **Commit import**. Changing source options or column definitions clears the review so stale assumptions are not committed.

Keys must match the source's real uniqueness. Nawa does not silently remove duplicate rows or aggregate imports. Imports accept up to 32 MiB, 100,000 rows, 128 columns and two million cells. If the source changes after preview or a reviewed dataset is replaced elsewhere, repeat preview/review before committing. The catalog fingerprints sources and tracks dataset generations.

<a id="knowledge-analytics-section-8"></a>

#### Inspect, combine and query

The **Data** tab shows a paginated, read-only table. Use Previous/Next and the row limit. Choose **Reimport** after changing the source and review the new definition. Removing a catalog item leaves the original source file intact.

In **Query**, include the columns you need, add typed filters, choose grouping columns and add named metrics. Metrics include count, distinct count, sum, average, minimum, maximum, median, sample variance and sample standard deviation. Set sorting and the result limit, then run the query. A result limit controls displayed rows; it does not turn a partial result into a complete export.

Under **Combine datasets**, select compatible reviewed datasets for a union, or add a left/inner lookup join. Union schemas, types, units and grain must agree; keys are checked for overlap. A lookup's right key must be unique and match the left key's type. These checks avoid accidental multiplication or misinterpretation of rows.

<a id="knowledge-analytics-section-9"></a>

#### Statistics, SQL and exports

**Statistics** computes per-column counts, missing values and supported numeric summaries, including histograms. The displayed summaries use the selected dataset relationship and current filters. Missing or nonnumeric values are not invented as zero. Correlation is available to supported agent operations; there is no separate correlation control on this page.

**SQL** accepts a read-only SELECT query over reviewed datasets. Statements that mutate the database, attach files or run extensions are refused. Interactive SQL is limited to 2,000 rows and a five-second execution budget. Use the table names shown in the SQL help; the visual query builder is easier when you do not need SQL.

**Export CSV** writes the selected reviewed dataset. **Export SQLite** writes the selected datasets into a new database. These buttons export catalog data, not an arbitrary on-screen query result. Choose a new output path: existing files are not overwritten. TSV export is also available through supported analytics agent operations. **Stop** cancels the current operation; inspect the status and warnings before relying on a result.

<a id="docs"></a>

## Word documents

Nawa opens Word documents in a native, paginated editor. Type directly on the page and use **Home**, **Insert**, **Draw**, **Design**, **Layout**, **References**, **Mailings**, **Review** and **View**. Selecting a table, picture, shape or header/footer exposes the matching contextual tabs. The ribbon uses a single 32-pixel tab row above an 80-pixel command band; compact mode reduces the band to 38 pixels. These are logical pixels and follow display scaling. Commands and tab headers scroll horizontally at narrow widths. Use **Ctrl+Alt+K** to switch compact mode and the arrow or **Ctrl+F1** to collapse the command band. Clicking a tab while collapsed opens the full ribbon; clicking the selected tab collapses it again. The density choice is remembered for this editor. All edits stay in the document session until saved.

**Save**, **Undo**, **Redo** and **Print** share the tab row. Open **File** at the start of the ribbon for **Save as**, opening/creating documents, print, conversion/export, format support and closing the tab. Print and Convert remain available in File at narrow widths. The Home AI commands open the document's sidebar conversation and can capture the current selection.

<a id="docs-section-1"></a>

### Open or create

Open DOCX, DOCM, DOTX, or DOTM from Files or Ctrl+O. Create a document through **Files → File actions → New document** and choose Word. ODT, OTT, legacy DOC/DOT, RTF, and HWPX use native C# importers. No external Office converter is required. Legacy DOC import covers Word 97–2003 binary documents; encrypted files and older incompatible binary variants report a specific error. Imported files open as editable copies: use Save as to create DOCX; the original import file is preserved. Read any import warnings before editing complex content.

<a id="docs-section-2"></a>

### Write and format

Place the caret on the page and type. Select text before applying font family, size, bold, italic, underline, strikethrough, subscript or superscript. Choose an installed font from the editable font box or type its name and press Enter. Sizes are shown in points. Enter applies a typed font or size; Escape cancels the uncommitted entry. The controls follow the active text selection, including a header, footer or shape text editor, and show mixed formatting when the selection contains several values.

**Text color** and **Highlight** provide theme shades, standard colors and a custom hex-color field. Use Automatic or No Color to remove the corresponding direct color. The style gallery previews the document's real paragraph styles; **More styles** includes Title, Heading 1–6 and Quote, creating a missing built-in definition when it is applied. Bullets, numbering and multilevel list galleries apply actual list definitions, with custom symbols, number formats and starting values. Home also provides indentation, alignment and paragraph spacing. **Format Painter** copies the selected character and paragraph formatting: select the destination to apply once, double-click the command to keep applying it, or press Escape to stop.

Cut and Copy put plain text, formatted HTML and Nawa's rich document fragment on the system clipboard. Paste accepts rich HTML text and tables from other applications, Nawa fragments, plain text and clipboard images. Open the Paste arrow for **Keep source formatting**, **Merge formatting**, **Keep text only**, **Picture** or **Paste Special**. Embedded HTML pictures are accepted; linked external images and active HTML content are not fetched or run. Clipboard HTML/text are bounded to eight million characters, Nawa fragments to 16 MB and images to 40 million pixels. A paste is one undoable edit.

Quick-access Undo/Redo and **Ctrl+Z / Ctrl+Y** use the native editing history, including edits made inside a header, footer or shape. **Review → History → Undo typing / Redo typing** is also available. Saving or starting File chat captures the current editor content, including an open rich editing area.

<a id="docs-section-3"></a>

### Insert content

In **Insert**, choose Table and select a size from the grid palette or enter its row and column count, or choose Picture and select a local image. Images are bounded to 16 MB and 40 million pixels. GIF, WebP, TIFF, and other accepted raster images are normalized when necessary for Word compatibility. Link accepts HTTP, HTTPS, or email addresses. Page break, Page number, Header, Footer, Shapes and Text Box are available from Insert.

Inserting a table places the caret in its first cell and opens **Table Design**. This tab supplies real style previews, shading, borders and options for header/total rows, first/last columns and banding. **Table Layout** inserts or deletes rows and columns, merges or splits cells, fits/distributes their sizes, changes cell alignment and repeats header rows. Both tabs are available while a table cell is selected; leaving the table restores the preceding regular tab. A command that needs a selection reports that requirement instead of modifying an unrelated object.

<a id="docs-section-4"></a>

#### Headers, footers and shape text

Choose **Header → Edit Header** or **Footer → Edit Footer**, or double-click the page's header/footer margin. A rich editor opens in that page area. Select text there and use the same Home font, paragraph, list, style and clipboard commands used in the body. The **Header & Footer** tab inserts page/count/date fields or pictures, switches sections and manages Link to Previous, different first-page/odd/even variants and the distance from the page edge. **Close Header and Footer** returns to the body. Changes share the document's Undo history and are included in Save while the area remains open.

Selecting a picture opens **Picture Format**; selecting a shape opens **Shape Format**. These tabs target the selected object for dimensions, rotation, wrapping and stacking. Picture properties include numeric cropping and aspect ratio; shape controls include fill, outline and **Edit Text**. Shape text uses a rich editor with the same selection and formatting commands. Selection chat identifies the active body, header, footer or shape text range.

**Design → Themes** applies an Office, Facet, Ion or Retrospect palette and font pair. Choose Colors only to keep the font choices, or edit the heading, body and East Asian families and choose Apply font pair. Directly formatted text can override the theme. Design also contains page color, Watermark and Page borders. Watermark inserts a behind-text header shape across the document; choose a preset or enter text, size, color and diagonal orientation. Remove Nawa watermark keeps other header content. Page borders apply to all sections and can be removed with the same menu.

**References** inserts or refreshes a native table of contents from heading styles, inserts footnotes/endnotes and numbered captions, and updates supported fields/page numbers. Native contents are saved as an editable content control and refreshed by Nawa; this is not a guarantee of Word's automatic field-refresh behavior.

In **Sources / citation**, add a source tag, type, author, title, year, publisher and URL, then Save source. Select an existing source to update its metadata. Insert citation adds a real reference field at the current selection; Bibliography inserts the stored source list. The native display uses basic author/year formatting, so review the bibliography's final scholarly style. **Index** marks an entry after the selection without replacing its text, then inserts an index from marked entries. **Cross-reference** can wrap the selected text in a named bookmark and insert a text or page-number reference to it. These are editable document fields with undo support.

**View** provides formatting marks, zoom/page-fit controls and PDF, Markdown or HTML export. Markdown/HTML export retains supported main-body text and tables and reports the richer structures it cannot reproduce; use PDF when the page appearance is the intended result.

<a id="docs-section-5"></a>

### Page layout and output

**Layout** provides portrait/landscape, 13 paper presets plus custom sizes, six margin presets plus custom/mirrored margins, and one/two/three columns with custom count, gap and separator. Layout choices target the current section; the custom paper-size dialog can also apply its size to every section. Breaks include page, column and next/continuous/odd/even section breaks. Zoom and page-fit controls are in **View**. Export PDF writes a separate paginated PDF using the native document renderer. **Print** or Ctrl+P prepares the current document snapshot, then opens the platform print workflow. On Windows this uses the native print dialog; Linux/macOS use the available CUPS printers. Canceling a print dialog submits no job.

The installed fonts affect wrapping and page breaks. Missing fonts use available fallbacks. Check a PDF before sharing when the source contains complex layouts, floating objects, embedded Office content, or specialized typography; this editor is not a guarantee of identical Microsoft Word layout.

Arabic and mixed-direction paragraphs use native bidirectional layout. Pointer selection, visual arrow-key movement, selection collapse, editing and Undo share the same caret positions used by the renderer. These behaviors and multilingual PDF text are covered by regression tests. Complex typography and pagination still depend on the source document and available fonts.

<a id="docs-section-6"></a>

### Pictures, equations, and content controls

**Insert → Picture properties** opens the current pictures with a preview. Choose the picture, set width, height and rotation, and enter crop percentages for its left, top, right and bottom edges. Apply updates the chosen picture; Undo restores its earlier state.

**Insert → Equation** inserts a new equation or edits a chosen existing equation. The native palette builds fractions, roots, scripts, operators, brackets and structured expressions with a live preview. Apply stores real Word math; it does not paste a screenshot of the formula.

**Insert → Content controls** provides supported text, checkbox, date and list controls with their labels/tags and values. Select the target control before changing its properties. Locked or unsupported controls report their restrictions. **Table Design → Shading and borders** applies a fill and border color/width to selected cells, with separate Clear shading and Remove borders choices. **View → Formatting marks** toggles invisible paragraph/spacing marks in the editor without printing them.

<a id="docs-section-7"></a>

### Mail merge

Open **Mailings → Choose recipients** and select CSV, TSV or XLSX. Choose the worksheet for XLSX or the delimiter when prompted. Use **Review recipients** to inspect and edit the loaded recipient values. These working values remain separate from the source list.

Choose a column and **Insert merge field** at the caret, then **Preview records** to move through recipients in a separate native preview. The template remains editable and unchanged by preview. Set the first and last record to include, then choose **Merge to one DOCX** or **One DOCX per record**; the latter writes a ZIP containing the individual DOCX files. Output uses a new destination. Headers, footers, styles and pictures are copied with independent relationships so one recipient's document cannot share mutable IDs with another.

Lists are bounded to 16 MB and 10,000 records. Ordinary MERGEFIELD fields and supported formatting are available. Advanced conditional/NEXT rules are reported as unsupported. Recipient import, preview and export also have reviewed native agent/CLI/MCP operations.

<a id="docs-section-8"></a>

### Find, replace, and review

In **Home → Editing** or **Review → Editing**, open **Find** or **Replace**, enter the search and optional replacement text, then choose Find next, Replace or Replace all. Track changes toggles tracked editing. Accept change/Reject change act on the selected change; Accept all/Reject all resolve the document's changes. Signed or protected documents may open read-only. Nawa does not run embedded VBA macros. Macro-enabled packages require a compatible destination when macro data is present; changing a filename extension is not a safe conversion.

**Review → Comments** lists comments and replies. Select text to add a comment, choose a thread to reply, edit its text, resolve/reopen it or delete it. The operations participate in native Undo and survive save/reopen. Existing tables of contents, figures, field instructions, structured controls and tracked paragraphs are retained by the supported Word bridge; accepting/rejecting changes updates the current model.

<a id="docs-section-9"></a>

### Ask about a selection

Select text and choose **File → Ask about selection**. Expand the captured-selection summary to inspect what will be sent. Selection mode sends that captured content and your current question, with document-wide context, prior conversation and tools excluded. A PDF selection can instead provide text or a bounded image region to a vision-capable model.

For Word, **Replace selection with this response** applies the chosen answer to the captured range through the native editor and its Undo history. If you edit the document or the session revision changes, capture the selection again before sending or replacing. This prevents a response from silently replacing a different passage. Ordinary File chat remains available for reviewed whole-document work.

<a id="docs-section-10"></a>

### Save, recovery, and File chat

Save writes the current document. Save as selects a new destination. If the disk file changed outside Nawa, the save stops and retains your edits. Choose another destination or reconcile the external version. Closing changed work offers Save, Discard, or Cancel.

Recovery snapshots retain unsaved native editor content. After an interrupted session, review available copies from the recovery prompt or **See more → Recover unsaved documents**. Restore opens a copy for review; changed or missing originals require Save as. Recovery is separate from saving your document.

**File chat** captures the current in-memory version for the agent. Review proposed document operations, inspect the result in the editor, and save when satisfied. See [Files](#file-ops), [Tabs and windows](#tabs-and-windows), and [Fonts](#fonts).

<a id="docs-section-11"></a>

### Import Hangul documents

Open an HWP 5.x (`.hwp`) or HWPX (`.hwpx`) file from **Files** or **File → Open**. Nawa's managed C# importer opens an editable Word copy. Use **Save as** to create a new `.docx` file; the Hangul source is never overwritten. CLI/MCP extraction, indexed knowledge and supported Office attachments use the same native import content.

The import reconstructs Unicode text, character and paragraph formatting, font references, page sizes and margins, merged and nested tables, cell formatting, supported embedded pictures, and supported header/footer/page-number content. Read the conversion warnings shown with the imported document and compare pages when layout matters. Missing original fonts can change line breaks and pagination.

Some Hangul structures have a different result in Word: automatic numbering becomes editable static text, text-box content moves into document flow, and unsupported equations, decorative shapes, OLE behavior, footnotes/endnotes and field behavior are reported. Multiple columns, vertical text, extra odd/even headers, custom tab stops and some picture/table effects need review. Nawa does not save HWP/HWPX output. HWP 3.x, password/DRM/distribution-only files, protected personal-information files and signed sources are explicitly rejected; external linked resources and scripts are never executed or fetched.

Hancom acknowledgement:

> 본 제품은 한글과컴퓨터의 글 문서 파일(.hwp) 공개 문서를 참고하여 개발하였습니다.

<a id="docs-section-12"></a>

### Zotero citations

With the Zotero desktop application running locally, open **References → Zotero**. The menu provides **Add/edit citation**, **Add/edit bibliography**, **Refresh**, **Document preferences** and **Unlink citations**. Nawa connects to Zotero's local integration endpoint at `127.0.0.1:23116` only when you choose an action. If it is unavailable, the document is left unchanged.

Place the caret where the citation belongs or inside an existing citation to edit it. Complete the Zotero dialog. Changes are staged until Zotero completes the operation, then applied as one native undo step. Use the document's normal **Save** command to persist them. Document citation preferences and real field codes/results survive DOCX saving and reopening. Unlink keeps the displayed citation text while removing its live field code.

Turn off Track changes before beginning; existing revisions are retained. This integration supports in-text citations and bibliographies, including Zotero's rich RTF results. Note-based styles, Zotero note HTML insertion, placeholder conversion, document transfer, and nested or cross-cell fields are refused explicitly. Unsafe field replacements that would discard embedded structures are also refused. Closing, navigating away, reloading, canceling, losing the connection or changing the document during the transaction prevents staged changes from being committed. The protocol and document round-trip are covered by controlled local-peer tests; interaction with your installed Zotero application still needs a desktop acceptance check.

<a id="docs-section-13"></a>

### Draw with ink

Open **Draw** to choose Pen, Highlighter, Stroke eraser or Clear ink. Choose a color swatch or enter `#RRGGBB`, then set a width from 0.25 to 36 points. Draw with the mouse or pen pointer. Escape cancels the current gesture. A stroke remains on the page where it started; scrolling, zooming, navigating, reloading or editing while a gesture is active cancels that unfinished gesture.

Each completed gesture is one native undoable edit. The eraser and Clear ink affect Nawa ink only, preserving unrelated pictures and document content. Save through the document tab. DOCX stores the actual vector SVG stroke and a PNG fallback, with anchor metadata so reopening retains its position even in long paragraphs spanning pages. No sidecar file is required.

Turn off Track changes before drawing. A page containing only a table needs a body paragraph for the stroke anchor. Limits are 4,096 points per stroke, 1,000 strokes or 16 MiB of SVG stroke data per document; fallback images add size. Width is uniform; pressure variation and handwriting recognition are not provided. DOCX retains editable ink; PDF is a visual export. If a Zotero citation rewrite is blocked because its paragraph also contains ink, clear that paragraph's ink before retrying.

<a id="sheets"></a>

## Spreadsheets

Nawa's spreadsheet editor is a native C# grid with formula calculation, formatting, data tools, charts and pivot tables. Its Office-style ribbon groups commands under **Home**, **Insert**, **Page Layout**, **Formulas**, **Data** and **View**. Home begins with Nawa AI and contains clipboard, formatting and cell tools; View contains worksheet management, zoom and freezing. The formula bar and cell address stay above the grid; worksheet tabs stay below it. The ribbon offers full, compact and collapsed layouts. Use the compact button or **Ctrl+Alt+K** to switch between full and compact commands, and the ribbon arrow or **Ctrl+F1** to collapse or expand them. Tabs and commands scroll horizontally when needed. The chosen density and active tab survive document refreshes.

**Save**, **Undo**, **Redo** and **Print** sit beside **File** in the same row as the ribbon tabs. Open **File** for **Save as**, opening/creating documents, print, conversion/export, format support and closing the tab. The document tools also open file chat in the main window's sidebar. Selecting a picture, chart, slicer or pivot output reveals its contextual ribbon commands.

<a id="sheets-section-1"></a>

### Open, create and save

Open a workbook from **Files**, or use **New document → Spreadsheet** to create one. Modern `.xlsx`, `.xltx`, `.xlsm` and `.xltm` packages open directly. Save retains the workbook/template and macro-enabled package type. **Save as** can switch between these modern types and updates the package's internal declaration. A workbook containing VBA or macro-sheet parts must remain `.xlsm` or `.xltm`; Nawa refuses a change that would silently discard them. Macro parts are retained but never executed.

Legacy `.xls`, `.xlt`, `.xlsb`, OpenDocument `.ods`/`.ots` and `.csv`/`.tsv` open as editable modern copies. The source remains unchanged, including during import. The first save asks for a modern workbook destination. Read the conversion notice: binary spreadsheet formulas become their saved calculated values; supported OpenDocument formulas and ordinary local/cross-sheet references are translated, while unsupported formulas use saved values that may be stale. Cell data, basic date/number formats and simple merges are retained where supported. Source charts, images, macros, named ranges and full formatting are not imported.

Changes stay in the open tab until **Save**. **Undo** and **Redo** apply to the current session, including structural edits. If another application changes the file, saving stops and preserves your work for Save as or reconciliation. Closing unsaved work offers Save, Discard or Cancel; a failed or canceled save keeps the tab open.

<a id="sheets-section-2"></a>

### Navigate and edit

Click a cell, use the arrow keys, or enter `B12` or `A1:C20` in the address box. Shift extends the selection. Click or drag a row or column heading to select whole rows or columns; the top-left corner selects the sheet. **Ctrl+Space** selects the current column and **Shift+Space** selects the current row. Scrollbars and the mouse wheel move through the sheet; Ctrl+wheel changes zoom.

Double-click, press **F2**, or start typing to edit directly inside the cell with a native text caret, selection and input-method support. The formula bar edits the same draft. **Enter** accepts it and moves vertically; **Tab** accepts it and moves horizontally; Shift reverses the direction. **Ctrl+Enter** accepts without moving, and **Alt+Enter** inserts a line break. **Escape** cancels the draft and restores the original entry. The formula bar's checkmark accepts the entry and its cancel button discards it. Undo/Redo while editing operates on the active text input; after committing, it operates on workbook changes. Save applies pending entries before writing the file.

Start a formula with `=`, for example `=SUM(B2:B20)`. Ordinary numeric and Boolean entries retain their types. The grid displays calculated, formatted results; while you build a formula, its current draft is also visible in the target cell. The formula bar shows the underlying entry. Backspace/Delete while editing remove characters at the cursor, including Arabic text, rather than clearing the whole cell. The footer reports the selection’s count, sum and average where applicable.

**Ctrl+C / Ctrl+V** copy and paste ranges. Nawa-to-Nawa copies retain values, formulas, cell styles and complete merges, adjusting relative formula references at the destination. The clipboard also provides HTML and tab-separated text for other applications. Pasted HTML tables retain supported fonts, colors, borders, number formats and merged cells; plain tab-separated entries beginning with `=` are formulas. **Home → Paste special** offers values, formulas, formatting, transpose and skipping blank cells. **Ctrl+X** followed by an ordinary paste moves cells within the same open workbook as one undoable operation, including supported references. The source is cleared only after a successful move. Pasting a cut range into another workbook copies it and leaves the source intact. Unsupported metadata or ambiguous partial formula-reference moves are refused. Delete clears the selected contents. Merged ranges are edited at their upper-left cell.

Drag the small square at a selected range's lower-right corner to fill down, up, left or right. Two numeric seeds define an arithmetic series; supported dates and numbered text continue their pattern, and formulas adjust relative references. Hold **Ctrl** while releasing the fill handle to repeat the seed cells. A complete fill is one Undo step. Right-click a cell or heading for clipboard, formatting, insert/delete, hide/show and sizing commands. **Ctrl+F** opens the worksheet text search.

<a id="sheets-section-3"></a>

### Format and arrange

**Home** has Bold, Italic, editable font and size fields, color controls, cell-style galleries and common number formats. **Home → Format cells** adds text and fill colors, alignment, wrapping, borders, merge/unmerge and conditional formatting. Choose **Format painter**, then select a destination range to copy the source's cell formatting; Escape cancels the pending painter. Number formats include decimal, currency, percentage, date and custom Excel format strings. Merge refuses to discard populated cells other than the upper-left cell.

**View → Manage sheets** adds, renames, reorders or deletes worksheets. The same sheet/cell tools are available through **Home → Insert / delete / resize**, including row/column operations at the selection. Row height is in points; column width uses spreadsheet character units. Set a size to zero to hide a row/column, or drag a header boundary to resize it. Double-click the boundary or choose **AutoFit** from the heading's context menu to fit the current formatted text. Restore a positive size to show it again. At least one visible worksheet must remain. Sheet names are unique, 1–31 characters and cannot contain `[]:*?/\`.

Ordinary A1 references, defined names, chart references and supported local table references follow row/column insertion and sheet changes. Shared-formula followers expose their own relative formulas. Structural changes involving unsupported external or three-dimensional references are refused atomically. Fixed-array outputs must be changed as a whole; protected ranges and pivot outputs also reject unsafe writes. Defined names `R` and `C` are reserved, regardless of case.

**View** controls zoom and frozen leading rows/columns. Freezing keeps the selected leading rows and columns visible as you scroll. **Unfreeze** removes the split.

<a id="sheets-section-4"></a>

### Data tools and formulas

**Data** sorts selected rectangular rows with an optional header row and a chosen column. Include all related columns so a record stays together. Filtering hides rows that fail one chosen column condition; applying another filter replaces the previous filter. Clearing it restores rows hidden by that native filter while preserving rows you hid manually.

**Clean and transform** finds/replaces text, fills arithmetic series down/across, removes duplicate rows while retaining the first occurrence, and copies ranges. **Named ranges** creates workbook-scoped or current-sheet names used by formulas. Deleting a name can cause dependent formulas to return `#NAME?`.

**Goal Seek** changes one numeric input to make a formula reach a chosen result within input bounds. It commits only a converged solution. Failed convergence leaves the workbook unchanged, and Undo restores a successful input change.

**Data validation** sets literal lists, integer/decimal bounds or text-length bounds. A cell with a supported literal-list rule shows a dropdown: click its arrow or press **Alt+Down**, then choose a value. Invalid cell edits are rejected atomically, including a batch containing other valid edits. Native entry preserves unsupported imported rules and refuses changes when it cannot evaluate them safely. List entries cannot contain commas, quotation marks or newlines. Conditional-format preview supports constant numeric comparisons and text containment; other imported rule types are retained without full native preview.

**Recalculate workbook** evaluates supported formulas with the managed ClosedXML engine. It calculates ordinary and shared formulas, supported fixed-array expressions, cross-sheet names and local table structured references while retaining their original formula syntax in the saved file. Fixed arrays have a fixed output rectangle; this is not a claim of complete dynamic-spill or Excel function coverage. What-if data tables, external-data refresh and VBA are not calculated. Unsupported results and dependent calculations are explicitly unavailable rather than fabricated or silently taken from stale caches.

<a id="sheets-section-5"></a>

### Formula tracing and pictures

Select a cell, then use **Formulas → Trace precedents** to list its direct source ranges or **Trace dependents** to find formulas that reference it. Click a result to select the corresponding sheet/range. Local defined names, table references, shared followers and fixed-array outputs are resolved. Dynamic `INDIRECT`/`OFFSET`, external or unsupported references are marked incomplete. This is a direct-reference list, not a live dependency-arrow overlay.

**Insert → Pictures → Picture in cell** inserts a PNG/JPEG/GIF into an empty cell using Excel’s native rich-value image metadata. It follows cell size, copies, and safe row/column changes. Typing a new value replaces that cell’s picture. **Picture over cells** creates a normal anchored drawing. In the same menu, choose a drawing’s **Position and crop** to change its cell anchor, pixel offsets, dimensions, rotation, and crop percentages. Cropping keeps the original embedded image bytes. These supported pictures appear in the grid and native PDF output. Linked images are retained but never downloaded. Unsupported formats/effects, grouped pictures and picture-note backgrounds may remain in the source without a complete native preview.

Click a picture over cells to select it and open **Picture Format**. Drag it to move, drag its lower-right handle to resize, or use the arrow keys to nudge it; Shift uses larger keyboard steps and preserves proportions while resizing. Picture Format provides position/crop, quarter-turn rotations, reset crop and delete. Each committed move or resize can be undone. Grouped drawings retain their original metadata but cannot be individually rearranged when that would disturb the group.

Pictures are limited to 16 MiB and 40 megapixels each; a preview loads at most 1,000 images and 64 megapixels in total. CSV/TSV cannot carry pictures.

<a id="sheets-section-6"></a>

### Charts and pivot tables

Use **Insert → Chart** to create column, bar, line, pie, doughnut, area, scatter, bubble, radar, stock, surface or combination charts. Read the source-layout hint in the menu: most charts use categories then numeric series; scatter uses X then Y columns; bubble uses X then Y/size pairs; stock uses category then Open/High/Low/Close. Standard caches follow cell changes. The shared native vector renderer also previews imported chartEx funnel, waterfall, histogram, Pareto, box-and-whisker, treemap and sunburst charts, although the editor does not author chartEx. Source date labels, theme colors, supported rotated axis labels and chart data tables are rendered. Secondary pie splitting and full 3D projection remain limited and generate notices. Open **Charts, pivots and slicers** below the grid to inspect objects.

Use **Insert → Pivot table** with a source range including headers. Enter row-field names, optional column-field names, a value-field name and aggregation, then choose an existing destination sheet and empty start cell. The engine creates standard pivot definitions/caches and a visible summary. After source changes, use **Refresh pivot**. Output cells cannot be overwritten directly, and refresh will not expand across unrelated user data. Delete the pivot to reuse its output area. Imported pivot layouts remain preserved; native refresh is available for pivots created by Nawa.

Charts are visible at their cell anchors in the worksheet. Select a chart to open **Chart Format**; drag its title strip to move it, drag the lower-right handle to resize, or use arrow keys to nudge it. **Size & position** also accepts an anchor cell and dimensions. Moves and resizing update the saved drawing and each form a single Undo step. Selecting a cell in pivot output opens **PivotTable Analyze**, with supported refresh, slicer insertion, selection and removal commands. The object panel below the grid remains available for inspection.

The UI exposes sum, count, average, minimum and maximum. Supported agent operations also expose multiple value fields and additional numeric aggregates. Chart sources support up to 20 series and 10,000 data rows; pivot output is bounded to 100,000 cells.

<a id="sheets-section-7"></a>

### Slicer controls

After creating a native pivot with a row or column field, use **Insert → Slicer**. Choose the pivot, filter field, caption, and the anchor used by its standard Excel control. The slicer appears on the worksheet: click a member to filter immediately, or hold **Ctrl** while clicking to change a multi-selection. At least one member remains selected. Drag its caption to move it or its lower-right handle to resize it. Selection opens the **Slicer** contextual commands for size/position, member selection, clearing the filter and deletion. Expand **Charts, pivots and slicers** to search members, select one or more values, and **Apply selection**. Multiple slicers on different fields intersect. In that panel, **Select all / clear filter** prepares all members; click Apply to clear the field's filter.

Filtering recomputes the visible pivot summary while retaining its complete source cache and standard slicer bindings. **Refresh pivot** incorporates source changes and keeps the cache identity. A selection whose member disappeared is rejected for review instead of silently changing meaning. Deleting a native slicer clears its own filter; delete connected slicers before deleting their pivot or worksheet. Native editable slicers target one Nawa-created pivot’s row/column field. Imported table, OLAP, multi-pivot or other unsupported bindings retain their original state and display a restriction rather than pretending to filter them.

<a id="sheets-section-8"></a>

### CSV, TSV, PDF and printing

The **Data → Sort / filter** menu includes **Import CSV / TSV**, which accepts a file or pasted quoted data, delimiter and starting cell. Replacing occupied cells requires the overwrite option. Leading-zero identifiers and formula-like strings remain text. Its **Export CSV/TSV** actions, also available through the common **Convert** menu, export the current worksheet's formatted values; they do not preserve workbook styles, multiple sheets or chart objects. Formula-like text receives an apostrophe to reduce accidental formula interpretation in another spreadsheet application.

**Page Layout → Paper / margins / print area** uses the workbook’s saved print setup by default: print areas, repeated row/column titles, paper, margins, orientation, scale/fit, centering, manual breaks, page order, and text header/footer fields. Turn that option off to preview custom A4, Letter, Legal, Tabloid, A3, A5 or B5 settings, range, scale, repeated leading rows and optional grid/headings/charts. **Apply page layout** changes the current session’s output options; **Save page setup in workbook** writes them into the workbook. Header/footer fields include `&L`, `&C`, `&R`, `&P` (page), `&N` (pages) and `&A` (sheet). Header pictures and some complex drawing effects remain outside native print coverage.

**Page Layout → Export PDF** creates paginated sheets with formatted values and cell styles. Hidden/filtered rows and columns are omitted. Supported charts receive separate pages. Review merged cells crossing page boundaries, unusually large cells, font substitution and complex imported drawings. Unsupported formula results print as `#UNAVAILABLE`; unsupported charts receive a notice instead of a misleading partial drawing. A worksheet PDF range is limited to 250,000 cells and 500 pages.

The shared **Print** command prints a current PDF snapshot, including applied unsaved cell edits. Windows opens its native printer dialog. Linux and macOS use configured CUPS queues with printer, page range, copies and duplex choices. A submitted receipt means the operating system accepted the job; it does not confirm physical output. No Node, npm, Rust or Python runtime is required for these workflows.

<a id="sheets-section-9"></a>

### File chat, languages and practical limits

**File chat** shares the current applied document snapshot with the agent. The agent can inspect concrete capabilities, read cells and propose supported edits. Review changes and choose Save when you want them written to disk. A chat response by itself is not proof that a workbook changed.

The Nawa AI selection actions open a sidebar conversation for the actual selection. A cell selection supplies its worksheet, range, visible text and document revision, including the current captured entry. Selecting a floating chart, slicer or image supplies that object's identity, anchor and readable description instead of the previously selected cells. Selection chat excludes the rest of the workbook and prior conversation content. Choose at most 10,000 cells and 64,000 text characters; larger selections are rejected so you can choose a smaller scope or use file chat. An image description or object identifier alone does not give the model the image's pixels.

The editor and guide support English, Japanese and Arabic; change the language in Settings. Cell coordinates retain their standard left-to-right order while text uses the appropriate script direction. Formula names and A1 references follow Excel syntax.

Calculation is bounded to one million stored cells, cell-edit batches to 10,000 cells and most range operations to 100,000 cells. Delimited input is limited to 16 MiB; binary/OpenDocument sources to 64 MiB with additional expansion and used-range limits. Protected or signed packages can limit editing. Open the **Format support** information button for the current file's warnings. See [Tabs and windows](#tabs-and-windows) and [Data analytics](#knowledge-analytics).

<a id="slides"></a>

## Presentations

The native slide editor has rendered slide thumbnails, a visual canvas with in-place text editing, an optional **Format object** pane, and expandable **Speaker notes**. Its Office-style ribbon groups actions under **Home**, **Insert**, **Draw**, **Design**, **Transitions**, **Animations**, **Slide Show**, **Review** and **View**. Selecting an object also exposes **Shape Format**, **Picture Format**, **Table Design**, or **Chart Design** as appropriate. Home manages text, slides and selected objects; Insert includes the DrawingML shape gallery, tables, pictures, charts and media. Review opens presentation-wide replacement and speaker notes. View exports a current PDF or the selected slide as PNG, checking document/draft freshness before writing.

The ribbon has full, compact and collapsed modes. Use the compact button or **Ctrl+Alt+K** to switch command density, and the arrow or **Ctrl+F1** to collapse or expand the command band. The chosen density is remembered. Commands remain in the ribbon, with scrolling when needed; tab headers stay on one scrolling row.

The quick-access controls share the tab row and provide **Save**, **Undo** and **Redo**. Undo and Redo first act on the active text editor's native history; applied object and slide changes use document history. Open **File** at the start of the ribbon for **Save as**, opening/creating documents, print, conversion/export, format support and closing the tab. Conversion, file chat and other document actions remain available from the same ribbon chrome and File menu.

<a id="slides-section-1"></a>

### Open and arrange slides

Open PPTX, PPTM, PPSX, PPSM, POTX, or POTM. ODP and OTP use the native OpenDocument adapter. Legacy PPT, PPS, and POT use Nawa’s native C# MS-PPT/OfficeArt importer; no Office, LibreOffice, Node, or external conversion process is required. Imports open as editable copies that require Save as to PPTX; the original is retained.

Select a slide thumbnail to open it. Use Ctrl/Shift selection to choose several slides, drag the selection to reorder it, or use **Alt+Up/Down**. The thumbnail context menu also provides move, duplicate, delete and presentation actions. **Ctrl+D** duplicates the selected slides with their notes and editable chart data; **Delete** removes the selection while retaining at least one slide. Each batch action is one document edit that can be undone.

**Design → Background / size / order** changes the slide background and dimensions. **Use the layout’s placeholder positions** resets inherited placeholder placement when applying an existing layout. Master decorations, layout styles and group transformations are resolved for preview. **Design → Themes** applies real theme colors and font defaults; direct object formatting can override them. **Edit slide master** changes the linked master's background and title/body/other text defaults, inserts shared text, and edits or removes supported top-level text/shape/picture objects. These edits affect every slide using the same master or layout. Use master background on this slide removes its individual background override. Coordinates are inches. The master editor does not individually edit nested group members or live fields, or create arbitrary new masters/layouts.

<a id="slides-section-2"></a>

### Edit objects on the canvas

**Draw** provides Pen, Highlighter, Stroke eraser and Select. Choose a color and width, then drag on the slide. A completed gesture becomes an editable vector shape, and the translucent highlighter uses 35% opacity. The eraser removes the whole stroke you touch; Clear slide ink removes only ink. Select returns to ordinary move/resize controls. Each gesture supports document Undo/Redo and is included in saved PowerPoint, PNG and PDF output. A stroke supports up to 4,096 points and 0.25–36 point width; draw shorter strokes if the limit is reached. Pressure variation and handwriting recognition are not supported.

Use **Text box**, **Shapes**, **Picture**, **Table**, or **Chart** to insert an object. Select it on the canvas, drag to move it, use any of its eight handles to resize, or use the upper rotation handle. Hold Shift to constrain movement, preserve resize proportions, or rotate in 15-degree steps. Moving objects snap to slide and object edges/centers; hold Alt to move without snapping. Arrow keys nudge by one canvas pixel, Shift+Arrow by ten, and Alt+Arrow rotates the selection.

Ctrl/Shift-click adds objects to a selection; Ctrl-click a selected object removes it. Drag a rectangle on empty canvas to select enclosed objects, or use **Ctrl+A**. The context menu and **Arrange** commands copy, cut, paste, duplicate, delete, change stacking order, align and distribute the selected objects. **Ctrl+C/X/V** copies and pastes real objects, including their embedded pictures, charts and media; **Ctrl+D** duplicates and **Delete** removes the selection. With a text caret active, clipboard commands act on the selected rich text instead. Pasting plain text on the canvas creates a new text box.

**Ctrl+G** creates a real PowerPoint group and **Ctrl+Shift+G** ungroups it. Move, resize and rotate the selection together, or use the contextual ribbon. Ungrouping preserves editable child identities and supported transforms. An operation that would introduce unsupported shear or unequal text stretching is rejected with an explanation, leaving the group intact. Group children are edited after ungrouping. Shared master/layout objects use the dedicated master editor.

Open **View → Format pane** when you need numeric positions, dimensions, media or advanced object settings. The pane starts closed and moves below the canvas in a narrow workspace. Its object-text field is a summary; direct text editing takes place on the slide.

<a id="slides-section-3"></a>

#### Edit rich text on the slide

Double-click a text object, or select it and press **F2** or Enter. A native rich-text editor opens inside the object with a caret, text selection and input-method support. Select characters and use Home font, size, bold, italic, underline, strikethrough and color controls to format that range. Alignment, lists and indentation act on the active paragraphs. Without a caret, text-format commands apply to the selected text object or selected table cell. Clicking ribbon controls preserves the text selection.

**Escape** leaves the caret while retaining the draft and its visible formatting. **Ctrl+Enter** applies the draft; Apply or Save also writes it. Formatting is saved as actual DrawingML runs and paragraphs, preserving untouched properties, links, theme references and text-body metadata. Live fields are protected against ordinary text replacement or deletion. Their surrounding text remains editable. Native Undo/Redo works while editing; after applying, document Undo/Redo restores the serialized change.

<a id="slides-section-4"></a>

#### Edit table cells and layout

Insert a table from tab-separated rows. Click a cell and double-click or press **F2** to edit its rich text in place. **Tab** commits the cell and opens the next editable cell; **Shift+Tab** moves backward. **Table Design** provides insertion/deletion of rows and columns, distribution of row heights and column widths, merge/split, cell shading and vertical alignment, header rows and banded rows. Structural table changes and cell edits support Undo and saving.

The canvas and PDF use the saved column widths, row heights, merged areas, right-to-left column order, cell margins, rich text, fills and borders. Built-in and embedded table styles resolve theme colors and first/last row, column and banding rules. New tables save a standard PowerPoint table style. Cell picture/pattern fills, 3D bevels and complete Office automatic row-height behavior are not reproduced.

Charts support column, bar, line, pie, doughnut, area, scatter, bubble, radar, stock, surface and combination authoring. The menu explains each data layout and loads the current chart’s data when editing. Supported imported chartEx funnel, waterfall, histogram/Pareto, box-and-whisker, treemap and sunburst data can also render. The shared vector renderer uses source date labels, theme colors, supported rotated axis labels and chart data tables. It retains the original chart parts and does not refresh external workbooks. Secondary pie splitting and full 3D projection have explicit limits.

<a id="slides-section-5"></a>

### Notes and presentation mode

Expand **Speaker notes** and enter notes for the selected slide. They remain a draft until the document applies or saves its edits; changing the selection keeps each slide's notes attached to that slide.

**Present** opens a full-screen native timed slideshow at the selected slide. Right/Down/Space/Page Down or a left click runs the next click-animation group, then advances the slide if click advance is enabled. Previous/Left/Up/Page Up returns to the previous slide. **Pause** or P pauses the timeline and currently playing media; Resume continues. Escape closes the show. Automatic slide advance and per-slide narration are honored when timings/narration are enabled in the presentation.

<a id="slides-section-6"></a>

### Transitions and object animation

Under **Slide → Transition**, choose none, cut, fade, push, wipe, split, cover, pull or zoom, its direction and duration, and optional timed advance. Select an editable object and open **Animation** in its inspector. Choose appear, fade, wipe, motion, rotate, scale or fill color; then on-click, with-previous or after-previous timing, delay, repeat and optional auto-reverse. Apply replaces that object’s effects unless Append is checked. Clear removes its effects while protecting unrelated targets. Motion paths use slide-relative `M/L/C/Q` coordinates; they are not file paths.

These are standard PowerPoint timing parts with real native playback. Imported effects that require unsupported expressions, triggers or filters remain in the file and produce a limitation notice; some visual filters use a stated fade fallback. This is not full parity with every PowerPoint animation preset.

<a id="slides-section-7"></a>

### Embedded audio, video and narration

**Media** embeds a local audio or video file, up to 32 MiB. Select it and use **Preview media**, or click its visible play control during the slideshow. The native player provides play/pause, seek and volume. Narration and another media object can play together. Windows packages include the native VLC decoder; Linux/macOS report unavailable playback when native libvlc is absent. Remote linked media is retained without fetching its URL, and playlists/unsupported containers are refused.

Use **Narration → Record narration** on Windows to open the recording window. Recording begins only when you press **Record**. Pause excludes that time from the WAV; Resume continues the same take. Stop lets you review it, choose New take or **Use recording**. Recording uses the default microphone and is bounded to about 17 minutes per slide. **Import WAV narration** works on every desktop platform. **Advance after narration** saves automatic slide advance using the WAV’s measured sample duration. Replacing/removing narration changes only that slide’s narration and its playback events; other audio and animations remain. Closing the recording window releases the microphone. PDF and PNG are static snapshots and do not include audio playback.

<a id="slides-section-8"></a>

### Picture crop and 3D models

Select a picture and use **Crop** to change edge percentages or reset cropping. The original image bytes remain embedded. **3D model** imports a bounded local `.glb`, renders its geometry with native C#, and stores a PowerPoint-compatible 3D object plus a raster fallback. The object inspector lets you rotate and zoom the view; this updates the fallback while retaining the original GLB. Static geometry, base-color textures, morph weights and skin bind poses are supported. Animation tracks, Draco compression and full PBR effects are not played. Required unsupported extensions are rejected explicitly. Models never fetch external buffers or textures.

<a id="slides-section-9"></a>

### Export, print, and save

**Export PDF** exports all slides. **PNG** exports the selected slide. Print or Ctrl+P prepares the current visual snapshot and opens the system print workflow. Outputs are separate files; exporting does not mark the source presentation as saved.

Save writes the presentation; Save as chooses another compatible file. Original import files remain intact. If another application changes the file, the save stops and retains local work. Unsaved work participates in recovery. Review recovered copies before saving, especially if the source moved or changed.

The renderer resolves theme colors/fonts, master/layout inheritance and nested group transforms, and uses native text shaping for mixed Latin, Japanese and Arabic. All 187 standard DrawingML preset paths and supported custom paths render as geometry. SmartArt uses its saved diagram drawing when present; without one, a clearly identified semantic node-text fallback is shown. The table limits listed above, advanced effects, vertical glyph orientation and font substitution can still differ from PowerPoint. Read the current rendering warnings and review exported output. Nawa does not execute presentation macros.

Use **File chat** to inspect the current presentation or request reviewed slide operations. Home AI actions and **Chat about selection** open the sidebar composer with the selected objects or the currently edited table cell, including unsaved text. A slide-text capture covers its text object; it does not claim to send only the highlighted character range. Selection chat validates the document revision and draft generation before sending. See [Files](#file-ops), [Tabs and windows](#tabs-and-windows), and [AI panel](#ai-panel).

<a id="slides-section-10"></a>

### Import a legacy PowerPoint presentation

Open the PPT, PPS, or POT file normally. The importer follows the current saved slide order and reconstructs real editable text, supported autoshapes and freeforms, master decorations, picture bytes and cropping, supported fills, lines, bullets, numbering, and text-run formatting. Group members keep their transformed positions but are flattened into individual shapes. Review the import warnings, select and edit the converted objects, then use **Save as** to create a PPTX file. Export and print use the same native renderer as other presentations.

Encrypted, corrupt, excessively nested, or oversized inputs stop with an explicit error. The native legacy adapter does not recreate old speaker notes, animation timelines, transitions, hyperlinks, OLE behavior, shadows/3-D effects, or unsupported header/footer fields. It never runs or copies macros. Original fonts and advanced effects can change appearance, so review the output before sharing it. These restrictions concern importing the old binary format; they do not disable editing features available in a modern PPTX.

<a id="pdf"></a>

## PDF pages, forms, text, OCR and signatures

Open a PDF in **Files**. Nawa displays the actual page beside its operation inspector. The native ribbon contains **Home**, **Edit**, **Pages**, **Comment**, **Forms**, **Protect** and **OCR**. Choose a ribbon action to open the corresponding page, form, text, redaction, OCR or signature tools in the inspector. Home contains the page control, AI-region selection and Stop. Pages contains rotation, blank-page insertion and merge. Stop cancels an active operation.


<a id="pdf-section-1"></a>

### Text objects and page navigation

The **View** ribbon controls zoom, Fit width and the page-thumbnail pane. Click a thumbnail to change the current page. File and quick actions share the tab row; Ctrl+F1 collapses the command band and Ctrl+Alt+K selects its compact density.

With **Edit objects** active, double-click a text object or select it and press **F2/Enter** to edit it in place. Enter applies the edit; Escape cancels it. Save includes the current text draft. The operation changes the existing text object and retains its font, color and transform; it does not reflow a paragraph. Unsupported glyphs, multi-line replacements, unsafe font mappings or spacing that cannot be verified after reopening produce an explicit error and retain the draft. Use the separate Add text workflow with a suitable font when necessary.

A PDF can store a visible line as many separate glyph objects. The selected object is the actual edit scope; this tool does not automatically reconstruct or merge a whole sentence.

<a id="pdf-section-2"></a>

### Save and review changes

Edits change the open document in memory. **Save** writes them to the original file; **Save as** keeps a separate PDF copy. **Undo** and **Redo** use the current session's retained history. Switching tabs keeps open work available. Closing unsaved work asks whether to save, discard or cancel; a canceled or failed save keeps the document open. External changes or stale revisions stop unsafe overwrites and preserve your draft.

The **Format support** information button lists warnings and limits for the file. Signed PDFs, PDFs containing signature fields and encrypted PDFs are protected from editing. Password entry for encrypted PDFs is not provided. A page that cannot be rendered reports an error.

<a id="pdf-section-3"></a>

### Pages and annotations

Choose **Pages → Reorder / extract / remove**, enter the complete page order, such as 3, 1, 2, and choose **Apply order**. Every current page must appear exactly once. **Merge PDFs** selects a PDF and appends its pages. Sources whose encryption or signatures would be lost are refused. **Comment → Page notes** opens the same inspector's annotation controls.

The **Pages to export or remove** field accepts page numbers separated by commas, spaces or semicolons. **Export selected pages…** writes a new PDF in that order. **Remove selected pages** changes the current document; at least one page must remain.

Existing notes appear with **Remove annotation**. Enter a **New page note** and choose **Add note** to create a real PDF note. Notes and highlights remain annotations readable by compatible applications. They do not remove underlying content.

<a id="pdf-section-4"></a>

### Forms

Choose **Forms → Fill / create / flatten fields** to list AcroForm fields. Enter values and use **Apply** or **Save**; field edits participate in the normal unsaved-document workflow. Choice fields show accepted options. Required, read-only and length restrictions are validated. **Flatten all form fields** makes the field appearances permanent page content and removes their editable controls.

Expand **Add field to selected area** to create a text field or checkbox. Supply a unique name, type and area, then choose **Add field**. XFA forms are not edited by this engine.

<a id="pdf-section-5"></a>

### Text and areas

Choose **Edit → Find / replace / add text**. **Find text on this page** and **Replace with** perform a real content replacement on the selected page. Matching old glyphs are removed and replacement text is fitted into their area. The tool does not reflow complete paragraphs. **Highlight matches**, also reached from **Comment → Highlight text**, adds highlights on that page. Entering a Find query alone does not change the document or mark it as unsaved.

Fill **Add text in an area**, select its area and choose **Add text**. Drag a rectangle on the page, or enter X, Y, Width and Height in unrotated PDF points from the bottom-left corner. Page rotation and crop offsets are handled automatically. Area values are shared between tools. Choose a local TTF/OTF font for additions whose characters are unavailable in the default font, including Japanese or Arabic. The font must contain the required glyphs; inspect shaping, fit and alignment.

<a id="pdf-section-6"></a>

### Select, move and resize page objects

Turn on **Edit objects**, then click existing text, a picture, a vector shape or a group on the page. **Shift-click** adds or removes objects from the selection. Drag the selection to move it; drag its lower-right handle to resize it. Hold **Shift** while resizing to preserve its proportions. The selection remains active after an edit, so the arrow keys can move it by one PDF point; **Shift + arrow** moves it by ten points. The **Position and size** section also accepts an exact target rectangle for **Apply to selected objects**.

Right-click a selection to **Copy selected text**, **Bring to front**, **Send to back** or **Delete selected objects**. These actions edit actual page content and retain existing fonts and graphics when moving or scaling. They do not cover an old object with a new rectangle. A form XObject is treated as a whole group; its shared children are not changed independently. Ordinary object deletion does not sanitize hidden information. Use **Redact** when the purpose is removing sensitive content.

Each completed move, resize, deletion or stacking operation participates in **Undo**. Stale selections are rejected if the document changes. Turn off **Edit objects** to return to area selection for the other tools.

<a id="pdf-section-7"></a>

### Redaction

**Redact** removes underlying content. **Remove text everywhere** matches text across the document. **Remove selected area** removes content within the current page rectangle. Review the text or area and tick the confirmation checkbox first. Changing the selection clears that confirmation.

Redaction rewrites the PDF and also removes hidden metadata, embedded attachments and active content. It can affect content overlapping the selection. Inspect affected pages, save a reviewed copy and reopen it before sharing. A note, highlight or white rectangle is not redaction. Undo can restore the prior state while it remains in session history.

<a id="pdf-section-8"></a>

### Windows OCR for scanned and mixed pages

OCR uses the Windows system recognition API. Install and launch the signed Nawa MSIX package on Windows 10 version 2004 or later, and complete the normal PC approval flow. The portable application lacks the package identity this Windows API requires. Linux and macOS still read embedded document text, but no OCR provider is configured there.

In **OCR**, choose **Automatic — Windows preferences** or a language actually listed as installed. English, Japanese and Arabic are available only when the installed Windows recognizers support them. To add a supported OCR language, open Windows **Settings → Time & language → Language & region**, install its **Optical character recognition** capability, then choose **Refresh languages** in Nawa. Nawa does not bundle language models, combine multiple recognizers in one request or silently substitute a missing selected language.

**Recognize this page** runs locally and displays the recognized text and actual recognition language. Windows does not provide a confidence score, so none is invented. Compare words and numbers with the page, tick **I reviewed the recognized words**, and choose **Add searchable text layer**. The layer contains invisible selectable words at their recognized positions while preserving the visible page. Adding it requires the same page and revision that were reviewed. Rotated pages are supported. Bundled fonts cover English, Japanese and Arabic searchable text; another script can use an explicitly selected compatible font. **Stop** cancels active recognition.

Mixed pages retain their embedded text once. Nawa detects raster image regions, recognizes the page, and omits OCR words already covered by native text at the same location or outside those raster regions. A repeated word in a different image location is retained. File extraction and Knowledge indexing keep page numbers, actual OCR language/provider and partial-extraction warnings. Automatic extraction attempts OCR on up to 100 scanned or mixed pages per document. If OCR is unavailable, existing embedded text remains readable and uncovered image content is reported.

Recognition accepts images up to 40 million pixels, 12,000 pixels per side and 64 MiB of encoded data. Large images are recognized in overlapping tiles where needed; review reading order across tile boundaries. Each recognition request has a 45-second deadline. Use smaller images or fewer pages when a budget is reached.

<a id="pdf-section-9"></a>

### Read text in a standalone image

Open a supported raster image from **Files**. Use **Fit**, **100%**, the zoom slider or **Ctrl/Command + mouse wheel** to inspect it; the middle mouse button pans. Expand **Text recognition**, choose an installed language and run **Recognize text**. Review the result, then use **Copy text**. **Cancel** stops recognition. The image itself stays unchanged. The same Windows package, approval and language requirements apply. Extraction and file chat can also read image text when OCR is ready.

<a id="pdf-section-10"></a>

### Convert a PDF into an editable Office file

Choose **Convert** in the document toolbar, then select **Word document (.docx)**, **Excel workbook (.xlsx)** or **PowerPoint slides (.pptx)**. For scanned content, enable **Recognize scanned text with Windows OCR** and select an installed language. Choose **Choose output file…** and a new destination. The source PDF and other open documents are protected from overwrite.

Word output reconstructs editable paragraphs, inferred tables and pictures. Workbook output creates a worksheet for each PDF page, converting detected tables into cells and retaining other text in reading order; it does not recover original spreadsheet formulas. Presentation output creates a slide for each page with editable text, tables, vector paths and pictures. Converting a PDF reconstructs its content; it cannot recover the original Office source or preserve every font, clipping effect, reading order or page break. Review the output and conversion warnings. A PDF signature is not transferred to the new Office file.

Conversion accepts up to 500 pages and applies image and output-size budgets. OCR is optional; without it, a scanned page's pictures can be retained while its image text remains uneditable. Conversion and document automation run through the native C# engines.

<a id="pdf-section-11"></a>

### Digital signing

In **Sign**, choose **Sign and export…**, select a PKCS#12 .pfx or .p12 certificate, and enter its password and optional reason. The native dialog signs a captured document snapshot and asks where to save it. This export leaves the open original unchanged. Apply pending editor changes before preparing the snapshot.

This creates a cryptographic PDF signature. Certificate and password inputs stay local and are not included in agent operation arguments. Signature details report integrity where it can be checked. Nawa does not validate certificate trust, revocation or the signer's real-world identity; recipients should verify these in their trusted PDF application. A signed export reopens read-only in Nawa.

<a id="pdf-section-12"></a>

### File chat and limits

**File chat** provides the current document snapshot to the agent, which can inspect available operations and request approved edits. Certificate entry remains in the native signing dialog. A chat answer alone is not an edit; review the document and save when ready.

To discuss a specific area, choose **Select region for AI** and drag a rectangle. Then use **Ask about selection**. Only text intersecting that region is prepared; a sparse or scanned region includes a cropped PNG rather than the full page. Review the selection in chat before sending it to a model. Editing the document or selecting another page invalidates the old region. Object-editing mode and AI-region mode are separate selections.

Automation can query current object IDs with `documents.pdfObjects` or the CLI command `nawa pdf objects <file> --page 1`. The native MCP server exposes the same read-only `pdf_objects` tool. Object mutations require the current revision and IDs bound to the exact PDF bytes. See [CLI](#cli) and [MCP](#mcp) for root permissions and reviewed writes.

Files and results are limited to 64 MB; merge, page-count, image and OCR budgets also apply. Unsupported structures are reported explicitly. The interface and guide support English, Japanese and Arabic through **Settings**. See [Files](#file-ops), [AI models](#ai-models) and [Tabs and windows](#tabs-and-windows).

<a id="markdown"></a>

## Markdown: native block editing, source and PDF

Markdown opens in **Formatted**, a native block editor with rendered headings, lists, tables, code, Mermaid and equations. Choose **Source**, **Preview**, **Split** or **Formatted** from the ribbon. Switching views preserves the source.

**File**, Save, Undo, Redo and Print share the ribbon tab row. **Ctrl+F1** collapses or expands commands; **Ctrl+Alt+K** switches full and compact density. Commands scroll horizontally when space is narrow. **File → Auto save** enables saving existing editable files after the configured idle interval; new files and separate staged drafts still need an explicit save or apply.

<a id="markdown-section-1"></a>

### Edit a block directly

Select a block and press **Enter**, or double-click it, to edit supported prose with the native rich editor. Home formatting applies to that active block. Changes immediately join the normal document draft: use Undo/Redo and Save without a separate formatting-activation or Apply step.

Press **F2** to edit a block's exact Markdown. Complex blocks, such as code, Mermaid, equations, front matter or syntax that cannot round-trip through rich formatting, use this source editor within the block. Other blocks remain rendered. **Escape** leaves editing; use Undo to reverse a change.

Rich editing can normalize markup inside the edited block. The source before and after that block is preserved exactly, including neighboring diagrams and metadata. An advanced block no longer prevents ordinary paragraphs elsewhere in the document from being edited visually.

<a id="markdown-section-2"></a>

### Views and insertion

| View | Use |
| --- | --- |
| **Formatted** | Default native block editor; edit prose visually or a complex block as source. |
| **Source** | Edit the complete exact Markdown text. |
| **Preview** | Read the current in-memory source with the native renderer. |
| **Split** | Edit source beside preview and resize the two panes. |

**Insert** provides real link, image and table choices, together with code, Mermaid, equations and task lists. Images may use a reference or an explicitly chosen local file; the local embed option is bounded to 1 MB. **Outline** jumps to a heading. Source formatting operates on the actual selected characters; formatted operations use the active block.

<a id="markdown-section-3"></a>

### Open, save and chat

Open `.md` or `.markdown` from **Files**, or use **New document**. Save writes current source; Save as creates a separate file. A changed file on disk stops a conflicting save while preserving your draft. Closing unsaved work offers Save, Discard and Cancel. See [Files and formats](#file-ops) and [Tabs and windows](#tabs-and-windows).

**Nawa AI**, **Summarize** and **Polish** prepare a request in the file-chat sidebar for review and sending. Focused chat receives the active formatted block or the selected source characters, including unsaved changes. It labels block scope explicitly; it does not claim that only a character subset of a rich block was captured. **File chat** opens whole-file context separately.

<a id="markdown-section-4"></a>

### Diagrams, formulas and code

Use fenced code blocks with a language name for syntax highlighting. A fenced block labeled `mermaid` is sent to the native diagram renderer. Mermaid syntax support depends on that renderer; unsupported or invalid diagrams may appear as a source fallback in Preview.

Use `$ ... $` for inline math and `$$ ... $$` for display math. The native mathematics renderer supports its available LaTeX-style notation; it is not a complete TeX installation.

HTML embedded in Markdown does not execute scripts. The preview uses Markdown rendering rather than treating the file as a web application.

<a id="markdown-section-5"></a>

### Images and links

Local image references must resolve inside the Markdown file's folder or its subfolders. File or directory links that escape this boundary are rejected. Supported embedded image data and same-folder raster/SVG images can be displayed.

**Load remote content** is off by default. Enabling it permits remote HTTP/HTTPS images for this document view. It does not download those images into the Markdown file. Supported web and email links open only when activated.

Saving or using Save as preserves the references written in your source; it does not collect an asset folder or rewrite image paths. Moving a Markdown file can therefore change how its relative references resolve.

<a id="markdown-section-6"></a>

### Export PDF and print

Choose **Export PDF** in Preview or Split. Nawa renders the same native Markdown presenter used by Preview, including its diagrams, formulas, code styling and loaded images. The source revision and draft are checked during rendering and again before export; a source change invalidates the old result.

The PDF contains **selectable text and vector graphics** from the native preview:

- Pages use A4 proportions. Text and drawn shapes are not flattened into a page screenshot; embedded raster pictures remain raster.
- Text can be selected and searched, and supported visible web links retain PDF link annotations. Tagged PDF accessibility is not currently provided.
- Content beyond the visible preview is included across multiple pages.
- Fitting text lines and images are moved together at page boundaries. Objects taller than a page may span pages.
- Export is bounded to two million source characters, 100 pages and 64 MB.
- A diagram that cannot render or assets that do not finish loading produce an explicit error instead of a success claim.

Use the document **Print** command or **Ctrl+P** to send this rendering through the native print workflow. Inspect the resulting PDF or print preview when precise pagination matters. Keep the Markdown original and its assets for future editing; review PDF reading order and page breaks when they matter.

<a id="markdown-section-7"></a>

### Convert Markdown to Word or HTML

Choose **Convert → Word document (.docx)**, or use **View → DOCX**, then choose an output file. Nawa converts supported headings, inline formatting, lists, tables and links to editable Word content. The current in-memory source is captured, including current unsaved block or source edits. Conversion creates a separate file and does not save over the Markdown source.

The Convert menu's **Include relative images inside this source folder** option is off by default. Enable it to include supported pictures from that folder or its subfolders. Embedded base64 bitmap pictures are supported. Remote resources are not downloaded by DOCX conversion. Browser layout and embedded raw HTML are not reproduced; Mermaid and mathematical source remain text. Choose PDF to preserve their supported rendered appearance. **Convert → HTML** produces static HTML with script execution blocked. Review conversion warnings and the output before sharing.

<a id="markdown-section-8"></a>

### File chat and language

**File chat** opens an agent conversation for the current file. Current source and block edits are included before its snapshot is shared. Review proposed source changes before saving them to disk.

The interface and guide support English, Japanese and Arabic. Change the interface language in **Settings**. See [AI models](#ai-models) and [HTML](#html).

<a id="markdown-section-9"></a>

### Graph and backlinks

Use **View → Graph** or **View → Backlinks** in the ribbon to open **Links**. The graph shows local Markdown connections; **Backlinks**, **Outgoing links** and **Unresolved** list the corresponding documents or missing targets. Select a document in a list to open its editor and file chat.

The scan uses the closest registered workspace containing the document, or its containing folder when there is no registration. Save a new document first. Its current unsaved Markdown participates in the scan; other files are read from disk. Ordinary Markdown links, reference links and `[[wiki links]]` are supported. Ambiguous wiki names remain unresolved. Code examples, external URLs and paths outside the scanned root do not become document connections. **Refresh links** updates the view after source or external changes.

Scanning is bounded to 400 Markdown files, 10,000 directory entries, 16 MiB of text and 8,000 links, with a 1 MiB limit per file and a depth limit. Dependency/build folders and detected symbolic links/junctions are skipped. The drawing shows at most 60 documents and 160 edges; lists use the complete bounded scan. Limits and inaccessible files produce a visible warning, so an empty backlink list does not prove that no larger workspace document links here. This view does not rewrite or save source files.

<a id="html"></a>

## HTML: source, confined preview and PDF

Nawa edits the actual source of `.html` and `.htm` files. Source editing is native C#. The optional live HTML preview uses the operating system web component, with document scripts and remote requests disabled by default.

Choose Source, Preview, Split or Formatted from the ribbon. Save/Undo/Redo/Print share its tab row. Ctrl+F1 collapses commands, Ctrl+Alt+K switches full/compact density, and narrow commands scroll horizontally. File includes Save as and Auto save. Simple whole-body Formatted mode keeps its explicit Apply/Discard step; the element inspector below edits complex pages without whole-body conversion.

<a id="html-section-1"></a>

### Open, create and save

Open HTML from **Files**, or create it with **New document**. A new file starts with a small HTML skeleton. **Save** writes the source; **Save as** creates a separate file. Changing an extension does not convert the file.

The native **Home**, **Insert** and **View** ribbon tabs provide source formatting, find/replace, undo/redo, markup snippets and mode/export controls. Insert adds supported tables, links, image references, code, sections or buttons at the source selection. **Page skeleton** is restricted to an empty document so it cannot replace an existing page silently.

Unsaved source remains in the tab. If another application changes the file on disk, Nawa stops a conflicting save and keeps your work. Closing unsaved work offers Save, Discard and Cancel. See [Files and formats](#file-ops) and [Tabs and windows](#tabs-and-windows).

<a id="html-section-2"></a>

### Source, Preview and Split

**Source** edits tags, text, styles, comments and JavaScript exactly as text. Saving the source does not execute it or rewrite it through a visual DOM serializer.

**Preview** displays a prepared copy of the current source draft. **Split** places the editable source beside that preview; drag the divider to resize the panes. Changes refresh the preview after a short pause in typing.

Preview interactions do not replace the source. For example, script-created DOM elements or text typed into a web form are transient preview state, not saved HTML edits.

The native web component must be available. Windows uses WebView2; Linux typically uses WebKitGTK. If the component or an operation is unavailable, Nawa displays an error while keeping Source usable.

<a id="html-section-3"></a>

### Script and remote-content controls

Two separate options appear above Preview and Split:

- **Run document scripts** allows the document's scripts to execute in its preview. It does not enable Nawa's file, settings, connection or agent APIs inside that page.
- **Load remote content** permits HTTP/HTTPS resources and web connections. Leave it off to prevent the preview's external requests.

Both start off. Local script execution can be enabled while remote requests stay blocked. Enabling remote content does not, by itself, enable document scripts.

The prepared page has a restrictive content security policy. It cannot replace that policy, install a different asset base, submit a form, create a child frame, register a worker or navigate freely to a new page. Web and email navigation is intercepted; choose **Open selected link** to deliberately open a supported selected destination externally. New-window requests follow the same rule.

These controls govern this preview. Saving the HTML and opening it in another application uses that application's behavior.

<a id="html-section-4"></a>

### Local assets and preview limits

Nawa can embed supported images, local stylesheets and—when scripts are enabled—local JavaScript files. The asset must be inside the HTML file's folder or one of its subfolders. Parent-directory traversal, escaped traversal, network-file addresses and file/directory links that bypass this boundary are rejected.

Local stylesheet image and font URLs resolve relative to that stylesheet's folder while remaining inside the document folder. Local CSS imports are not followed. Responsive `srcset` references are disabled in the prepared copy, so an authorized `src` image is the fallback. Relative JavaScript module imports and a complete multi-file web application are not provided by this preview.

The prepared HTML, including embedded assets, is limited to **2 MB**. An oversized preview reports an explicit error; it does not truncate or overwrite the original source. Local asset references are also bounded. Preview is intended for reviewing documents, not for serving a complete website.

Save and Save as retain the source's paths. They do not copy assets, download dependencies or rewrite a site folder. Moving an HTML file can change its relative references.

<a id="html-section-5"></a>

### Select and edit an element

Choose **Insert → Select element**, then click an element in Preview or choose it in the native inspector list. The inspector edits that element's inner HTML and inline CSS. **Apply content** and **Apply style** update the exact source span while retaining surrounding CSS, scripts, siblings and document structure. Undo/Redo works for these edits. Save writes the resulting source. Source changes invalidate stale selections.

Only elements mapped to the original source can be applied; script-created preview DOM is not silently saved. Use Source for element attributes and empty elements. The inspector remains a source editor, not a full browser page-design application.

**Ask Nawa about element** captures only the selected element, including unsaved changes. **AI theme** prepares a whole-page redesign request using Minimal, Editorial, Technology, Playful or Dark; review the request before sending it. **Present** opens a presentation window; F11 toggles full screen and Escape closes it. The same preview permissions apply.

<a id="html-section-6"></a>

### Formatted editing without losing the original page

**Formatted** supports an explicitly enabled simple-content editor for ordinary text, headings, bold, italic, lists, quotes, links and basic tables.

HTML containing scripts, stylesheets, layout markup, images, comments, custom attributes or other unsupported structures stays in source editing. The Formatted view explains this boundary instead of replacing the page with a simplified body.

For eligible content:

1. Choose **Enable simple formatting**.
2. Type or use the formatting buttons. The original HTML stays unchanged while these edits are a separate draft.
3. Expand **Review generated source** to inspect the replacement.
4. Choose **Apply formatted edits**, then Save; or **Discard formatted edits** to keep the original.

Applying normalizes the simple body markup. For a complete HTML document, Nawa replaces only the body's original source span and retains the existing document envelope, head and title. Switching views does not modify either part.

Save, export and file-chat snapshots require a formatted draft to be applied or discarded first. If the original source changes while that draft is open, it cannot overwrite the newer source.

<a id="html-section-7"></a>

### Export PDF and print

Choose **Export PDF** in Preview or Split. Nawa first loads a new prepared snapshot of the current source and options. It waits for that exact page, its image completion and font readiness, then asks the native web component for a PDF.

The export is tied to the source revision and draft generation. Editing the source or changing preview options during rendering invalidates the result; changes made while choosing the destination are checked again. This avoids exporting an older browser page after recent typing.

With scripts enabled, the result captures the rendered page after script execution and readiness. Animation and continuous script changes are not a reproducible static layout. Review the PDF before relying on it. Browser print CSS and the operating system backend determine pagination and supported PDF details.

The preview has a 30-second readiness/print deadline and a 64 MB PDF bound. Some operating system web components may not implement PDF export; that produces an explicit error, and the HTML source remains available.

Use the document **Print** command or **Ctrl+P** for native printing of the same freshly rendered PDF workflow.

<a id="html-section-8"></a>

### Convert HTML to Word

Choose **Convert → Word document (.docx)**, or **View → DOCX**, to create an editable Word copy of the current source. Supported paragraphs, headings, inline formatting, lists, hyperlinks, tables and pictures become document content. The Convert menu offers an explicit option for relative pictures inside the source folder; it is off by default, and remote pictures/styles/scripts are never fetched by this conversion.

This conversion reads HTML source without running it. CSS page layout, scripted DOM changes, interactive controls and browser print styling are not equivalent Word features. Complex table row spans are flattened with a warning. Use the fresh-preview PDF workflow when the browser-rendered appearance matters, and retain the HTML original and its assets. A changed source revision or destination conflict blocks an outdated export.

<a id="html-section-9"></a>

### File chat, encoding and languages

**File chat** can explain source or propose edits. Ordinary text drafts are applied to the in-memory document before sharing its snapshot. Apply or discard separate formatted edits first. Review generated source and save only the changes you intend to keep.

Supported source encoding and its byte-order marker are retained by the document service. Unsupported encoding or binary input is rejected rather than guessed.

The interface and guide support English, Japanese and Arabic. Change language in **Settings**. See [Markdown](#markdown), [AI models](#ai-models) and [Files and formats](#file-ops).

<a id="ai-models"></a>

## AI models

Open **Settings → AI models** in the main content panel. **Local models** manages server profiles, downloads and binaries; **Remote APIs** manages endpoints and credentials. Model edits remain drafts until Save. Switching settings sections retains drafts, and closing the application checks unsaved changes. Conversations use the official Copilot SDK and its bundled runtime.

Gemini chat now uses the Copilot adapter for Google Interactions. Confirm that your endpoint and model support Interactions using the checkbox in the model form. Earlier GenerateContent profiles are not silently migrated; the model-list connection test does not establish this compatibility.

<a id="ai-models-section-1"></a>

### Add a model

1. Select **Add model** and enter a name you will recognize in the chat model selector.
2. Select the API protocol used by the service. Enter its API base URL and exact model identifier.
3. Enter the API key if the service requires one. Local servers often do not require a key.
4. Select the capabilities the actual model supports, set its output and context limits, and leave **Enabled** selected.
5. Select **Save**, then **Test connection** on the saved card. Choose a chat-capable profile in the chat composer or set its default in **Settings → General**. Image and embedding profiles are selected in their own settings sections.

| API protocol | Typical base URL | Use |
| --- | --- | --- |
| `openai` — OpenAI-compatible Chat Completions | `https://api.openai.com/v1` or your compatible server's `/v1` URL | Chat Completions services and local compatible servers |
| `responses` — OpenAI Responses | `https://api.openai.com/v1` | The Responses API, including supported reasoning and tool models |
| `anthropic` — Anthropic Messages | `https://api.anthropic.com` | Anthropic's native Messages API |
| `gemini` — Google Interactions | `https://generativelanguage.googleapis.com/v1beta` | Google's native Gemini API |

Use the model identifier supplied by your provider. A profile name is only a label. A subscription to a chat website does not supply an API key or API billing automatically. For a gateway, use the protocol and URL that the gateway documents.

**Test connection** requests the provider's model list. It checks reachability and authorization for that endpoint; it does not generate a message or certify every capability. A compatible service without a model-list endpoint may fail this test even if its generation endpoint works.

<a id="ai-models-section-2"></a>

### Capabilities and generation settings

Enable **Chat** for conversation profiles and **Tool calls** when the model supports function calls. **Image input** allows image attachments to be sent as images. **Embeddings** identifies a profile suitable for semantic knowledge search. **Generate images** identifies a profile for the image-generation controls; those controls require an OpenAI-compatible image API. These switches describe capabilities; they cannot add capabilities to a model.

Temperature controls variation when the provider accepts it. Maximum output tokens limits a response. Context window describes the model's available input and output budget. Use limits supported by the model. The Copilot SDK manages live conversation compaction and session resumption. Importing a conversation created by an earlier runtime uses a bounded history snapshot; Nawa retains the full visible conversation in SQLite even when only part of it enters model context.

Under the reasoning settings, leave **Reasoning effort** at its default unless the provider supports your chosen value. **Use the provider’s default temperature** is useful for models that reject that parameter. An explicit Anthropic thinking budget must be at least 1,024 tokens and smaller than maximum output tokens. Thinking budgets and reasoning levels are provider-specific; unsupported combinations return a provider error.

<a id="ai-models-section-3"></a>

### Image generation and editing

Create an enabled profile with **Generate images**, the image model's exact identifier, its API base URL, and any required API key. Select it in **Settings → Search & media** to save the default as `imageModelId`. The main Generate images page lets you choose a different image profile for that request. Image-only profiles do not appear in the chat model selector.

Nawa appends `/images/generations` to this base URL for text-to-image requests. Requests with up to four reference images use multipart upload to `/images/edits`. These are OpenAI-compatible images endpoints, independent of the profile's chat protocol setting. A working native Anthropic or Gemini chat profile does not supply native image-generation support. Verify the chosen image model supports the required endpoint, sizes, number of references, and account permissions.

On the native **Media** page, select an image model, enter a prompt and choose a supported size. You can attach up to four local reference images and request a transparent background. References use the image-edit endpoint; a transparency request does not guarantee that an unsupported provider returns an alpha channel. Check the preview before saving. See [Settings and media](#settings-integrations) for those workflows.

**Test connection** does not verify image quality, editing, transparency or billing access. Start with a small request supported by the selected image service.

<a id="ai-models-section-4"></a>

### Embeddings and credentials

An embedding profile can use an OpenAI-compatible embeddings endpoint or Gemini. Enter an **Embedding model** if it differs from the profile's main model; for an embedding-only profile the main model identifier can be used. Select the saved profile in **Settings → Knowledge**, then index the workspace. Anthropic chat profiles need a separate embedding provider.

Change **Embedding model revision** and reindex when a local or hosted embedding model is replaced behind an unchanged identifier. This prevents incompatible vectors being treated as the same index.

Keys are kept in the desktop's protected credential store: Windows uses protection tied to the Windows account; other supported development platforms use a password-encrypted profile vault. A vault password is not sent to model providers. When editing a profile, a blank API-key field preserves its saved key. Disabling a profile removes it from available selections. Deleting a profile removes its configuration and key; it does not delete conversations or downloaded model files.

For a model running on this computer, see [Local models](#local-models).

<a id="local-models"></a>

## Local models

Open **Settings → AI models → Local models** in the main panel. Three tabs manage **Profiles**, **Model files**, and **Binaries**. Nawa uses llama.cpp through an OpenAI-compatible local API and the same Copilot SDK harness used for hosted models.

<a id="local-models-section-1"></a>

### Start with the recommended model

The recommended chat preset is **NVIDIA Nemotron 3.5 Bolt E4B — UD-IQ3_XXS**, from `unsloth/NVIDIA-Nemotron-3.5-Bolt-E4B-GGUF`. Its file is `NVIDIA-Nemotron-3.5-Bolt-E4B-UD-IQ3_XXS.gguf`. Nawa does not download model weights when it opens.

1. In **Model files**, choose **Download recommended model**. Review the download size and progress. You can cancel the transfer.
2. In **Binaries**, choose **Find llama.cpp releases**, then a complete archive matching your operating system, processor, and GPU backend. Select **Download and install**. The runtime libraries stay together with the server executable.
3. In **Profiles**, choose **Create recommended profile**. Select the downloaded GGUF and installed `llama-server` executable. You can also browse files installed elsewhere.
4. Set the local port, context size, GPU layers and CPU thread count. `auto` GPU layers uses the server's default; `0` uses the CPU. One argument per line in Advanced options is passed directly to the executable, without a shell. Managed flags such as host, port and model must be changed through their fields.
5. Save, then **Start**. Nawa waits for the server's health endpoint before showing it as running. Startup errors and retained logs appear with the profile. **Stop** ends the process Nawa owns; **Restart** stops it before launching it again.
6. Choose **Use as default** or select the profile in a conversation. The first saved local chat profile becomes the default only if a default was not already configured.

The preset does not guarantee that every llama.cpp release supports this model architecture. Choose a suitable current server build and inspect its startup logs if loading fails. Memory use depends on the model, context size and backend. The model's actual tool-calling behavior determines how reliably it can carry out agent tasks.

<a id="local-models-section-2"></a>

### Download and manage files

Search Hugging Face by name, open an `owner/repository`, and choose a GGUF file from its catalog. Downloads are pinned to the repository revision shown by the catalog. Installation checks the published SHA-256, byte count and GGUF header. A mismatched or cancelled download is not installed. The recommended shortcut also checks its recorded publisher hash; a changed publisher file must be reviewed in the repository list.

Binary downloads come from official llama.cpp releases and require a published SHA-256. Archives are extracted into their own package directories; traversal, external links and special entries are rejected. In-package Unix library links are materialized from the verified included files. Complete packages can be removed through Binaries. Model files can be removed through Model files. A file in use by a saved profile must first be detached from that profile. Removing a profile keeps its downloaded files.

A download begins only after you select its action. Remote model API credentials are not sent to the model or binary download hosts.

<a id="local-models-section-3"></a>

### Chat and embedding profiles

Choose **Chat** or **Embedding** as the profile's purpose. Embedding profiles can specify pooling and have a separate default used by Knowledge. Changing an embedding model requires reindexing existing sources. The chosen server and GGUF must support that purpose; a checkbox cannot add model capabilities.

Enable **Start this server when Nawa opens** only for profiles you want started automatically by the desktop. Startup does not delay the main window. Each profile uses a distinct port. A running profile must be stopped before its launch settings are changed. Closing Nawa stops servers it owns; servers launched elsewhere are independent.

To connect to an existing local service without managing its files or process, use **Remote APIs → Add model**, select its API protocol, and enter its endpoint, for example `http://127.0.0.1:8080/v1`.

<a id="local-models-section-4"></a>

### Network and protection

Choosing a local model routes model requests to that endpoint. Web tools, cloud accounts and remote MCP servers remain separate connections. **Settings → General → MXC protection** can block agent-tool network access and restrict agent file/process access while retaining the explicitly configured model connection. The model server itself is an administrator-managed application process, not an agent command sandbox.

See [AI models](#ai-models) for provider settings and [Settings](#settings-integrations) for protection controls.

<a id="connections"></a>

## Connected accounts

Use **Settings → Connections** to connect Gmail, Google Drive, Outlook Mail, OneDrive and Microsoft Teams. Accounts are separate from AI model profiles. You sign in to Google or Microsoft in your browser; Nawa stores account tokens in the host's protected credential store.

The settings window and account controls are native desktop UI. Your default browser is opened only for the provider's sign-in and consent. Nawa does not ask you to paste a Google or Microsoft password into its settings.

<a id="connections-section-1"></a>

### Configure and connect

This distribution requires registered OAuth application credentials. If the provider card is not configured, choose **Application registration** and enter the application details supplied by your administrator or your own app registration.

Select **Save** to apply application-registration changes before connecting. **Discard changes** abandons the draft. Saving an application ID does not itself sign in or grant access to an account.

For Google, use a desktop application client ID and, when supplied by the registration, its client secret. Enable the Gmail and Drive APIs that you intend to use and configure the consent screen or test users. For Microsoft, use a public desktop application's client ID and the required tenant: `common`, `organizations`, `consumers`, or a tenant UUID. Microsoft client secrets are not used by this desktop flow. Register the desktop loopback redirect `http://localhost/oauth/callback`; Nawa selects an available local port during sign-in. The app registration and organization must allow the requested delegated permissions.

1. Select Google or Microsoft as the account provider.
2. Select the services you need and choose **read** or **read-write** access for each selected service.
3. Select **Connect account** and complete the provider's sign-in and consent in the browser.
4. Return to Nawa and inspect the account status and the access shown for each service. The provider may grant fewer permissions than requested.

Sign-in expires after five minutes. Use **Cancel** to stop a pending attempt. Use **Reconnect** if authorization needs renewal or you need additional service access; reconnect with the same account. To add a different account, use **Connect account**. Teams messaging requires an eligible work or school account; organization policy or administrator consent can block access. The built-in Microsoft integration uses the global Microsoft cloud.

<a id="connections-section-2"></a>

### What the agent can do

| Service | Read access | Additional actions with read and write access |
| --- | --- | --- |
| Gmail and Outlook Mail | Search messages, read bodies and attachment metadata, download file attachments | Create drafts and send new plain-text emails with attachments |
| Google Drive | Search files, download content, export supported Google documents | Upload a local file or text; replace content by an explicit file ID |
| OneDrive | Search the account's drive and download files | Upload files or text; replace content by an explicit file ID |
| Teams | List existing chats, joined teams and channels; read chat/channel messages and channel-thread replies | Send text to an existing chat/channel or reply to a specific channel message |

In a conversation, specify the account and outcome: “Find the latest three invoices in my work Outlook account, read their PDF attachments and summarize the amounts.” Reading uses the permissions you granted. Drafting, sending and uploading each require an approval showing the exact operation and arguments. Review recipients, account, content, attachments and destination before approving.

For a Teams channel reply, identify the team, channel and original message. Nawa uses that message's `replyToId` to read or post its thread replies. Chat messages and channel thread replies are separate destinations; review the target in the approval card.

A saved draft remains in the provider's mailbox. Open Gmail or Outlook to review and send it; this integration does not send an existing saved draft. Sending a message means the provider accepted the request, not that the recipient received it. If a send or upload is interrupted and the result is uncertain, inspect the provider before retrying. Nawa does not automatically repeat these writes.

<a id="connections-section-3"></a>

### Files, permissions and limits

Downloaded files are saved under Nawa's local connection-artifact directory and returned as file paths. Ask the agent to read the downloaded document with its document tools. A search hit, filename or attachment listing is not the file's contents. Text extraction can omit layout or unsupported content. Supported images, scanned PDF pages and image regions on mixed PDF pages can use the Windows system OCR provider when its package, PC approval and installed-language requirements are met. Embedded and recognized text are deduplicated by position. Review recognition warnings and important words or numbers; Windows supplies no confidence score. See [PDF](#pdf).

The document engines read modern Office packages, PDF, Markdown, HTML, supported text, images and email. OpenDocument (`.odt`, `.ods`, `.odp` and supported templates), binary spreadsheets (`.xls`, `.xlsb`), Word 97–2003 (`.doc`, `.dot`), RTF, legacy PowerPoint (`.ppt`, `.pps`, `.pot`) and Hangul HWP5/HWPX use native C# import adapters without LibreOffice. Imported files retain their original source and require Save as for edits; format and extraction limits still apply. Unsupported or encrypted attachments return explicit notices/errors. See [Files and formats](#file-ops) and [Install](#install).

Google Docs, Sheets and Slides normally export as DOCX, XLSX and PPTX. Export formats and provider-side limits still apply. Creating a OneDrive file fails on a same-name conflict; replacing existing content requires the file ID. Cloud connections do not automatically synchronize or mount folders into your workspace.

| Item | Nawa limit |
| --- | --- |
| Cloud download or upload | 25 MiB per file; provider limits can be lower |
| Outgoing email | Up to 50 recipients and 10 attachments |
| Gmail attachment total | 20 MiB before MIME encoding |
| Outlook direct attachment total | 3 MiB; use the provider's app for larger attachments |
| Teams message | 28,000 characters |

Mail deletion, calendar actions, automatic sending schedules, creating Teams chats and arbitrary SharePoint site discovery are not part of these tools. Use the provider's application for those operations. **Disconnect** removes Nawa's local account and tokens. To revoke consent at the provider as well, remove the application from your Google or Microsoft account permissions.

Content you ask the agent to analyze can be sent to your selected model provider. See [AI models](#ai-models) and [The general agent](#general-agent).

<a id="mcp"></a>

## MCP integrations

MCP connects the Nawa agent to tools supplied by another application or service. Configure these connections in **Settings → Integrations → MCP servers**. Use **Connections** for the built-in Gmail, Drive and Microsoft account integrations; use MCP when a separate server provides the tools you need.

<a id="mcp-section-1"></a>

### Add a server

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

<a id="mcp-section-2"></a>

### Use the tools in chat

Select an enabled model that supports tools and start a request describing the result you want. Enabled servers are discovered when a new agent run begins. If you add or edit a server during a run, use it in the next run.

Every MCP tool call displays an approval, including tools described by the server as read-only. Review the server/tool identity and the exact arguments. **Approve this action** permits that call. **Decline** returns a denial to the agent, which can explain or choose a different approach. Approval applies to the captured call; it is not a permanent permission for the server.

Tool outputs appear in expandable activity entries in the conversation and are supplied to the selected model. A tool's success message should describe the actual result. For an uncertain external write, inspect that service before repeating the request.

<a id="mcp-section-3"></a>

### Edit, disable or remove

Use **Edit** to change the transport or configuration, then save and discover tools again. Disable a server to stop offering its tools to future runs while keeping its configuration. Deleting a server removes the configuration and protected credentials and closes Nawa's client connection. Avoid changing a server while it has an operation in progress.

If discovery fails, check the program is installed, arguments and environment match its documentation, the HTTP endpoint accepts Streamable HTTP, and credentials are current. Local servers must reserve standard output for MCP messages; ordinary diagnostic logs belong on standard error. Remote servers can have their own availability, rate and permission limits.

These settings expose server **tools** to the agent. They do not provide a general browser for MCP resources or prompts. For built-in cloud account setup, see [Connected accounts](#connections). For reviewing actions, see [The general agent](#general-agent).

<a id="mcp-section-4"></a>

### Expose Nawa to another application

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

This server does not expose unrestricted application APIs, a network HTTP endpoint, or control over unsaved tabs in another desktop process. A granted mutation can still change real files: use the calling application's approval policy before sending it. See [Native CLI](#cli) for terminal commands and profile requirements.

<a id="settings-integrations"></a>

## Settings, media, skills, and profile import

Open Settings from the navigation pane or with Ctrl+,. Settings occupies the main content panel and has General, Connections, AI models, Search & media, Knowledge, Integrations, and About Nawa sections. Section changes retain drafts. Use Save or Discard changes; closing the application checks unsaved settings. Documents and conversations remain available in their tabs.

<a id="settings-integrations-section-1"></a>

### MXC protection

In General, enable **MXC protection** to apply a captured policy to new agent tasks. Protection is initially disabled to preserve existing workflows. The setting controls the actual execution boundary, not just whether approval cards are shown.

The active workspace and selected files become read grants. Add explicit read-only or writable folders as needed. Denied folders take precedence, and Nawa's credentials, approval records and runtime profile remain inaccessible through agent file tools. A write still requires its normal approval; approving a tool does not expand its filesystem grants. Commands and stdio MCP servers run through the real MXC backend: ProcessContainer on Windows, Bubblewrap on Linux, and Seatbelt on supported macOS hosts. C# host tools independently enforce the same file/network policy.

Choose blocked or allowed network access for agent tools. Allowed access includes local-network destinations. The explicitly configured model API is a separate host connection, so it remains usable while tool networking is blocked. This does not sandbox the entire desktop application or the administrator-managed local model server.

Set the command deadline and UTF-8 output limit. The limit applies separately to stdout, stderr and each MCP response. Desktop/clipboard isolation is requested on Windows and macOS; the Linux backend does not support that policy. The selected process API does not expose CPU or memory quotas; those are not claimed by this setting. **Check availability** inspects the native backend, while **Save and test isolation** saves the settings and attempts a contained no-network probe. A successful launch probe is not a complete filesystem/network escape test. If enabled protection cannot be enforced, the operation fails with a diagnostic; it never retries without containment. Changes apply to the next task.

<a id="settings-integrations-section-2"></a>

### General

Choose English, Japanese, or Arabic; light, dark, or system appearance; the base chat font size; default save folder; and default chat model. **Background pattern** offers Arabesque, Floral, Lattice, and None. Save applies the pattern to the native chat decoration. The Explorer file browser keeps its neutral background, and the ornament is not inserted into documents or exports. Arabic changes the UI direction and guide language, not file contents.

Expand **Agent preferences** to edit instructions and tool-round limits. Agent instructions guide new C# agent runs. Maximum tool rounds bounds their tool loop. These preferences do not grant unsupported model features or bypass per-action approvals. The selected composer still identifies the model used for its task.

<a id="settings-integrations-section-3"></a>

### Connections and models

Connections holds Google/Microsoft application registration and connected accounts. Save the client registration, choose services and read or read/write access, then connect through the system browser. Inspect the granted services and actual account status. Use reconnect after access changes; cancel a pending sign-in when no longer needed. See [Connections](#connections).

AI models manages named profiles, protocols, identifiers, credentials, capabilities, limits, reasoning settings, embeddings, and optional local runtime commands. Save before Test connection. Blank saved-secret fields retain stored credentials. An image-only or embedding-only profile does not appear as a chat model. See [AI models](#ai-models) and [Local models](#local-models).

<a id="settings-integrations-section-4"></a>

### Search & media settings

Choose the default image profile in this section; it is stored as `imageModelId`. The enabled profile must have Generate images capability and support the OpenAI-compatible `/images/generations` endpoint at its saved base URL. Requests with references require compatible `/images/edits` support. Native chat protocol support alone does not provide an image API.

The main Search & media page has two tabs. Search media queries Openverse for images or audio, displays available preview/source/license/attribution, and offers Save and Open externally. Open externally opens the publisher's source page when one is available. To play an audio file, save it and use an appropriate player on your computer. Check the source's terms before reuse.

Generate images accepts a prompt, image model, and size. You can choose up to four local PNG, JPEG, or WebP reference images, each no larger than 16 MB. Remove a reference before adding a replacement if the limit is reached. Reference requests upload actual image data as multipart content to `/images/edits`; requests without references use `/images/generations`.

Transparent background requests send `background=transparent`. The selected provider/model determines whether it supports the parameter and actually returns transparency. Inspect the result before using it as a cutout. Sizes, edits, quality, costs, and account access are provider-dependent. Save writes the generated image to a chosen path.

<a id="settings-integrations-section-5"></a>

### Knowledge

Choose **Native** or **MyAgent** as the knowledge backend. Native indexing works with keywords alone; an enabled embedding profile adds semantic retrieval. Set chunk size, overlap, result count and the OCR language (`auto` or one installed Windows language tag), then save. Reindex affected files after changing the embedding model/revision, chunking or OCR language.

For MyAgent, enter its server URL and API key, timeout and, when needed, explicit remote-service access. Remote service URLs require HTTPS. A local loopback service may use HTTP. The server must expose compatible roots, indexing, search and document-tool endpoints, and its allowed roots must contain your selected workspace files. **Save** and **Test** before indexing. The key is kept in protected storage and is not included in chat or diagnostics; changing the endpoint does not send the old endpoint's key to the new one.

The main Knowledge page owns the source inventory, whole-workspace or selected-file indexing, Stop, Search, Verify and index removal. Removing local records leaves original files and remote source data intact. See [Knowledge](#knowledge-analytics).

<a id="settings-integrations-section-6"></a>

### Integrations: MCP and skills

MCP uses a stdio command with one argument per line, or an HTTP server URL. Supply required environment variables or a bearer token, save, then Discover tools. Environment values remain hidden after saving; unchanged fields preserve them, and the explicit clear option removes them. See [MCP](#mcp).

Add a local folder containing `SKILL.md`, or enter that file's path, then choose Add skill folder. Enabled skills are available in the composer’s **Task options**. Select up to four for each conversation; enabling a registration does not apply every skill to every task. Toggle enablement or remove a registration from its card. Removing it leaves the original source files. Installation does not automatically download every dependency mentioned by a skill; review its content first.

<a id="settings-integrations-section-7"></a>

### Task settings and recovery

Per-conversation reasoning, project instructions, local-read policy and selected skills live together in **Task options** beside the chat composer. They are captured when a message starts. Global agent preferences remain in General; credentials and service registrations remain in their dedicated settings tabs.

**Recover documents** is available from the application menu and, after an interruption, at startup when drafts exist. Select what to restore or discard. Recovery uses separate bounded checkpoints of actual dirty documents and editor drafts, normally every 30 seconds. Restoring opens a draft without overwriting its source. Changed or imported originals require Save As. See [File chat](#ai-panel).

<a id="settings-integrations-section-8"></a>

### About Nawa and migration

About Nawa contains application information, expandable diagnostics, Copy diagnostics, and the data-folder command. Review private paths before sharing diagnostics.

To import a supported earlier profile, close the old application, select its folder, and Preview import. Read the databases, conversation counts, and compatibility notice. Import this profile asks for confirmation before copying supported records. The source is read-only during import; repeated imports skip records already imported.

Imported conversations are readable transcripts. Earlier hidden runtime context is not converted. Reconnect accounts, enter model credentials again, and rebuild knowledge indexes. This native edition uses its own profile and document engines. See [Install](#install) and [History](#conversation-history).

<a id="fonts"></a>

## Text appearance and languages

Nawa supports English, Japanese, and Arabic in its interface and guide. Select the language in **Settings → General** and save. Arabic changes layout direction; document contents, file paths, and API identifiers retain their original form. The guide follows the selected language. Ask the agent explicitly if you want its answers in a particular language.

<a id="fonts-section-1"></a>

### Interface and editor fonts

General controls base chat text size, light/dark/system appearance, and background patterns. Code, headings and document canvases use their own typography. The app bundles Inter for its interface and uses system fonts for additional scripts. On a minimal Linux system, install fonts covering Japanese and Arabic, such as the corresponding Noto families, then restart Nawa if glyphs are missing.

The Word Home tab chooses the document font and size. Sheets supports font/number-format/alignment controls. Slides has text color and size in the object inspector. These are document edits and become persistent when saved; changing the UI font size does not rewrite a document's styles.

<a id="fonts-section-2"></a>

### Rendering and output

Native Word pages and Word PDF exports include bundled Noto fallback fonts for Latin, Japanese and Arabic when the requested system font is missing or cannot render the text. The font names stored in the document remain unchanged. Sheet grids, slide canvases and other formats use their document styles and available fonts. Substitution can still change line breaks, shape bounds and pagination; bundled fallback coverage does not guarantee identical Office layout. PDF displays use embedded fonts when present. Unicode PDF text insertion/OCR layers need a font covering the target characters; the PDF editor allows selecting the required font where the operation needs one.

Markdown renders code, math, Mermaid and supported SVG as native content. Source editing keeps the source text, independent of its preview. HTML preview uses the OS web component with its normal font selection. Test representative Japanese, Arabic and mixed-direction content before sharing PDFs or presentations; interface translation and identical rendering of every imported document are different capabilities.

See [Word](#docs), [Sheets](#sheets), [Slides](#slides), [PDF](#pdf), and [Settings](#settings-integrations).

<a id="browser-access"></a>

## Browser use and HTML preview

Nawa's desktop interface is native Avalonia. Conversations, files, settings, Office editors, analytics, recovery and the guide do not run in a web shell. This edition does not expose a multiuser browser interface or the old remote web-editor service.

<a id="browser-access-section-1"></a>

### Account sign-in and external links

Google/Microsoft connections open the provider's sign-in page in the system browser. Complete consent and return to Nawa to check the account. A temporary local OAuth callback is not a browser-hosted Nawa UI. External links open only through the corresponding link action; closing a browser does not disconnect the account.

The agent can use web HTTP tools and explicitly configured MCP browser tools. Their returned content and access are governed by the tool's configuration. Merely opening Nawa does not create a privileged browser automation session.

<a id="browser-access-section-2"></a>

### HTML documents

Open an HTML document and select Preview or Split to load its current draft in the operating system web component. Windows uses WebView2, Linux uses WebKitGTK, and macOS uses WKWebView. Source editing remains available if that optional component is absent.

**Run document scripts** and **Load remote content** are separate opt-in controls. Preview has no Nawa API/credential bridge. Links navigating outside the document are intercepted and can be opened explicitly with **Open selected link**. Local preview assets are confined to the document's directory; active or remote content cannot silently gain application file access.

Use Export PDF or the document Print command for output from the loaded preview. Read [HTML](#html) for formatted-editing and output behavior. Markdown diagrams/math and the user guide use native rendering and do not require this web component.

To use the desktop from another computer, use an appropriate OS remote-desktop arrangement. Publishing this solution does not start a LAN web server. See [Connections](#connections), [Install](#install), and [MCP](#mcp).

<a id="cli"></a>

## Native command line and automation

The `nawa` command is a standalone C#/.NET executable using the same document engines, agent and profile services as the native desktop. The UI and command line do not need Node, npm, Rust or a browser runtime. Optional external MCP servers and configured local model executables can have their own requirements. Office imports run through the native C# parsers.

<a id="cli-section-1"></a>

### Start from source or a published package

Use the .NET 10 SDK from the standalone directory. A published package provides `nawa.exe` on Windows or `nawa` on other supported platforms. From source, put arguments after `--`:

```powershell
dotnet run --project src/Nawa.Cli/Nawa.Cli.csproj -- help
dotnet run --project src/Nawa.Desktop/Nawa.Desktop.csproj -- "C:\Work\Report.docx"
```

From the Windows publication folder, run the included CLI directly with `.\cli\nawa.exe help`. You can also add that `cli` folder to PATH. The desktop remains `Nawa.exe`.

Desktop startup arguments open existing files. Commands below assume the published CLI is on PATH. Quote paths with spaces. Use `--json` for a structured status/detail/error result; diagnostics and approval prompts use standard error. Ctrl+C requests cancellation.

<a id="cli-section-2"></a>

### Inspect and create files

```powershell
nawa info "C:\Work\Report.docx" --json
nawa read "C:\Work\Report.docx" --json
nawa extract "C:\Work\Report.pdf" --json
nawa guide sheets --json
nawa check "C:\Work\Report.docx" --json
nawa create --type markdown --out "C:\Work\Summary.md" --content "# Summary"
```

`info` reports format, revision, warnings and capabilities. `read` returns native text, structure and stable IDs. `extract` returns source-aware text blocks, including native OCR when available. `guide` is the current operation catalog; use it before editing. `check` verifies readable native structure and stable bytes, not layout or factual correctness.

`create` accepts `--type`, `--out`, optional `--title`, `--content` or `--from`, and an optional operation batch. Creation never overwrites an existing file. Types include docs, sheets, slides, PDF, Markdown, HTML and text; the file extension must match.

<a id="cli-section-3"></a>

### Apply an operation batch

Write an operation array to a UTF-8 JSON file, for example `edit.json`:

```json
[{"operation":"append_paragraph","args":{"text":"Reviewed conclusion"}}]
```

Preview it, then save a copy:

```powershell
nawa docs apply "C:\Work\Report.docx" --ops edit.json --dry-run --json
nawa docs apply "C:\Work\Report.docx" --ops edit.json --out "C:\Work\Report-reviewed.docx" --json
```

`--ops` accepts a JSON file, inline JSON, or `-` for standard input. The whole batch succeeds in memory before a single disk save. Dry-run leaves disk unchanged. Without `--out`, a successful batch updates the source; `--expected-file-revision` can require the SHA-256 returned by a prior read. Overwriting an existing copy requires `--overwrite`. Format aliases are `docs`, `sheet`, `slides` and `pdf`.

<a id="cli-section-4"></a>

### Export

```powershell
nawa docs export "C:\Work\Report.docx" --out "C:\Work\Report.pdf" --json
nawa slides export "C:\Work\Deck.pptx" --out "C:\Work\Deck.pdf"
nawa sheet export "C:\Work\Sales.xlsx" --out "C:\Work\Sales.csv" --sheet "Sheet1"
```

The destination extension selects PDF, TXT, CSV or TSV; `--format` can make it explicit. Native PDF rendering covers Word, spreadsheets, slides, PDFs and images. Delimited export requires one worksheet ID or name from `read`; add `--formulas` only when formulas are the intended output. Export refuses an existing destination or the source path. Inspect warnings and open the result to review layout.

<a id="cli-section-5"></a>

### Profile, agent and analytics commands

`nawa chat "Your task"` runs the real agent and waits for completion. Optional flags choose `--model`, `--conversation`, `--workspace`, `--skills id,id`, `--reasoning` and `--profile`. It requires a configured chat model. Tool actions request individual terminal approval; redirected input denies approvals. A prior command's permission is not a future approval.

Without `--profile`, profile commands use `NAWA_DATA_DIR` when set, otherwise the same local-application-data `NawaStandalone` folder as the desktop (`%LOCALAPPDATA%\NawaStandalone` on Windows). File-only commands do not open or lock a profile. Profile commands lock the selected profile exclusively. Close the desktop before using the same profile. Linux/macOS encrypted profiles require `NAWA_VAULT_PASSWORD` or a hidden interactive password prompt; do not put a password in command arguments. Windows Release profile commands retain PC approval.

Unsaved document edits made by a profile command are checkpointed at normal process exit for desktop recovery. This does not save or overwrite the original; request an explicit save when a finished file is required.

`nawa analytics` exposes catalog, dataset, query, statistics, SQL, previewImport, import, export and remove. Use `--args request.json` for the relevant request. First preview the source and review its returned hash, sample, column IDs/types, culture and row grain. A separate `analytics import` command uses this structure:

```json
{
  "source":{"path":"C:\\Work\\sales.csv","headerRow":1},
  "review":{
    "sourceHash":"COPY_THE_REVIEWED_SOURCE_HASH",
    "reviewed":true,
    "grain":"One sale per row",
    "columns":[{"id":"c1","name":"Sale ID","type":"text"}],
    "invalidValues":"reject"
  }
}
```

Import rechecks the exact source before committing that explicit schema. Preview IDs are temporary within one process; do not reuse a preview ID from a previous terminal invocation. The native MCP session supports preview/commit while it remains running. See [Data analytics](#knowledge-analytics).

`nawa api method --args request.json` is trusted local-user access to the application's registered APIs. It is not exposed as an unrestricted MCP tool. Use `nawa chat` instead of `api chat.send` to wait for completion and handle approvals. The CLI does not control unsaved tabs in an already-running desktop.

<a id="cli-section-6"></a>

### MCP server

```powershell
nawa mcp --root "C:\Work"
nawa mcp --root "C:\Work" --allow-write
```

This is a stdio server, with document tools and operation-guide resources. Read-only is the default; `--allow-write` is a process-startup grant limited to the pinned roots. Add `--profile` for source-scoped analytics tools. Clients cannot expand the roots or enable writes through a tool argument. See [MCP](#mcp) for configuration, cancellation and scope.

<a id="cli-section-7"></a>

### Mail merge automation

Use a Word template with actual **MERGEFIELD** fields. Import recipients from CSV, TSV, or XLSX, inspect their column names and values, then preview one record before exporting. Preview returns a DOCX as base64 and the exact source hash without writing a destination or changing the template.

```powershell
nawa mailmerge import "C:\Work\people.xlsx" --sheet "Recipients" --json
nawa mailmerge preview "C:\Work\Letter.docx" --record recipient.json --json
nawa mailmerge export "C:\Work\Letter.docx" --records recipients.json --out "C:\Work\Letters.docx" --expected-file-revision REVIEWED_SHA256 --json
nawa mailmerge export "C:\Work\Letter.docx" --records recipients.json --out "C:\Work\Letters.zip" --mode archive --expected-file-revision REVIEWED_SHA256 --json
```

`recipient.json` contains one object such as `{"Name":"Amina"}`; `recipients.json` contains an array of these objects. Use the source hash returned by preview or read for `--expected-file-revision`; a changed template stops export. Combined mode creates one DOCX, while archive mode creates a ZIP containing separate DOCX files. Exports accept at most 1,000 records and require a new destination name. They never send mail or overwrite the template. Optional `--delimiter` selects one delimiter character during import.

The native MCP server exposes the same fixed `mailmerge_import`, `mailmerge_preview`, and `mailmerge_export` tools. Import/preview are read-only; export additionally needs the process’s `--allow-write` grant, an output inside its granted roots, and the reviewed hash. In chat, the agent’s export tool requests individual approval and registers the output for explicit verification.

<a id="cli-section-8"></a>

### Trace spreadsheet formulas

Use `read` to obtain a worksheet ID, then inspect direct inputs or formulas that reference a cell:

```powershell
nawa sheet trace "C:\Work\Sales.xlsx" --sheet "1" --cell "D6" --direction precedents --json
nawa sheet trace "C:\Work\Sales.xlsx" --sheet "1" --cell "B2" --direction dependents --json
```

Trace is read-only. It returns referenced cells and ranges, the source revision, and warnings for dynamic or unsupported references. It does not silently treat an unresolved reference as a complete dependency graph. In the native MCP server, `sheet_trace` uses the same granted roots; pass `expectedFileRevision` to bind the result to the reviewed bytes. The agent's `trace_spreadsheet_formula` tool likewise requires the document revision. The desktop exposes the same operation beside the formula controls.
