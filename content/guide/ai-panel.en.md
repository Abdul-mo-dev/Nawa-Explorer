# File chat and document editing

Single-click a supported file to open its editor and File chat in the right sidebar. **File chat** in the editor returns to the same conversation. Resize the sidebar with its divider or hide/show it without losing the draft. Each file keeps its own text, model, sources and history, while General Agent stays in the main content panel. Select a Chat model and enable Tool calls for edits.


## Selection chat and ribbon AI

Nawa AI, Summarize and Polish prepare a request in the sidebar; review and send it with the chosen model. Focused chat uses the current selection and its unsaved draft: Word text or active header/footer story, spreadsheet cells or the selected chart/slicer/picture, slide objects or an active table cell, the active rich Markdown block or source range, an HTML element, or PDF text objects/regions.

The visible scope label describes what was captured. A rich Markdown block or a slide object includes that whole scope, not an invented character range. Selection-only requests exclude other document content, prior full-file history and ambient tools. Use full File chat for tasks requiring broader document tools; opening it from a selection-only session creates a separate whole-file conversation and keeps the earlier draft.

## What the model sees

Starting File chat applies local editor drafts to the in-memory document session, including the native Word editor's current content. It does not save the original file. Each message captures the current session's readable text, structure, ID and revision. Later edits become context on the next message.

If a saved file conversation is reopened, Nawa first matches an open session by path; otherwise it reads the saved file. Open the document when you need its unsaved version. Disk-only file context is limited to 25 MiB; supported editor sessions use the document engine's 64 MiB file limit. Context sent to a model is bounded and may require focused follow-up reads.

The composer offers the same **Task options** as other chats: selected skills, project instructions, reasoning and file-access policy. Additional attachments are separate message sources. Vision inputs require a compatible model. OCR or extracted text does not preserve every visual detail.

## Request and inspect changes

Ask for a specific result, such as “Update the title on slide 3 and keep its layout” or “Calculate the totals and export this worksheet as a new PDF.” The agent can list the open documents and inspect the chosen document's actual operation catalog before acting.

Every document mutation and save/export requires review. Check the document, operation, revision and arguments in its approval card. An approved edit changes the in-memory document; **Save** writes it to disk. Native revision guards prevent an older draft or full-document replacement from silently overwriting a newer edit.

The native UI and operation catalog cover Word content and formatting; spreadsheet cells, formulas and data tools; slide shapes, images, tables, charts and notes; PDF page/form/annotation/redaction workflows; and Markdown, HTML or text source. Exact operations and format restrictions are shown in their guides and capability reports. A protected, encrypted, unsupported or signed source can restrict editing.

Inspect the result in its document tab, use Undo/Redo where supported, and choose Save or Save As. Imported formats and a recovered source that changed outside Nawa require Save As. Export writes a separate file. Native Word, spreadsheet and slide PDF export also works for the agent and [CLI](cli); an output card records the destination, not a guarantee of visual correctness.

## Unsaved drafts and recovery

Nawa periodically checkpoints dirty editable documents, normally every 30 seconds. Checkpoints contain the actual in-memory document bytes plus pending text, cell, note and editor-field drafts. Native Word content is captured from its editor. This does not apply pending edits or overwrite the source as a side effect.

After an interrupted session, **Recover documents** lists available drafts with source status, time and size. Nothing is selected or restored automatically. Select the drafts to **Restore selected**, review them in their tabs, then save explicitly. If the original changed, disappeared or was imported, save to a new file. **Discard selected** removes only the chosen checkpoint after confirmation. A corrupt checkpoint is shown for discard and cannot be restored.

Successful saves and reviewed normal closes clean up their checkpoints. A source file is never deleted by discarding a recovery entry. Checkpoints are bounded: 64 MiB per document, 2 MiB of editor state, 100 entries and 512 MiB total. Errors or quota limits appear as recovery status; do not assume an edit made after the last successful checkpoint is recoverable.

## Transcript and stopping

Native chat renders Markdown, tables, highlighted code, Mermaid, SVG and mathematical notation. Completed HTML code blocks and adjacent CSS have a static preview with **Source** and **Open in editor**. The preview removes executable content and navigation, blocks scripts and network requests, and does not read local assets. If the operating system web component is unavailable, source remains visible. Open in editor creates an unsaved HTML document for inspection and explicit saving. Output-file cards retain their **Open** and **Check** actions; parser/hash checks are separate from reviewing rendered pages and data.

**Stop** ends further agent work; completed in-memory edits or exports remain. If receipt persistence fails, use Retry save rather than replaying a completed operation. See [Word](docs), [Sheets](sheets), [Slides](slides), [PDF](pdf), [Markdown](markdown) and [HTML](html) for the document's actual controls.
