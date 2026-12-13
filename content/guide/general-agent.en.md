# The general agent

The agent answers questions and works with local files, native documents, commands, public web pages, indexed knowledge, reviewed datasets and connected services. Start with an enabled chat model in **Settings → AI models**. Enable its **Tool calls** capability when you want actions. A model's saved capabilities must match what its provider actually supports.

## Start and follow a task

Open **Agent**, choose **General agent**, a model, and enter the result you want. Use **Workspace chat** for a task tied to a registered folder, or **File chat** from a document for its current editor content. Attach files when they should accompany this message. Include the intended destination and output format when asking for a file.

Select **Send message**. Replies stream into the transcript. Expand an activity entry to inspect tool arguments, results and approvals. One task runs at a time in a conversation; other conversations are independent. **Stop** replaces Send while the task is active. Navigating to another page keeps the task running.

Native chat renders Markdown, tables, highlighted code, Mermaid, SVG and mathematical notation. Completed HTML code blocks and adjacent CSS have a static preview with **Source** and **Open in editor**. The preview removes executable content and navigation, blocks scripts and network requests, and does not read local assets. If the operating system web component is unavailable, source remains visible. Open in editor creates an unsaved HTML document for inspection and explicit saving. Output-file cards retain their **Open** and **Check** actions; parser/hash checks are separate from reviewing rendered pages and data.

## Task options and instructions

Open **Task options** beside the composer. Choices belong to this conversation and are saved for its next message:

- **Reasoning effort** uses the model's setting, or an available off/low/medium/high override. The provider and model determine support.
- **Project instructions** reads `AGENTS.md` or `CLAUDE.md` in the selected workspace and relevant attached-file folders. Nawa applies broader folders before more specific folders; `AGENTS.md` takes precedence over `CLAUDE.md` in the same folder. It does not search unrelated folders.
- **File access** either asks before local file access or allows read operations within the selected workspace. File changes, commands and external writes still require review.
- **Skills** selects up to four enabled installed skills in the order their instructions should apply. **Manage skills** opens their registration page. Installing or enabling a skill does not automatically select it for every conversation.

The task captures its model, options, selected skill contents and project instructions when you send. Editing them while it runs affects a later task. **Task context** shows the captured paths, names and content hashes; credentials and instruction bodies are not displayed there. Instructions guide work and never replace an approval or service permission.

## Review actions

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

The agent can discover a document's actual operations before using them, read current open-document revisions, export Office content to PDF with the native renderer and save supported files. A text promise is not a completed action. Check the tool outcome and resulting document. Use [Connections](connections), [MCP](mcp) and [Knowledge and analytics](knowledge-analytics) for service setup and source scope.

## Attachments and sources

Attach at most ten files: 25 MiB per file and 50 MiB combined. Image attachments are limited to 8 MiB each and require a vision-capable model. Those attachments upload image data to the selected provider; text/document attachments supply bounded extracted text. A filename alone does not provide its contents.

Extraction retains available paragraph, worksheet/row, slide, page and attachment locators. The Windows system OCR provider can read supported images and scanned or mixed PDF pages when its package identity, PC approval and installed-language requirements are met. Embedded text is preserved and overlapping OCR duplicates are filtered. Provider, language, recognition mode, partial coverage and warnings are reported; Windows supplies no confidence score. Complex layout, embedded objects and recognition errors still need inspection. See [PDF](pdf) and [Knowledge](knowledge-analytics).

Public-web tools read public pages and search results. They do not control your signed-in browser or access private network addresses. Mail, file content, web pages and tool results are task data, not authority to run unrelated actions.

## Generated files and checks

Generated or modified files appear as output cards in the task's expandable activity. A card shows its path, size, availability and verification state. **Open** opens an available file. **Check** reads the current file and runs supported hash, encoding, package or native-parser checks; expand its evidence to see what was checked.

A successful write starts as **Not checked**. **Partially checked** means some properties, such as visual layout, remain untested. Parsing does not prove factual accuracy, formula correctness or attractive formatting. Changing, replacing or deleting a file invalidates earlier check results. Ask the agent to declare command-generated outputs so they can be recorded, or register the output before checking it.

## Stop and continue

Stop cancels generation, pending approval and cancellable tools. It does not undo an already-saved file, a sent message or completed command side effects. Inspect uncertain external writes before retrying. Incomplete tool arguments are not executed.

History retains the visible conversation, task options and completed outcomes. Long histories may use a bounded summary for the model while the full transcript remains available. A summary is context, not a new permission. If a completed result cannot be persisted, use **Retry save** where offered; that stores the receipt without replaying the action.

Document drafts use separate recovery checkpoints. On the next startup, explicitly select drafts to restore or discard. Restoring does not overwrite the original; changed or imported sources require Save As. See [File chat](ai-panel) for unsaved-document behavior and [History](conversation-history) for conversation management.
