# Windows Explorer layout for native Nawa

The native C#/Avalonia application follows the tabbed Windows 11 Explorer arrangement and hosts General Agent, workspace chat, document chat, and Settings in one main window. Agent tasks use the official Copilot SDK; native document sessions, cloud connections and operation approvals remain integrated services.

The target is the current tabbed Windows 11 arrangement, with the address/search row **above** the command bar. Microsoft changes Explorer across Windows releases and applies system fonts, display scaling, accent settings, accessibility preferences, and native backdrop behavior. The implementation follows that layout and interaction model; it does not claim identical pixels on every operating system or Windows build.

## Window structure

| Area | Content and behavior |
| --- | --- |
| Title and tabs | Nawa identity, folder/document tabs, New tab, and the native window controls. Folder tabs retain separate navigation state. Document tabs continue to represent actual editable sessions. |
| Address and search | Back, Forward, Up, Refresh, a breadcrumb/address control, and a separate search field. Breadcrumb ancestors navigate to real folders. Editing the address accepts an absolute local folder path. This row is hidden while a native document editor is active. |
| Command bar | New, Cut, Copy, Paste, Rename, Copy as path, Delete, Sort, View, and See more. Available commands follow the active page and selected file. Native document tabs replace this row with their own quick-access strip and ribbon. |
| Navigation pane | Home, This PC, familiar folders, registered workspace folders, and Nawa's tools. Collapse changes it to a thin icon rail with tooltips; the preference and expanded width are saved. |
| Content | The file browser, active native document editor, General Agent, Settings, or selected Nawa tool. Switching pages preserves editor sessions and conversation drafts. |
| Right chat sidebar | Workspace chat beside the browser and File chat beside its editor. Drag the divider to resize it; the width is saved. Hide/Show chat keeps the conversation and source choices. |
| File details | An optional metadata/preview panel inside the browser, independent of the chat sidebar. |
| History | A panel beside navigation that spans the full content height. Rows show a conversation title, a type icon and an ellipsis menu. Metadata is in the tooltip and Details menu. |
| Status bar | Item count, file-operation selection, next-message source count, and view controls. |

Files have a central browser. A native document tab has a single 32-pixel quick-access/title strip with Save, Undo, Redo, Print, conversion and chat controls; Print and conversion remain in the File menu when narrow widths hide their shortcut icons. **File** leads the ribbon beside **Home**, and contains New, Open, Save, Save as, Print, Convert/export, chat, format-support and Close actions. The format-specific ribbon has one horizontal tab row and a fixed command band. Secondary groups become compact menus at narrow widths, and remaining horizontal overflow stays scrollable. Ctrl+F1, a tab double-click or the collapse button hides the command band; a collapsed tab can reveal its commands temporarily or be pinned open. Non-ribbon formats keep File in their quick-access strip. General Agent uses the main content area, while workspace and file conversations use the same conversation component in the right sidebar. Each opened directory, including a subfolder or an unpinned directory, has its own draft and conversation context. Opening a historical folder conversation preserves its saved working directory until you navigate to another folder.

## Folder locations and tabs

**Home** presents pinned folders and recent items. **This PC** lists available local drives. Familiar locations are based on paths present on the machine. They are real local directories, not mocked samples. A cloud provider's account remains configured in **Settings → Connections**; the shell does not turn a provider account into a Windows filesystem namespace.

Pinning a folder registers its original path for quick access and workspace use. Removing that pin removes the registration without deleting files. Workspace selection, chat attachments, and Knowledge indexing remain separate concepts. File selection in the center identifies an item for file commands; it does not silently change the set of next-message attachments.

Each folder tab owns its current location, Back/Forward stacks, search state, sort, view, and details-pane visibility. Opening another folder in the active tab creates a history entry. Going Back and then navigating to a new location replaces that tab's Forward branch. Switching tabs restores the selected tab's state. This is distinct from Nawa's saved conversation History.

Document tabs still use the existing editable sessions. Their modified indicator, Save/Discard/Cancel prompts, conflict handling, and recovery are retained. Closing the final tab invokes the window's existing unsaved-work checks rather than discarding state first.

## File list, sorting, and preview

The **Details** table has an individual source checkbox plus Name, Index, Analysis, Date modified, Type, and Size columns. Search readiness comes from the knowledge service's current source/hash and index configuration checks. Analysis readiness comes from the reviewed dataset catalog and source fingerprint checks. A file extension only identifies supported analytical import formats; it does not make a file ready. Hover a status for extraction warnings or failure details. Select **Index selected sources**, **Review table data**, or **Refresh source status** for the relevant operation.

Details rows use 16-pixel file icons and compact 14-pixel source-checkbox artwork inside a 24-pixel pointer target. A focused source checkbox also responds to Space. Indexed files use the same library glyph as **Knowledge** in the main navigation; an extraction advisory retains that library glyph with a small warning marker and a detailed tooltip. Pending, changed and failed states remain distinct.

A single click opens a supported file in its editor with its independent File chat context. Double-click or Enter opens a folder. Ctrl/Shift-click or the context menu selects an item for file operations without opening it. Source checkboxes only add/remove files for the opened folder conversation's next message; they do not open the file or change the file-operation selection. Source choices survive opening an editor and clear only after the corresponding message is accepted. Empty folders and unsuccessful searches have explicit empty states.

Name, modified date, type, and size can be sorted from their headings or the Sort menu. Folders remain ahead of files. **Large icons** also retains source checkboxes and search status.

The optional right pane combines file metadata and supported native preview. Image preview is bounded; unsupported preview content offers the normal Open action. That pane is not an editable document session and does not execute a document's macros. Full Office/PDF/source capabilities remain in the native editors described in [Document capabilities](DOCUMENT-CAPABILITIES.md).

Details and Preview shortcuts currently toggle the same combined pane. They do not represent two independently open panes.

## File commands and safety behavior

**New** creates an ordinary folder or a supported Nawa document. New-document naming and format creation use the existing native paths. A destination that already exists is not overwritten silently.

**Copy** and **Cut** store the selected local item in Nawa's file transfer state. **Paste** uses the open destination folder. Cut means a pending move; the source is not removed merely because Cut was selected. Transfers remain within Nawa's file-browser workflow. This state is separate from Windows Explorer's operating-system file clipboard, drag-and-drop shell data, and external clipboard formats. Copy as path continues to be a text-copy action.

Rename requires an item name rather than a directory path. Protected filesystem/workspace roots do not expose destructive rename/delete operations. If a mutation affects an open document, its existing save/close checks run first; canceling them cancels the operation. Errors are shown and occupied destinations are not silently replaced.

Delete requires confirmation and uses Nawa's private recoverable trash. It does not claim to use Windows Recycle Bin. The available last-deletion restore action restores the retained item only if its original destination is still free. Folder renames and removals reconcile the active browsing location.

Copy as path uses a link icon and copies the actual selected path. This redesign does not implement Windows Explorer's entire shell-extension, provider, and native Share-sheet ecosystem.

## Keyboard behavior

File commands act on the file browser when it owns the context. Text editors and input fields retain their normal editing shortcuts; copying selected text should not initiate a file transfer.

| Shortcut | Action |
| --- | --- |
| Ctrl+T | Open a new folder tab |
| Ctrl+W | Close the active folder/document tab, with existing unsaved checks |
| Ctrl+Tab / Ctrl+Shift+Tab | Move through open folder/document tabs |
| Alt+Left / Alt+Right | Back / Forward in folder history |
| Alt+Up | Parent folder |
| Ctrl+L / Alt+D / F4 | Focus/edit the address |
| Ctrl+F / Ctrl+E / F3 | Focus the file search field |
| F5 | Refresh the file location |
| Enter | Open the selected file/folder, or submit an address/search input |
| F2 | Rename the selected editable file/folder |
| Delete | Confirm recoverable deletion of the selected ordinary item |
| Ctrl+Shift+N | New folder |
| Ctrl+C / Ctrl+X / Ctrl+V | Nawa file Copy / Cut / Paste in the file-browser context |
| Alt+P / Alt+Shift+P | Toggle the combined Details/Preview pane |
| Ctrl+, | Open Settings in the main content panel |
| F1 | Open User guide |
| Ctrl+S / Ctrl+Shift+S | Save / Save as for the active document |
| Ctrl+F1 | Collapse or expand the active document ribbon |
| Space on a source checkbox | Include or remove that file from the next folder-chat message |

Document-specific commands, such as Ctrl+S for Save, remain attached to their existing document workflow.

## Native style and supported languages

The shell uses native Avalonia grids, controls, popups, focus behavior, and scrolling. It uses compact command buttons, named navigation rows, neutral surfaces, thin separators, restrained corner radii, and focused file selection. Light and dark theme resources define the same layout. Navigation and command icons use locally authored vector geometry. File-list icons, document tabs and file-history rows request the registered Windows shell file-type icon on Windows, with bounded background COM requests and shared cached results. Requests use file attributes rather than opening documents or extracting thumbnails. The immediate cross-platform fallback is an authored paper/type glyph; the native icon replaces it when available. Knowledge index status deliberately uses the existing sidebar library glyph.

On Windows, the font preference is the installed Segoe UI family, including Segoe UI Variable where available. Japanese/Arabic fallback families and the bundled Inter fallback keep other hosts usable. Office document font selection and drawing are separate from this UI choice. The UI remains subject to operating-system DPI and font availability.

Native Mica is used only where the host actually reports that backdrop. Opaque theme-aware colors remain the fallback on unsupported systems, in the headless validation host, or when the native backdrop is unavailable. Native caption behavior and typography require a real Windows acceptance check.

Explorer vocabulary and guides are supplied in English, Japanese, and Arabic. Arabic mirrors content where appropriate; the chat sidebar remains on the right. File paths and technical identifiers retain their original content.

## Conversations, draft recovery, and Settings

General Agent, each opened directory, and each file keep independent conversations, model choices, unsent text, sources, task options and working-folder context. The folder control explicitly chooses the working directory for the next task. File chat captures the live editor session before each send, including unsaved changes. Reopening a workspace conversation keeps its saved context until folder navigation chooses that folder's conversation. Opening a file or Settings does not overwrite another chat's draft.

Composer drafts are saved in a separate bounded SQLite store with revision checks and deletion tombstones. They restore independently from the saved transcript. A failed or conflicting save is visible with a retry action; the current composer text is retained. Selection-only chats restore a marker that requires recapturing the selection rather than duplicating document contents in draft storage.

All three conversation modes share the composer, models, task options, compact expandable tool activity, approvals, outputs, source chips, and jump-to-latest action. Markdown supports tables, highlighted code, Mermaid, SVG and math. Completed fenced HTML with adjacent CSS has a bounded static preview, source disclosure, and **Open in editor** action that creates a real unsaved HTML document. The preview removes active content and navigation, denies scripts/network access, and never reads local assets. It uses the operating system web component; if unavailable, source and the editor action remain usable. Generated file cards still use their recorded **Open** and **Check** actions.

Settings is a cached main-panel page. Section changes and navigation retain every section's draft. Save/Discard apply to the selected section; closing the application resolves remaining settings drafts through the existing save/discard/cancel flow. Local and remote model forms preserve their separate dirty states.

## Implementation map

| Source | Responsibility |
| --- | --- |
| `src/Nawa.Desktop/Views/MainWindow.cs` | Window chrome, tabs, address/search, command bar, navigation, status, shortcut routing, and native page hosting |
| `src/Nawa.Presentation/ViewModels/ShellExplorer.cs` | Folder-tab ownership and navigation snapshots |
| `src/Nawa.Presentation/ViewModels/ShellChatLayout.cs` | Chat/sidebar ownership, persisted widths and navigation rail, restored drafts |
| `src/Nawa.Presentation/ViewModels/ChatSessionDraft.cs` and `src/Nawa.Core/Storage/ChatDraftStore.cs` | Independent composer persistence with revision guards and tombstones |
| `src/Nawa.Presentation/ViewModels/FilesViewModel.Explorer.cs` | Folder/collection navigation, history, search, view state, sorting, and metadata labels |
| `src/Nawa.Presentation/ViewModels/FilesViewModel.Sources.cs` | Source checkboxes and verified knowledge/analysis readiness |
| `src/Nawa.Desktop/Views/ExplorerFilesView.cs` | Native file content, selection, context actions, metadata, and preview |
| `src/Nawa.Desktop/Controls/ChatResponsePresenter.cs` and `ChatHtmlPreviewPolicy.cs` | Shared Markdown/static HTML response rendering and inert preview policy |
| `src/Nawa.Presentation/Localization/ExplorerCopy.cs` | English/Japanese/Arabic Explorer vocabulary |
| `src/Nawa.Desktop/Themes/ExplorerTheme.axaml` | Light/dark Explorer shell resources and styles |
| `src/Nawa.Desktop/Controls/ExplorerIcon.cs` | Native vector icons authored for navigation and status |
| `src/Nawa.Desktop/Controls/ExplorerFileIcon.cs` and `ExplorerSelectionBox.cs` | Windows association icons with bounded fallback, and compact accessible source checkboxes |
| `src/Nawa.Desktop/Views/DocumentChrome.cs` and `NativeRibbon.cs` | Shared document quick access, File menu, compact ribbon groups and adaptive/collapsed state |
| `src/Nawa.Desktop/Themes/OfficeRibbonTheme.axaml` | Shared light/dark native ribbon controls, selection state and overflow styling |
| `src/Nawa.Desktop/Hosting/NawaUiFonts.cs` | Windows font preference and non-Windows fallback |

The shell and document controls remain native. Copilot SDK execution, MXC protection, indexing, connection and approval services are composed behind the presentation layer. Observed checks and target-platform gates belong in [Validation](VALIDATION.md); the native web component and Windows-specific behavior require verification on their target hosts.
