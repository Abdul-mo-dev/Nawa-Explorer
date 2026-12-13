# Conversation history

History lists conversations stored by the native C# runtime. It covers General agent, Workspace chat, and File chat transcripts. The saved transcript is separate from a model provider's own website history.

## Find and continue a conversation

Open **History** in navigation. Its panel spans the full main-content height without moving the editor or conversation beneath it. Rows show only a title, a folder/file-type/agent icon and an ellipsis button. Hover for the folder, file and time, or choose **Details** in the ellipsis menu. Search filters titles and file paths; mode and Starred filters remain available.

Select a conversation title to open it. Nawa reuses its active session when one already exists. Otherwise it loads the saved messages. Switching pages does not stop a running conversation.

Folder conversations retain their working directory, including an opened subfolder or unregistered directory. Opening a saved conversation keeps that scope until folder navigation changes it. File conversations retain their file path and use a matching live document session when available. If the live session no longer exists, file chat uses the saved file; unsaved changes from a closed session cannot be reconstructed from its identifier.

## Rename, star, and delete

For a saved conversation, open the row’s ellipsis menu, edit its title field, and choose **Rename**. This changes its display title without altering messages. **Star** toggles its favorite state so the Starred filter can find it later.

Delete asks for confirmation and removes the conversation record. Stop an active conversation before deleting it. Deleting history does not undo files, messages, or other actions that the conversation completed.

## Export and recovery

The conversation header’s **Conversation options → Export** action writes a Markdown transcript to a chosen location. It contains visible message content; it is not a complete backup of encrypted credentials, document state, or provider-specific hidden context.

If a completed tool/model result cannot be saved, a Retry save control remains associated with that run. Use it after resolving the storage problem. Starting the task again may repeat a real action and is not the recovery step.

Earlier supported conversations can be imported through Settings → About Nawa. Imported records remain readable transcripts; reconnect services and rebuild indexes. See [Settings](settings-integrations) and [Tabs and windows](tabs-and-windows).

## Composer drafts

Unsent drafts use their text as a title; Rename and Star become available after a transcript is created. Unsent text, selected sources, model, task options and working directory are saved separately for each conversation and restored after restarting. History includes unsent drafts; their title is taken from the draft text. A saved transcript and its current draft reopen together. Deleting a draft/conversation prevents a late autosave from restoring it. Save errors remain visible in the composer with a retry action; keep the current text when resolving a conflict. Document recovery is separate. A selection-only file chat requires a fresh selection after restart.
