# Keyboard shortcuts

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

## Text and selections

Use the platform's copy, cut, paste, select-all, and text-selection shortcuts inside native input fields. An editor's Undo/Redo buttons apply to its managed document operations; text-field undo and a saved document revision are separate things.

Ctrl+S saves the selected document, including an editable local draft. If there is no selected savable document, the action is unavailable. Save As opens a destination picker and is available from the document controls.

## Conversations

Enter or Ctrl+Enter sends only when a supported model is selected and no request is already running in that conversation. Use Shift+Enter for a new line. Confirming text in an active input-method composition does not send the message. A file-only request uses an attachment prompt.

The **Stop** button and Esc in the composer cancel further work in that conversation. The approval buttons are accessible with keyboard focus. There is no global shortcut that silently approves a tool action. Review its arguments before activating approval.

## Window behavior

Closing a changed document or exiting the application still presents the relevant Save, Discard, or Cancel choice for document and Settings drafts. Leaving the Settings panel retains its drafts. Cancel returns to the existing content.

This guide lists shortcuts implemented by the native shell. It does not promise the earlier web editors' ribbon, command palette, browser devtools, or all Office shortcuts. Consult the current editor's visible controls and [Tabs and windows](tabs-and-windows).
