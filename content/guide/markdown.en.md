# Markdown: native block editing, source and PDF

Markdown opens in **Formatted**, a native block editor with rendered headings, lists, tables, code, Mermaid and equations. Choose **Source**, **Preview**, **Split** or **Formatted** from the ribbon. Switching views preserves the source.

**File**, Save, Undo, Redo and Print share the ribbon tab row. **Ctrl+F1** collapses or expands commands; **Ctrl+Alt+K** switches full and compact density. Commands scroll horizontally when space is narrow. **File → Auto save** enables saving existing editable files after the configured idle interval; new files and separate staged drafts still need an explicit save or apply.

## Edit a block directly

Select a block and press **Enter**, or double-click it, to edit supported prose with the native rich editor. Home formatting applies to that active block. Changes immediately join the normal document draft: use Undo/Redo and Save without a separate formatting-activation or Apply step.

Press **F2** to edit a block's exact Markdown. Complex blocks, such as code, Mermaid, equations, front matter or syntax that cannot round-trip through rich formatting, use this source editor within the block. Other blocks remain rendered. **Escape** leaves editing; use Undo to reverse a change.

Rich editing can normalize markup inside the edited block. The source before and after that block is preserved exactly, including neighboring diagrams and metadata. An advanced block no longer prevents ordinary paragraphs elsewhere in the document from being edited visually.

## Views and insertion

| View | Use |
| --- | --- |
| **Formatted** | Default native block editor; edit prose visually or a complex block as source. |
| **Source** | Edit the complete exact Markdown text. |
| **Preview** | Read the current in-memory source with the native renderer. |
| **Split** | Edit source beside preview and resize the two panes. |

**Insert** provides real link, image and table choices, together with code, Mermaid, equations and task lists. Images may use a reference or an explicitly chosen local file; the local embed option is bounded to 1 MB. **Outline** jumps to a heading. Source formatting operates on the actual selected characters; formatted operations use the active block.

## Open, save and chat

Open `.md` or `.markdown` from **Files**, or use **New document**. Save writes current source; Save as creates a separate file. A changed file on disk stops a conflicting save while preserving your draft. Closing unsaved work offers Save, Discard and Cancel. See [Files and formats](help://file-ops) and [Tabs and windows](help://tabs-and-windows).

**Nawa AI**, **Summarize** and **Polish** prepare a request in the file-chat sidebar for review and sending. Focused chat receives the active formatted block or the selected source characters, including unsaved changes. It labels block scope explicitly; it does not claim that only a character subset of a rich block was captured. **File chat** opens whole-file context separately.

## Diagrams, formulas and code

Use fenced code blocks with a language name for syntax highlighting. A fenced block labeled `mermaid` is sent to the native diagram renderer. Mermaid syntax support depends on that renderer; unsupported or invalid diagrams may appear as a source fallback in Preview.

Use `$ ... $` for inline math and `$$ ... $$` for display math. The native mathematics renderer supports its available LaTeX-style notation; it is not a complete TeX installation.

HTML embedded in Markdown does not execute scripts. The preview uses Markdown rendering rather than treating the file as a web application.

## Images and links

Local image references must resolve inside the Markdown file's folder or its subfolders. File or directory links that escape this boundary are rejected. Supported embedded image data and same-folder raster/SVG images can be displayed.

**Load remote content** is off by default. Enabling it permits remote HTTP/HTTPS images for this document view. It does not download those images into the Markdown file. Supported web and email links open only when activated.

Saving or using Save as preserves the references written in your source; it does not collect an asset folder or rewrite image paths. Moving a Markdown file can therefore change how its relative references resolve.

## Export PDF and print

Choose **Export PDF** in Preview or Split. Nawa renders the same native Markdown presenter used by Preview, including its diagrams, formulas, code styling and loaded images. The source revision and draft are checked during rendering and again before export; a source change invalidates the old result.

The PDF contains **selectable text and vector graphics** from the native preview:

- Pages use A4 proportions. Text and drawn shapes are not flattened into a page screenshot; embedded raster pictures remain raster.
- Text can be selected and searched, and supported visible web links retain PDF link annotations. Tagged PDF accessibility is not currently provided.
- Content beyond the visible preview is included across multiple pages.
- Fitting text lines and images are moved together at page boundaries. Objects taller than a page may span pages.
- Export is bounded to two million source characters, 100 pages and 64 MB.
- A diagram that cannot render or assets that do not finish loading produce an explicit error instead of a success claim.

Use the document **Print** command or **Ctrl+P** to send this rendering through the native print workflow. Inspect the resulting PDF or print preview when precise pagination matters. Keep the Markdown original and its assets for future editing; review PDF reading order and page breaks when they matter.

## Convert Markdown to Word or HTML

Choose **Convert → Word document (.docx)**, or use **View → DOCX**, then choose an output file. Nawa converts supported headings, inline formatting, lists, tables and links to editable Word content. The current in-memory source is captured, including current unsaved block or source edits. Conversion creates a separate file and does not save over the Markdown source.

The Convert menu's **Include relative images inside this source folder** option is off by default. Enable it to include supported pictures from that folder or its subfolders. Embedded base64 bitmap pictures are supported. Remote resources are not downloaded by DOCX conversion. Browser layout and embedded raw HTML are not reproduced; Mermaid and mathematical source remain text. Choose PDF to preserve their supported rendered appearance. **Convert → HTML** produces static HTML with script execution blocked. Review conversion warnings and the output before sharing.

## File chat and language

**File chat** opens an agent conversation for the current file. Current source and block edits are included before its snapshot is shared. Review proposed source changes before saving them to disk.

The interface and guide support English, Japanese and Arabic. Change the interface language in **Settings**. See [AI models](help://ai-models) and [HTML](help://html).

## Graph and backlinks

Use **View → Graph** or **View → Backlinks** in the ribbon to open **Links**. The graph shows local Markdown connections; **Backlinks**, **Outgoing links** and **Unresolved** list the corresponding documents or missing targets. Select a document in a list to open its editor and file chat.

The scan uses the closest registered workspace containing the document, or its containing folder when there is no registration. Save a new document first. Its current unsaved Markdown participates in the scan; other files are read from disk. Ordinary Markdown links, reference links and `[[wiki links]]` are supported. Ambiguous wiki names remain unresolved. Code examples, external URLs and paths outside the scanned root do not become document connections. **Refresh links** updates the view after source or external changes.

Scanning is bounded to 400 Markdown files, 10,000 directory entries, 16 MiB of text and 8,000 links, with a 1 MiB limit per file and a depth limit. Dependency/build folders and detected symbolic links/junctions are skipped. The drawing shows at most 60 documents and 160 edges; lists use the complete bounded scan. Limits and inaccessible files produce a visible warning, so an empty backlink list does not prove that no larger workspace document links here. This view does not rewrite or save source files.
