# Navigation and the main window

Nawa uses the layout of the modern Windows 11 File Explorer: tabs at the top, an address and search row beneath them, a command bar, a navigation pane, the main content area, and a bottom status bar. The interface is native C#/Avalonia. Opening a document or a conversation keeps it inside this same window.

## Tabs and navigation

Folder tabs keep their own location, Back/Forward history, search, sort order, and view. Use the plus button for another folder tab. Select a document tab to return to its native editor; a dot in its title indicates unsaved changes. Closing a changed document still offers Save, Discard, or Cancel. Closing the final tab follows the window's existing unsaved-work checks.

The address row contains Back, Forward, Up, Refresh, a folder breadcrumb, and a separate search field. Select an ancestor in the breadcrumb to go there, or edit the address to open an absolute local folder path. Search finds items in the current location; Knowledge remains the separate content-indexing feature. A new navigation action after going Back replaces that tab's Forward branch.

Click the empty area of the address field, or press Ctrl+L, to type a path. Its drop-down lists recent folder locations. Right-click a folder tab to duplicate or close it.

The navigation pane uses names and icons. **Home** shows pinned folders and recent files; **This PC** shows available local drives. **Pin a folder** registers a folder for quick access and workspace use. Unpinning removes the registration, not the folder or its contents. Nawa's Agent, History, Knowledge, Analytics, Media, Settings, and User guide remain accessible from this navigation area. **View → Navigation pane** changes its visibility when more room is needed.

## Command bar and file area

The command bar groups New, Cut, Copy, Paste, Rename, Delete, Sort, View, and additional actions. File actions use the selected item and the active folder. Unavailable actions are disabled. Cut/Copy/Paste transfers files within Nawa; the file clipboard is separate from Windows Explorer's system file clipboard.

In **Details** view, the columns are Name, Date modified, Type, and Size. Select a heading to sort; folders stay before files. **Large icons** provides an icon grid. A single click selects an item; double-click or Enter opens it. The status bar shows the current item count and selection. The optional right pane shows metadata and supported native previews; open a file to use the full Office, PDF, image, or source editor.

## Conversations and documents

**Nawa Agent** opens the shared conversation interface. General agent handles broad tasks; Workspace chat uses the selected working folder. Switching modes preserves each conversation and its draft. File chat begins from an open document and retains its current in-memory context. Tool activity stays in one expandable summary above the response, with approval cards beside the task that requested them.

An open document retains its own format tools: paginated Word editing, a spreadsheet grid, a slide canvas, PDF pages, or a source editor. The Explorer command bar does not replace those tools. Save and tab-close behavior continue to protect unsaved work. See [Tabs and windows](tabs-and-windows) and the format-specific guides.

## Settings, tools, and feedback

Settings opens in a separate reusable native window with General, Connections, AI models, Search & media, Knowledge, Integrations, and About Nawa. Save or Discard applies to that settings draft; switching sections or closing a changed draft asks how to handle it.

Knowledge manages source indexes. Analytics provides reviewed CSV/TSV/XLSX datasets, filters, grouping, joins, statistics, read-only SQL, and export. Indexing a workspace is distinct from attaching a selected file to the next chat message. History continues saved conversations. Recovery reviews unsaved document drafts after interruption. See [Knowledge and analytics](knowledge-analytics) and [General agent](general-agent).

Errors and completion notices appear above the active content. Read them before retrying a mutation: a failed receipt save does not prove that the underlying action failed. The interface and guide support English, Japanese, and Arabic. Arabic changes layout direction; paths, API identifiers, and document contents retain their original form.
