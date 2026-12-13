# Word documents

Nawa opens Word documents in a native, paginated editor. Type directly on the page and use **Home**, **Insert**, **Draw**, **Design**, **Layout**, **References**, **Mailings**, **Review** and **View**. Selecting a table, picture, shape or header/footer exposes the matching contextual tabs. The ribbon uses a single 32-pixel tab row above an 80-pixel command band; compact mode reduces the band to 38 pixels. These are logical pixels and follow display scaling. Commands and tab headers scroll horizontally at narrow widths. Use **Ctrl+Alt+K** to switch compact mode and the arrow or **Ctrl+F1** to collapse the command band. Clicking a tab while collapsed opens the full ribbon; clicking the selected tab collapses it again. The density choice is remembered for this editor. All edits stay in the document session until saved.

**Save**, **Undo**, **Redo** and **Print** share the tab row. Open **File** at the start of the ribbon for **Save as**, opening/creating documents, print, conversion/export, format support and closing the tab. Print and Convert remain available in File at narrow widths. The Home AI commands open the document's sidebar conversation and can capture the current selection.

## Open or create

Open DOCX, DOCM, DOTX, or DOTM from Files or Ctrl+O. Create a document through **Files → File actions → New document** and choose Word. ODT, OTT, legacy DOC/DOT, RTF, and HWPX use native C# importers. No external Office converter is required. Legacy DOC import covers Word 97–2003 binary documents; encrypted files and older incompatible binary variants report a specific error. Imported files open as editable copies: use Save as to create DOCX; the original import file is preserved. Read any import warnings before editing complex content.

## Write and format

Place the caret on the page and type. Select text before applying font family, size, bold, italic, underline, strikethrough, subscript or superscript. Choose an installed font from the editable font box or type its name and press Enter. Sizes are shown in points. Enter applies a typed font or size; Escape cancels the uncommitted entry. The controls follow the active text selection, including a header, footer or shape text editor, and show mixed formatting when the selection contains several values.

**Text color** and **Highlight** provide theme shades, standard colors and a custom hex-color field. Use Automatic or No Color to remove the corresponding direct color. The style gallery previews the document's real paragraph styles; **More styles** includes Title, Heading 1–6 and Quote, creating a missing built-in definition when it is applied. Bullets, numbering and multilevel list galleries apply actual list definitions, with custom symbols, number formats and starting values. Home also provides indentation, alignment and paragraph spacing. **Format Painter** copies the selected character and paragraph formatting: select the destination to apply once, double-click the command to keep applying it, or press Escape to stop.

Cut and Copy put plain text, formatted HTML and Nawa's rich document fragment on the system clipboard. Paste accepts rich HTML text and tables from other applications, Nawa fragments, plain text and clipboard images. Open the Paste arrow for **Keep source formatting**, **Merge formatting**, **Keep text only**, **Picture** or **Paste Special**. Embedded HTML pictures are accepted; linked external images and active HTML content are not fetched or run. Clipboard HTML/text are bounded to eight million characters, Nawa fragments to 16 MB and images to 40 million pixels. A paste is one undoable edit.

Quick-access Undo/Redo and **Ctrl+Z / Ctrl+Y** use the native editing history, including edits made inside a header, footer or shape. **Review → History → Undo typing / Redo typing** is also available. Saving or starting File chat captures the current editor content, including an open rich editing area.

## Insert content

In **Insert**, choose Table and select a size from the grid palette or enter its row and column count, or choose Picture and select a local image. Images are bounded to 16 MB and 40 million pixels. GIF, WebP, TIFF, and other accepted raster images are normalized when necessary for Word compatibility. Link accepts HTTP, HTTPS, or email addresses. Page break, Page number, Header, Footer, Shapes and Text Box are available from Insert.

Inserting a table places the caret in its first cell and opens **Table Design**. This tab supplies real style previews, shading, borders and options for header/total rows, first/last columns and banding. **Table Layout** inserts or deletes rows and columns, merges or splits cells, fits/distributes their sizes, changes cell alignment and repeats header rows. Both tabs are available while a table cell is selected; leaving the table restores the preceding regular tab. A command that needs a selection reports that requirement instead of modifying an unrelated object.

### Headers, footers and shape text

Choose **Header → Edit Header** or **Footer → Edit Footer**, or double-click the page's header/footer margin. A rich editor opens in that page area. Select text there and use the same Home font, paragraph, list, style and clipboard commands used in the body. The **Header & Footer** tab inserts page/count/date fields or pictures, switches sections and manages Link to Previous, different first-page/odd/even variants and the distance from the page edge. **Close Header and Footer** returns to the body. Changes share the document's Undo history and are included in Save while the area remains open.

Selecting a picture opens **Picture Format**; selecting a shape opens **Shape Format**. These tabs target the selected object for dimensions, rotation, wrapping and stacking. Picture properties include numeric cropping and aspect ratio; shape controls include fill, outline and **Edit Text**. Shape text uses a rich editor with the same selection and formatting commands. Selection chat identifies the active body, header, footer or shape text range.

**Design → Themes** applies an Office, Facet, Ion or Retrospect palette and font pair. Choose Colors only to keep the font choices, or edit the heading, body and East Asian families and choose Apply font pair. Directly formatted text can override the theme. Design also contains page color, Watermark and Page borders. Watermark inserts a behind-text header shape across the document; choose a preset or enter text, size, color and diagonal orientation. Remove Nawa watermark keeps other header content. Page borders apply to all sections and can be removed with the same menu.

**References** inserts or refreshes a native table of contents from heading styles, inserts footnotes/endnotes and numbered captions, and updates supported fields/page numbers. Native contents are saved as an editable content control and refreshed by Nawa; this is not a guarantee of Word's automatic field-refresh behavior.

In **Sources / citation**, add a source tag, type, author, title, year, publisher and URL, then Save source. Select an existing source to update its metadata. Insert citation adds a real reference field at the current selection; Bibliography inserts the stored source list. The native display uses basic author/year formatting, so review the bibliography's final scholarly style. **Index** marks an entry after the selection without replacing its text, then inserts an index from marked entries. **Cross-reference** can wrap the selected text in a named bookmark and insert a text or page-number reference to it. These are editable document fields with undo support.

**View** provides formatting marks, zoom/page-fit controls and PDF, Markdown or HTML export. Markdown/HTML export retains supported main-body text and tables and reports the richer structures it cannot reproduce; use PDF when the page appearance is the intended result.

## Page layout and output

**Layout** provides portrait/landscape, 13 paper presets plus custom sizes, six margin presets plus custom/mirrored margins, and one/two/three columns with custom count, gap and separator. Layout choices target the current section; the custom paper-size dialog can also apply its size to every section. Breaks include page, column and next/continuous/odd/even section breaks. Zoom and page-fit controls are in **View**. Export PDF writes a separate paginated PDF using the native document renderer. **Print** or Ctrl+P prepares the current document snapshot, then opens the platform print workflow. On Windows this uses the native print dialog; Linux/macOS use the available CUPS printers. Canceling a print dialog submits no job.

The installed fonts affect wrapping and page breaks. Missing fonts use available fallbacks. Check a PDF before sharing when the source contains complex layouts, floating objects, embedded Office content, or specialized typography; this editor is not a guarantee of identical Microsoft Word layout.

Arabic and mixed-direction paragraphs use native bidirectional layout. Pointer selection, visual arrow-key movement, selection collapse, editing and Undo share the same caret positions used by the renderer. These behaviors and multilingual PDF text are covered by regression tests. Complex typography and pagination still depend on the source document and available fonts.

## Pictures, equations, and content controls

**Insert → Picture properties** opens the current pictures with a preview. Choose the picture, set width, height and rotation, and enter crop percentages for its left, top, right and bottom edges. Apply updates the chosen picture; Undo restores its earlier state.

**Insert → Equation** inserts a new equation or edits a chosen existing equation. The native palette builds fractions, roots, scripts, operators, brackets and structured expressions with a live preview. Apply stores real Word math; it does not paste a screenshot of the formula.

**Insert → Content controls** provides supported text, checkbox, date and list controls with their labels/tags and values. Select the target control before changing its properties. Locked or unsupported controls report their restrictions. **Table Design → Shading and borders** applies a fill and border color/width to selected cells, with separate Clear shading and Remove borders choices. **View → Formatting marks** toggles invisible paragraph/spacing marks in the editor without printing them.

## Mail merge

Open **Mailings → Choose recipients** and select CSV, TSV or XLSX. Choose the worksheet for XLSX or the delimiter when prompted. Use **Review recipients** to inspect and edit the loaded recipient values. These working values remain separate from the source list.

Choose a column and **Insert merge field** at the caret, then **Preview records** to move through recipients in a separate native preview. The template remains editable and unchanged by preview. Set the first and last record to include, then choose **Merge to one DOCX** or **One DOCX per record**; the latter writes a ZIP containing the individual DOCX files. Output uses a new destination. Headers, footers, styles and pictures are copied with independent relationships so one recipient's document cannot share mutable IDs with another.

Lists are bounded to 16 MB and 10,000 records. Ordinary MERGEFIELD fields and supported formatting are available. Advanced conditional/NEXT rules are reported as unsupported. Recipient import, preview and export also have reviewed native agent/CLI/MCP operations.

## Find, replace, and review

In **Home → Editing** or **Review → Editing**, open **Find** or **Replace**, enter the search and optional replacement text, then choose Find next, Replace or Replace all. Track changes toggles tracked editing. Accept change/Reject change act on the selected change; Accept all/Reject all resolve the document's changes. Signed or protected documents may open read-only. Nawa does not run embedded VBA macros. Macro-enabled packages require a compatible destination when macro data is present; changing a filename extension is not a safe conversion.

**Review → Comments** lists comments and replies. Select text to add a comment, choose a thread to reply, edit its text, resolve/reopen it or delete it. The operations participate in native Undo and survive save/reopen. Existing tables of contents, figures, field instructions, structured controls and tracked paragraphs are retained by the supported Word bridge; accepting/rejecting changes updates the current model.

## Ask about a selection

Select text and choose **File → Ask about selection**. Expand the captured-selection summary to inspect what will be sent. Selection mode sends that captured content and your current question, with document-wide context, prior conversation and tools excluded. A PDF selection can instead provide text or a bounded image region to a vision-capable model.

For Word, **Replace selection with this response** applies the chosen answer to the captured range through the native editor and its Undo history. If you edit the document or the session revision changes, capture the selection again before sending or replacing. This prevents a response from silently replacing a different passage. Ordinary File chat remains available for reviewed whole-document work.

## Save, recovery, and File chat

Save writes the current document. Save as selects a new destination. If the disk file changed outside Nawa, the save stops and retains your edits. Choose another destination or reconcile the external version. Closing changed work offers Save, Discard, or Cancel.

Recovery snapshots retain unsaved native editor content. After an interrupted session, review available copies from the recovery prompt or **See more → Recover unsaved documents**. Restore opens a copy for review; changed or missing originals require Save as. Recovery is separate from saving your document.

**File chat** captures the current in-memory version for the agent. Review proposed document operations, inspect the result in the editor, and save when satisfied. See [Files](help://file-ops), [Tabs and windows](help://tabs-and-windows), and [Fonts](help://fonts).

## Import Hangul documents

Open an HWP 5.x (`.hwp`) or HWPX (`.hwpx`) file from **Files** or **File → Open**. Nawa's managed C# importer opens an editable Word copy. Use **Save as** to create a new `.docx` file; the Hangul source is never overwritten. CLI/MCP extraction, indexed knowledge and supported Office attachments use the same native import content.

The import reconstructs Unicode text, character and paragraph formatting, font references, page sizes and margins, merged and nested tables, cell formatting, supported embedded pictures, and supported header/footer/page-number content. Read the conversion warnings shown with the imported document and compare pages when layout matters. Missing original fonts can change line breaks and pagination.

Some Hangul structures have a different result in Word: automatic numbering becomes editable static text, text-box content moves into document flow, and unsupported equations, decorative shapes, OLE behavior, footnotes/endnotes and field behavior are reported. Multiple columns, vertical text, extra odd/even headers, custom tab stops and some picture/table effects need review. Nawa does not save HWP/HWPX output. HWP 3.x, password/DRM/distribution-only files, protected personal-information files and signed sources are explicitly rejected; external linked resources and scripts are never executed or fetched.

Hancom acknowledgement:

> 본 제품은 한글과컴퓨터의 글 문서 파일(.hwp) 공개 문서를 참고하여 개발하였습니다.

## Zotero citations

With the Zotero desktop application running locally, open **References → Zotero**. The menu provides **Add/edit citation**, **Add/edit bibliography**, **Refresh**, **Document preferences** and **Unlink citations**. Nawa connects to Zotero's local integration endpoint at `127.0.0.1:23116` only when you choose an action. If it is unavailable, the document is left unchanged.

Place the caret where the citation belongs or inside an existing citation to edit it. Complete the Zotero dialog. Changes are staged until Zotero completes the operation, then applied as one native undo step. Use the document's normal **Save** command to persist them. Document citation preferences and real field codes/results survive DOCX saving and reopening. Unlink keeps the displayed citation text while removing its live field code.

Turn off Track changes before beginning; existing revisions are retained. This integration supports in-text citations and bibliographies, including Zotero's rich RTF results. Note-based styles, Zotero note HTML insertion, placeholder conversion, document transfer, and nested or cross-cell fields are refused explicitly. Unsafe field replacements that would discard embedded structures are also refused. Closing, navigating away, reloading, canceling, losing the connection or changing the document during the transaction prevents staged changes from being committed. The protocol and document round-trip are covered by controlled local-peer tests; interaction with your installed Zotero application still needs a desktop acceptance check.

## Draw with ink

Open **Draw** to choose Pen, Highlighter, Stroke eraser or Clear ink. Choose a color swatch or enter `#RRGGBB`, then set a width from 0.25 to 36 points. Draw with the mouse or pen pointer. Escape cancels the current gesture. A stroke remains on the page where it started; scrolling, zooming, navigating, reloading or editing while a gesture is active cancels that unfinished gesture.

Each completed gesture is one native undoable edit. The eraser and Clear ink affect Nawa ink only, preserving unrelated pictures and document content. Save through the document tab. DOCX stores the actual vector SVG stroke and a PNG fallback, with anchor metadata so reopening retains its position even in long paragraphs spanning pages. No sidecar file is required.

Turn off Track changes before drawing. A page containing only a table needs a body paragraph for the stroke anchor. Limits are 4,096 points per stroke, 1,000 strokes or 16 MiB of SVG stroke data per document; fallback images add size. Width is uniform; pressure variation and handwriting recognition are not provided. DOCX retains editable ink; PDF is a visual export. If a Zotero citation rewrite is blocked because its paragraph also contains ink, clear that paragraph's ink before retrying.
