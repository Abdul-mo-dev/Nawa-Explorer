# Workspace chat

Workspace chat ties the native agent to a registered working folder. It uses the same composer, task options, output cards and approvals as General agent.

## Choose the workspace

Add a folder in **Files → Add folder**. Open Agent, select **Workspace chat**, choose that workspace and a chat model, then describe your task. Selecting a folder does not upload every file. Attach the specific files needed immediately, or let the agent request relevant reads.

In **Task options → File access**, allow reads within the selected workspace or ask before local file access. A path that escapes through a symbolic link does not inherit the workspace's read grant. File modifications, commands and connected-service writes always need their own review.

## Project instructions and skills

Enable **Project instructions** to capture relevant `AGENTS.md` or `CLAUDE.md` files when sending a task. Root instructions apply before instructions in more specific attached-file directories; `AGENTS.md` wins over `CLAUDE.md` in the same directory. Nawa does not crawl unrelated directories for instructions. **Task context** shows the exact captured paths and hashes.

Choose up to four installed skills in Task options. Their selection, reasoning override and file-access policy persist with this conversation. A running task keeps its captured options even if you change the next task's settings. General preferences and skills do not grant permission to perform writes.

## Index and search project knowledge

Use the **Index** menu in Files or open **Knowledge**. You can index the whole workspace, choose individual files, or select inventory rows and refresh only those files. Selecting a folder for chat and indexing it are separate actions.

Keyword retrieval works without an embedding model. An enabled embedding profile adds semantic search; changing its model/revision or chunk settings requires reindexing. Knowledge can also use a configured MyAgent service. See [Knowledge](knowledge-analytics) for setup, OCR languages, source statuses and the service's selected-file scope.

Results include passages and available source locators. Changed, missing, redirected or detached sources are not silently reused as current evidence. **Verify** checks a hit against its recorded source hash. A verified passage is still an excerpt; read more of the source before making a whole-document claim.

## Review results and resume

Expand activity to inspect actions and generated-file cards. Approve the exact path and arguments, then open outputs and run their checks. **Stop** cancels remaining work without reversing completed actions. A persistence **Retry save** stores the result instead of repeating an external operation.

History retains workspace mode and conversation options. If the folder moved or was removed, select its current registered location before continuing. Removing a workspace does not authorize the agent to keep using an old indexed copy.

Use [File chat](ai-panel) for an open document's unsaved state. A disk attachment, an indexed passage and a live editor snapshot have different versions; identify which one you want the agent to use.
