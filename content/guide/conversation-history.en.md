# Conversation history

History lists conversations stored by the native C# runtime. It covers General agent, Workspace chat, and File chat transcripts. The saved transcript is separate from a model provider's own website history.

## Find and continue a conversation

Open **History** in the navigation pane. Its floating menu appears beside navigation while the current conversation or document remains visible. Use the search field to filter titles and file paths. Choose All conversations, a mode, or Starred conversations to narrow the list. Refresh reloads the stored records.

Select a conversation title to open it. Nawa reuses its active session when one already exists. Otherwise it loads the saved messages. Switching pages does not stop a running conversation.

Workspace conversations retain their workspace reference. File conversations retain their file path and use a matching live document session when available. If the live session no longer exists, file chat uses the saved file; unsaved changes from a closed session cannot be reconstructed from its identifier.

## Rename, star, and delete

Open the conversation row’s ellipsis menu, edit its title field, and choose **Rename**. This changes its display title without altering messages. **Star** toggles its favorite state so the Starred filter can find it later.

Delete asks for confirmation and removes the conversation record. Stop an active conversation before deleting it. Deleting history does not undo files, messages, or other actions that the conversation completed.

## Export and recovery

The conversation header’s **Conversation options → Export** action writes a Markdown transcript to a chosen location. It contains visible message content; it is not a complete backup of encrypted credentials, document state, or provider-specific hidden context.

If a completed tool/model result cannot be saved, a Retry save control remains associated with that run. Use it after resolving the storage problem. Starting the task again may repeat a real action and is not the recovery step.

Earlier supported conversations can be imported through Settings → About Nawa. Imported records remain readable transcripts; reconnect services and rebuild indexes. See [Settings](settings-integrations) and [Tabs and windows](tabs-and-windows).
