# Markdown: source, native preview and PDF

Nawa edits the actual Markdown text and renders it with a native .NET preview. Headings, lists, tables, links, code highlighting, supported Mermaid diagrams, SVG images and mathematical notation are rendered without a browser page or JavaScript runtime.

Choose **Source**, **Preview**, **Split** or **Formatted** from **View → Document mode** in the ribbon. Home also provides Source, Preview and Split. These are mode buttons inside the compact ribbon; there is no second mode-tab row. Narrow groups open as dropdowns, and **Ctrl+F1** collapses or expands the command band. Save/Undo/Redo/Print stay in quick access; **File** contains Save as and the other document actions. Formatted mode retains its explicit Apply/Discard step.

## Open, create and save

Open a `.md` or `.markdown` file from **Files**, or create a Markdown file with **New document**. It opens in a document tab. **Save** writes the current source; **Save as** creates another Markdown file. Changing a filename extension is not a format conversion.

The **Home**, **Insert** and **View** ribbon tabs group source formatting, find/replace, inserts and display/export controls. A formatting or insert action wraps the actual source selection and uses the source editor's Undo/Redo history. Insert includes tables, links, image references, code, Mermaid, equations and task lists. The separate Formatted view keeps its explicit Apply/Discard workflow.

Pending source edits stay in memory until saved. If another program changes the source file, Nawa stops the conflicting save and keeps your edits. Use Save as to preserve a separate copy or reopen the external version. Closing unsaved work offers Save, Discard and Cancel. See [Files and formats](help://file-ops) and [Tabs and windows](help://tabs-and-windows).

## The four editing views

| View | What it does |
| --- | --- |
| **Source** | Edit the exact Markdown, including code, metadata, formulas and diagram definitions. |
| **Preview** | Read the current source draft with Nawa's native renderer. Saving is not required to preview changes. |
| **Split** | Edit the source beside its live preview. Drag the divider to adjust the two panes. |
| **Formatted** | Review and explicitly edit simple content. Advanced source constructs are protected from conversion. |

Switching views never rewrites the source. **Source** and **Split** are the appropriate editing views for documents containing diagrams, mathematics, code blocks, images, reference definitions, front matter, comments or other advanced syntax.

## Simple formatted editing

The simple formatter supports ordinary text, headings, bold, italic, lists, quotations, links and basic tables. It is deliberately limited to content that can be represented by its conversion pipeline.

1. Open **Formatted**. If the document contains unsupported constructs, the view explains the restriction and shows the unchanged source.
2. For eligible content, choose **Enable simple formatting**. Use the native formatting buttons or type in the editor.
3. The changes form a separate draft. The original source remains unchanged while you work.
4. Expand **Review generated source** to inspect the markup that will be written.
5. Choose **Apply formatted edits** to update the source, then Save. **Discard formatted edits** keeps the original source.

Applying formatted edits can normalize whitespace, Markdown delimiters and simple markup. Source mode preserves exact markup. Save, export and file-chat snapshot operations require a formatted draft to be applied or discarded first.

If the source changes while a formatted draft exists, Nawa retains the draft for review and prevents it from overwriting the newer source. Discard the old formatted draft before starting again from the current source.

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

Choose **Convert → Word document (.docx)**, or use **View → DOCX**, then choose an output file. Nawa converts supported headings, inline formatting, lists, tables and links to editable Word content. The current in-memory source is captured, including ordinary unsaved edits; a pending formatted draft must first be applied or discarded. Conversion creates a separate file and does not save over the Markdown source.

The Convert menu's **Include relative images inside this source folder** option is off by default. Enable it to include supported pictures from that folder or its subfolders. Embedded base64 bitmap pictures are supported. Remote resources are not downloaded by DOCX conversion. Browser layout and embedded raw HTML are not reproduced; Mermaid and mathematical source remain text. Choose PDF to preserve their supported rendered appearance. **Convert → HTML** produces static HTML with script execution blocked. Review conversion warnings and the output before sharing.

## File chat and language

**File chat** opens an agent conversation for the current file. Ordinary source edits are applied to the in-memory document before its snapshot is shared; a separate formatted draft must be applied or discarded first. Review proposed source changes before saving them to disk.

The interface and guide support English, Japanese and Arabic. Change the interface language in **Settings**. See [AI models](help://ai-models) and [HTML](help://html).

## Graph and backlinks

Use **View → Graph** or **View → Backlinks** in the ribbon to open **Links**. The graph shows local Markdown connections; **Backlinks**, **Outgoing links** and **Unresolved** list the corresponding documents or missing targets. Select a document in a list to open its editor and file chat.

The scan uses the closest registered workspace containing the document, or its containing folder when there is no registration. Save a new document first. Its current unsaved Markdown participates in the scan; other files are read from disk. Ordinary Markdown links, reference links and `[[wiki links]]` are supported. Ambiguous wiki names remain unresolved. Code examples, external URLs and paths outside the scanned root do not become document connections. **Refresh links** updates the view after source or external changes.

Scanning is bounded to 400 Markdown files, 10,000 directory entries, 16 MiB of text and 8,000 links, with a 1 MiB limit per file and a depth limit. Dependency/build folders and detected symbolic links/junctions are skipped. The drawing shows at most 60 documents and 160 edges; lists use the complete bounded scan. Limits and inaccessible files produce a visible warning, so an empty backlink list does not prove that no larger workspace document links here. This view does not rewrite or save source files.
