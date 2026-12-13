# Windows Explorer layout for native Nawa

This update changes the native application's navigation and visual shell to follow modern Windows 11 File Explorer. It keeps Nawa's C# agent, native document engines, existing document sessions, cloud connections, approval handling, and separate Settings window.

The target is the current tabbed Windows 11 arrangement, with the address/search row **above** the command bar. Microsoft changes Explorer across Windows releases and applies system fonts, display scaling, accent settings, accessibility preferences, and native backdrop behavior. The implementation follows that layout and interaction model; it does not claim identical pixels on every operating system or Windows build.

## Window structure

| Area | Content and behavior |
| --- | --- |
| Title and tabs | Nawa identity, folder/document tabs, New tab, and the native window controls. Folder tabs retain separate navigation state. Document tabs continue to represent actual editable sessions. |
| Address and search | Back, Forward, Up, Refresh, a breadcrumb/address control, and a separate search field. Breadcrumb ancestors navigate to real folders. Editing the address accepts an absolute local folder path. |
| Command bar | New, Cut, Copy, Paste, Rename, Copy as path, Delete, Sort, View, and See more. Available commands follow the active page and selected file; unsupported actions are disabled or omitted. |
| Navigation pane | Home, This PC, available familiar folders, pinned workspace folders, and Nawa's tools. Labels remain visible beside icons. The pane can be hidden when more room is needed. |
| Content | A native file list/icon grid, a document editor, or the selected Nawa tool. Navigating away does not destroy an open document or active conversation. |
| Right pane | Optional file metadata and supported native preview, combined in one pane. The full native editor opens from the file itself. |
| Status bar | Item/selection information and view controls for the file browser. |

The old fixed icon rail and secondary Files overlay no longer define the main file-browsing workflow. Files have a full central browser. The document's own editing controls remain within its content area: changing the shell does not flatten Word, Sheets, Slides, or PDF operations into file-manager commands.

## Folder locations and tabs

**Home** presents pinned folders and recent items. **This PC** lists available local drives. Familiar locations are based on paths present on the machine. They are real local directories, not mocked samples. A cloud provider's account remains configured in **Settings → Connections**; the shell does not turn a provider account into a Windows filesystem namespace.

Pinning a folder registers its original path for quick access and workspace use. Removing that pin removes the registration without deleting files. Workspace selection, chat attachments, and Knowledge indexing remain separate concepts. File selection in the center identifies an item for file commands; it does not silently change the set of next-message attachments.

Each folder tab owns its current location, Back/Forward stacks, search state, sort, view, and details-pane visibility. Opening another folder in the active tab creates a history entry. Going Back and then navigating to a new location replaces that tab's Forward branch. Switching tabs restores the selected tab's state. This is distinct from Nawa's saved conversation History.

Document tabs still use the existing editable sessions. Their modified indicator, Save/Discard/Cancel prompts, conflict handling, and recovery are retained. Closing the final tab invokes the window's existing unsaved-work checks rather than discarding state first.

## File list, sorting, and preview

The default **Details** layout has Name, Date modified, Type, and Size columns. Sorting is available from headings and the Sort menu. Folder entries remain ahead of files. Names and type labels use the selected interface language for comparison; a file's actual name is unchanged. **Large icons** switches to an icon grid.

A single click selects an item. Double-click or Enter opens a folder or supported file. File context menus expose available operations, such as Open, Open file location, Favorites, Copy as path, Rename, Delete, and Properties/details. The selected item drives the command bar and status text. Empty folders and unsuccessful searches have explicit empty states.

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
| Ctrl+, | Open the separate Settings window |
| F1 | Open User guide |

Document-specific commands, such as Ctrl+S for Save, remain attached to their existing document workflow.

## Native style and supported languages

The shell uses native Avalonia grids, controls, popups, focus behavior, and scrolling. It uses compact command buttons, named navigation rows, neutral surfaces, thin separators, restrained corner radii, and focused file selection. Light and dark theme resources define the same layout. New icons are locally authored vector geometry; the build does not depend on extracting Windows shell artwork or downloading Microsoft's icon fonts.

On Windows, the font preference is the installed Segoe UI family, including Segoe UI Variable where available. Japanese/Arabic fallback families and the bundled Inter fallback keep other hosts usable. Office document font selection and drawing are separate from this UI choice. The UI remains subject to operating-system DPI and font availability.

Native Mica is used only where the host actually reports that backdrop. Opaque theme-aware colors remain the fallback on unsupported systems, in the headless validation host, or when the native backdrop is unavailable. Native caption behavior and typography require a real Windows acceptance check.

Explorer vocabulary and the relevant guides are supplied in English, Japanese, and Arabic. Arabic mirrors the interface where appropriate. File paths and other technical identifiers retain their original content. Settings continues to open in one reusable separate native window with its existing section tabs and draft handling.

## Implementation map

| Source | Responsibility |
| --- | --- |
| `src/Nawa.Desktop/Views/MainWindow.cs` | Window chrome, tabs, address/search, command bar, navigation, status, shortcut routing, and native page hosting |
| `src/Nawa.Presentation/ViewModels/ShellExplorer.cs` | Folder-tab ownership and navigation snapshots |
| `src/Nawa.Presentation/ViewModels/FilesViewModel.Explorer.cs` | Folder/collection navigation, history, search, view state, sorting, and metadata labels |
| `src/Nawa.Desktop/Views/ExplorerFilesView.cs` | Native file content, selection, context actions, metadata, and preview |
| `src/Nawa.Presentation/Localization/ExplorerCopy.cs` | English/Japanese/Arabic Explorer vocabulary |
| `src/Nawa.Desktop/Themes/ExplorerTheme.axaml` | Light/dark Explorer shell resources and styles |
| `src/Nawa.Desktop/Controls/ExplorerIcon.cs` | Native vector icons authored for the shell |
| `src/Nawa.Desktop/Hosting/NawaUiFonts.cs` | Windows font preference and non-Windows fallback |

The existing C# document, agent, indexing, connection, and approval implementations remain the service boundary. There is no Explorer HTML mockup or browser-hosted replacement shell. The current build's observed checks and unexecuted target-platform gates belong in [Validation](VALIDATION.md); a visual redesign alone does not certify every Windows shell feature or every Office format.
