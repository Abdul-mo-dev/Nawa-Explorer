# Tabs, windows, and unsaved changes

Nawa keeps files, document tabs, conversations, and Settings in one main desktop window. The editors use native controls and managed document sessions. Folder and file conversations open in a resizable right sidebar; General Agent occupies the main content panel.



## Ribbon and automatic saving

File and Save/Undo/Redo/Print share the editor's tab row. Ctrl+F1 collapses commands, Ctrl+Alt+K switches full/compact density, and narrow tab/command rows scroll horizontally. The last density is remembered separately for each editor. Contextual tabs appear for the selected table, picture, shape or other supported object.

File → Auto save uses the ordinary guarded Save path after the configured idle interval. It saves existing editable files; it does not choose a destination for new/imported documents or apply separately reviewable staged content. A failed save preserves your work and pauses further automatic attempts until you toggle the setting again. Recovery copies remain separate from saving the original.

## Folder tabs

Folder tabs are separate from editable document sessions. **New tab** or Ctrl+T opens another location tab. Each keeps its folder, Back/Forward history, search, sort order, view, and details-pane state. Use Ctrl+Tab or Ctrl+Shift+Tab to move through folder/document tabs, and Ctrl+W to close the active tab. Closing the final tab follows the window's unsaved-work checks. Folder history is navigation history; it is separate from the saved conversations in History.

## Open and switch documents

Use **Open file**, Ctrl+O, or click a file once in Files. Use Ctrl or Shift when selecting files for an operation, and use the separate checkboxes to choose sources for the next folder-chat message. The document appears in the top tab row. Opening a file that is already open selects its existing session. Choose another tab to switch documents.

Moving to Agent, History, Knowledge, or the guide does not discard document changes. Each tab retains its in-memory content. The dot beside its title means the file has changed or contains an unapplied local edit.

## Apply and save

Some native editors keep a local control draft until **Apply** or **Save**. Apply updates the managed document session; Save also writes the file. File chat applies local drafts before capturing the current document context.

Use **Save As** to choose another destination. If that destination already exists, Nawa asks before replacing it. A canceled save keeps the document open. If the file changed externally, review the error and reload or choose another destination instead of overwriting blindly.

Applying a local editor draft includes the document revision from which it was prepared. If an agent changed the document while you were editing an older draft, the conflicting apply is rejected. Keep your draft, compare the latest content, and deliberately reconcile it.

## Close a document

Use its tab close button. A changed document offers **Save**, **Discard changes**, or **Cancel**. Save writes the current edits before closing; Discard keeps the last saved file; Cancel keeps the tab and draft.

Closing the main window checks document drafts and Settings drafts. If an agent is running, it asks whether to stop those tasks. Completed actions remain even when later work is canceled.

## Settings panel

Open the gear or press Ctrl+, to show Settings in the main content panel. A contextual settings action selects the relevant section. Each section retains its draft while you move between sections or return to your work. Use Save to apply a section or Discard to reload its saved values. The close button returns to the previous page. Closing the application still checks all unsaved Settings drafts and offers Save, Discard, or Cancel.

## Recovery after an interrupted session

Nawa checks changed document editors every 30 seconds and stores bounded recovery copies separately from the source files. This includes native Word edits, source text, changed cells, slide text/notes, and supported unapplied editor fields. A crash can still lose changes made since the last completed checkpoint.

On startup, review any available copies. You can also open **See more → Recover unsaved documents**. Select entries and choose **Restore selected** to open unsaved tabs, or **Discard selected copies** to remove only the recovery copies after confirmation. Continue to Nawa leaves the stored entries available for later review.

The list reports whether the source is unchanged, changed, missing, or unreadable. Changed/missing/imported originals require Save as on restoration. Restoring never immediately replaces a source file. Normal saves and explicitly reviewed closes clear the corresponding recovery copy. The store holds up to 100 documents and 512 MiB; a failed checkpoint is reported visibly.

## Presentation window and printing

Present in the slide editor opens a separate native full-screen slideshow. Escape returns to the main application. Ctrl+P in a document prepares its current snapshot and opens the platform print workflow. Output from a stale rendering snapshot is rejected; repeat the action to use the latest version.
