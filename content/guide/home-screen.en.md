# Navigation and the main window

Nawa uses the layout of the modern Windows 11 File Explorer: tabs at the top, an address and search row beneath them, a command bar, a navigation pane, the main content area, and a bottom status bar. The interface is native C#/Avalonia. Opening a document or a conversation keeps it inside this same window.

## Tabs and navigation

Folder tabs keep their own location, Back/Forward history, search, sort order, and view. Use the plus button for another folder tab. Select a document tab to return to its native editor; a dot in its title indicates unsaved changes. Closing a changed document still offers Save, Discard, or Cancel. Closing the final tab follows the window's existing unsaved-work checks.

The address row contains Back, Forward, Up, Refresh, a folder breadcrumb, and a separate search field. Select an ancestor in the breadcrumb to go there, or edit the address to open an absolute local folder path. Search finds items in the current location; Knowledge remains the separate content-indexing feature. A new navigation action after going Back replaces that tab's Forward branch.

Click the empty area of the address field, or press Ctrl+L, to type a path. Its drop-down lists recent folder locations. Right-click a folder tab to duplicate or close it.

The navigation pane shows Home, This PC, familiar locations, pinned folders and Nawa tools. **Pin a folder** registers its location for quick access and knowledge indexing without moving its files. Use the collapse button or **View → Navigation pane** to switch between names with icons and a thin icon rail. The choice and expanded width are saved; tooltips identify collapsed destinations.

## Command bar and file area

The command bar groups New, Cut, Copy, Paste, Rename, Delete, Sort, View, and additional actions. File actions use the selected item and the active folder. Unavailable actions are disabled. Cut/Copy/Paste transfers files within Nawa; the file clipboard is separate from Windows Explorer's system file clipboard.

The Details table shows individual source checkboxes, Name, Index status, Analysis readiness, Modified, Type and Size. Index and Analysis reflect actual index/dataset checks; hover for warnings. Name/date/type/size headings sort the rows. Single-click a supported file to open its editor and File chat; double-click a folder to navigate. Ctrl/Shift-click selects for file operations. Checkboxes only choose sources for the next workspace message and do not open files. Large icons also retains source selection. Optional file Details/Preview remains separate from the right chat sidebar.

## Conversations and documents

**General Agent** uses the main panel. Workspace chat stays beside the actual opened directory, and File chat stays beside its editor. Drag the right divider to resize chat; its width is saved. Folder and file conversations keep independent drafts, models, sources and history. The composer shows the captured working folder or file. Tool activity remains in one expandable group, and **Jump to latest** returns to the newest message after scrolling up.

An open document retains its own format tools: paginated Word editing, a spreadsheet grid, a slide canvas, PDF pages, or a source editor. The Explorer command bar does not replace those tools. Save and tab-close behavior continue to protect unsaved work. See [Tabs and windows](tabs-and-windows) and the format-specific guides.

## Settings, tools, and feedback

Settings opens in the main content panel with its section tabs. Returning to another page or settings section preserves each draft. **Save** and **Discard changes** apply to the selected section. Closing the application asks how to handle remaining settings drafts. Local and remote model forms retain their independent changes.

Knowledge manages source indexes. Analytics provides reviewed CSV/TSV/XLSX datasets, filters, grouping, joins, statistics, read-only SQL, and export. Indexing a workspace is distinct from attaching a selected file to the next chat message. History continues saved conversations. Recovery reviews unsaved document drafts after interruption. See [Knowledge and analytics](knowledge-analytics) and [General agent](general-agent).

Errors and completion notices appear above the active content. Read them before retrying a mutation: a failed receipt save does not prove that the underlying action failed. The interface and guide support English, Japanese, and Arabic. Arabic changes layout direction; paths, API identifiers, and document contents retain their original form.
