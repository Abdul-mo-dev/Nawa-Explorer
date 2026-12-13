# HTML: source, confined preview and PDF

Nawa edits the actual source of `.html` and `.htm` files. Source editing is native C#. The optional live HTML preview uses the operating system web component, with document scripts and remote requests disabled by default.

Choose Source, Preview, Split or Formatted from the ribbon. Save/Undo/Redo/Print share its tab row. Ctrl+F1 collapses commands, Ctrl+Alt+K switches full/compact density, and narrow commands scroll horizontally. File includes Save as and Auto save. Simple whole-body Formatted mode keeps its explicit Apply/Discard step; the element inspector below edits complex pages without whole-body conversion.

## Open, create and save

Open HTML from **Files**, or create it with **New document**. A new file starts with a small HTML skeleton. **Save** writes the source; **Save as** creates a separate file. Changing an extension does not convert the file.

The native **Home**, **Insert** and **View** ribbon tabs provide source formatting, find/replace, undo/redo, markup snippets and mode/export controls. Insert adds supported tables, links, image references, code, sections or buttons at the source selection. **Page skeleton** is restricted to an empty document so it cannot replace an existing page silently.

Unsaved source remains in the tab. If another application changes the file on disk, Nawa stops a conflicting save and keeps your work. Closing unsaved work offers Save, Discard and Cancel. See [Files and formats](help://file-ops) and [Tabs and windows](help://tabs-and-windows).

## Source, Preview and Split

**Source** edits tags, text, styles, comments and JavaScript exactly as text. Saving the source does not execute it or rewrite it through a visual DOM serializer.

**Preview** displays a prepared copy of the current source draft. **Split** places the editable source beside that preview; drag the divider to resize the panes. Changes refresh the preview after a short pause in typing.

Preview interactions do not replace the source. For example, script-created DOM elements or text typed into a web form are transient preview state, not saved HTML edits.

The native web component must be available. Windows uses WebView2; Linux typically uses WebKitGTK. If the component or an operation is unavailable, Nawa displays an error while keeping Source usable.

## Script and remote-content controls

Two separate options appear above Preview and Split:

- **Run document scripts** allows the document's scripts to execute in its preview. It does not enable Nawa's file, settings, connection or agent APIs inside that page.
- **Load remote content** permits HTTP/HTTPS resources and web connections. Leave it off to prevent the preview's external requests.

Both start off. Local script execution can be enabled while remote requests stay blocked. Enabling remote content does not, by itself, enable document scripts.

The prepared page has a restrictive content security policy. It cannot replace that policy, install a different asset base, submit a form, create a child frame, register a worker or navigate freely to a new page. Web and email navigation is intercepted; choose **Open selected link** to deliberately open a supported selected destination externally. New-window requests follow the same rule.

These controls govern this preview. Saving the HTML and opening it in another application uses that application's behavior.

## Local assets and preview limits

Nawa can embed supported images, local stylesheets and—when scripts are enabled—local JavaScript files. The asset must be inside the HTML file's folder or one of its subfolders. Parent-directory traversal, escaped traversal, network-file addresses and file/directory links that bypass this boundary are rejected.

Local stylesheet image and font URLs resolve relative to that stylesheet's folder while remaining inside the document folder. Local CSS imports are not followed. Responsive `srcset` references are disabled in the prepared copy, so an authorized `src` image is the fallback. Relative JavaScript module imports and a complete multi-file web application are not provided by this preview.

The prepared HTML, including embedded assets, is limited to **2 MB**. An oversized preview reports an explicit error; it does not truncate or overwrite the original source. Local asset references are also bounded. Preview is intended for reviewing documents, not for serving a complete website.

Save and Save as retain the source's paths. They do not copy assets, download dependencies or rewrite a site folder. Moving an HTML file can change its relative references.

## Select and edit an element

Choose **Insert → Select element**, then click an element in Preview or choose it in the native inspector list. The inspector edits that element's inner HTML and inline CSS. **Apply content** and **Apply style** update the exact source span while retaining surrounding CSS, scripts, siblings and document structure. Undo/Redo works for these edits. Save writes the resulting source. Source changes invalidate stale selections.

Only elements mapped to the original source can be applied; script-created preview DOM is not silently saved. Use Source for element attributes and empty elements. The inspector remains a source editor, not a full browser page-design application.

**Ask Nawa about element** captures only the selected element, including unsaved changes. **AI theme** prepares a whole-page redesign request using Minimal, Editorial, Technology, Playful or Dark; review the request before sending it. **Present** opens a presentation window; F11 toggles full screen and Escape closes it. The same preview permissions apply.

## Formatted editing without losing the original page

**Formatted** supports an explicitly enabled simple-content editor for ordinary text, headings, bold, italic, lists, quotes, links and basic tables.

HTML containing scripts, stylesheets, layout markup, images, comments, custom attributes or other unsupported structures stays in source editing. The Formatted view explains this boundary instead of replacing the page with a simplified body.

For eligible content:

1. Choose **Enable simple formatting**.
2. Type or use the formatting buttons. The original HTML stays unchanged while these edits are a separate draft.
3. Expand **Review generated source** to inspect the replacement.
4. Choose **Apply formatted edits**, then Save; or **Discard formatted edits** to keep the original.

Applying normalizes the simple body markup. For a complete HTML document, Nawa replaces only the body's original source span and retains the existing document envelope, head and title. Switching views does not modify either part.

Save, export and file-chat snapshots require a formatted draft to be applied or discarded first. If the original source changes while that draft is open, it cannot overwrite the newer source.

## Export PDF and print

Choose **Export PDF** in Preview or Split. Nawa first loads a new prepared snapshot of the current source and options. It waits for that exact page, its image completion and font readiness, then asks the native web component for a PDF.

The export is tied to the source revision and draft generation. Editing the source or changing preview options during rendering invalidates the result; changes made while choosing the destination are checked again. This avoids exporting an older browser page after recent typing.

With scripts enabled, the result captures the rendered page after script execution and readiness. Animation and continuous script changes are not a reproducible static layout. Review the PDF before relying on it. Browser print CSS and the operating system backend determine pagination and supported PDF details.

The preview has a 30-second readiness/print deadline and a 64 MB PDF bound. Some operating system web components may not implement PDF export; that produces an explicit error, and the HTML source remains available.

Use the document **Print** command or **Ctrl+P** for native printing of the same freshly rendered PDF workflow.

## Convert HTML to Word

Choose **Convert → Word document (.docx)**, or **View → DOCX**, to create an editable Word copy of the current source. Supported paragraphs, headings, inline formatting, lists, hyperlinks, tables and pictures become document content. The Convert menu offers an explicit option for relative pictures inside the source folder; it is off by default, and remote pictures/styles/scripts are never fetched by this conversion.

This conversion reads HTML source without running it. CSS page layout, scripted DOM changes, interactive controls and browser print styling are not equivalent Word features. Complex table row spans are flattened with a warning. Use the fresh-preview PDF workflow when the browser-rendered appearance matters, and retain the HTML original and its assets. A changed source revision or destination conflict blocks an outdated export.

## File chat, encoding and languages

**File chat** can explain source or propose edits. Ordinary text drafts are applied to the in-memory document before sharing its snapshot. Apply or discard separate formatted edits first. Review generated source and save only the changes you intend to keep.

Supported source encoding and its byte-order marker are retained by the document service. Unsupported encoding or binary input is rejected rather than guessed.

The interface and guide support English, Japanese and Arabic. Change language in **Settings**. See [Markdown](help://markdown), [AI models](help://ai-models) and [Files and formats](help://file-ops).
