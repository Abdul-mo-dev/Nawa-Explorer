# Word documents

Nawa opens Word documents in a native, paginated editor. Type directly on the page, select text, and use the **Home**, **Insert**, **Layout**, **Table**, **Mailings**, and **Review** tabs above it. The document toolbar contains Save, Save as, Undo, Redo, Print, and File chat. All edits stay in the document session until saved.

## Open or create

Open DOCX, DOCM, DOTX, or DOTM from Files or Ctrl+O. Create a document through **Files → File actions → New document** and choose Word. ODT, OTT, legacy DOC/DOT, RTF, and HWPX use native C# importers. No external Office converter is required. Legacy DOC import covers Word 97–2003 binary documents; encrypted files and older incompatible binary variants report a specific error. Imported files open as editable copies: use Save as to create DOCX; the original import file is preserved. Read any import warnings before editing complex content.

## Write and format

Place the caret on the page and type. Select text before applying font family, size, bold, italic, or underline. The style selector offers Normal, Title, Heading 1–3, and Quote. Home also provides bullets, numbering, and left, center, and right alignment. Use Copy and Paste, or your platform's clipboard shortcuts. Text pasted from another application is accepted as plain text; copying within the editor can retain its local rich selection.

**Undo typing** and **Redo typing** undo local editor changes. The document-level Undo and Redo controls operate on applied session revisions. Saving or starting File chat first captures the current editor content; you do not need to retype a draft into another panel.

## Insert content

In **Insert**, choose Table and enter its row and column count, or choose Picture and select a local image. Images are bounded to 16 MB and 40 million pixels. GIF, WebP, TIFF, and other accepted raster images are normalized when necessary for Word compatibility. Link accepts HTTP, HTTPS, or email addresses. Page break, Page number, Header, and Footer are in the same tab; Header and Footer open a text field and an Apply action.

Select a table cell before using **Table** to insert or delete rows and columns, merge or split cells, fit the contents, or repeat header rows. A command that needs a selection reports that requirement instead of modifying an unrelated object.

## Page layout and output

**Layout** controls portrait/landscape, A4/Letter paper, normal/narrow margins, two-column layout, zoom, and Fit page. Export PDF writes a separate paginated PDF using the native document renderer. **Print** or Ctrl+P prepares the current document snapshot, then opens the platform print workflow. On Windows this uses the native print dialog; Linux/macOS use the available CUPS printers. Canceling a print dialog submits no job.

The installed fonts affect wrapping and page breaks. Missing fonts use available fallbacks. Check a PDF before sharing when the source contains complex layouts, floating objects, embedded Office content, or specialized typography; this editor is not a guarantee of identical Microsoft Word layout.

Arabic and mixed-direction paragraphs use native bidirectional layout. Pointer selection, visual arrow-key movement, selection collapse, editing and Undo share the same caret positions used by the renderer. These behaviors and multilingual PDF text are covered by regression tests. Complex typography and pagination still depend on the source document and available fonts.

## Pictures, equations, and content controls

**Insert → Picture properties** opens the current pictures with a preview. Choose the picture, set width, height and rotation, and enter crop percentages for its left, top, right and bottom edges. Apply updates the chosen picture; Undo restores its earlier state.

**Insert → Equation** inserts a new equation or edits a chosen existing equation. The native palette builds fractions, roots, scripts, operators, brackets and structured expressions with a live preview. Apply stores real Word math; it does not paste a screenshot of the formula.

**Insert → Content controls** provides supported text, checkbox, date and list controls with their labels/tags and values. Select the target control before changing its properties. Locked or unsupported controls report their restrictions. **Table → Shading and borders** applies a fill and border color/width to selected cells, with separate Clear shading and Remove borders choices. **Layout → Formatting marks** toggles invisible paragraph/spacing marks in the editor without printing them.

## Mail merge

Open **Mailings → Choose recipients** and select CSV, TSV or XLSX. Choose the worksheet for XLSX or the delimiter when prompted. Use **Review recipients** to inspect and edit the loaded recipient values. These working values remain separate from the source list.

Choose a column and **Insert merge field** at the caret, then **Preview records** to move through recipients in a separate native preview. The template remains editable and unchanged by preview. Set the first and last record to include, then choose **Merge to one DOCX** or **One DOCX per record**; the latter writes a ZIP containing the individual DOCX files. Output uses a new destination. Headers, footers, styles and pictures are copied with independent relationships so one recipient's document cannot share mutable IDs with another.

Lists are bounded to 16 MB and 10,000 records. Ordinary MERGEFIELD fields and supported formatting are available. Advanced conditional/NEXT rules are reported as unsupported. Recipient import, preview and export also have reviewed native agent/CLI/MCP operations.

## Find, replace, and review

In **Review**, enter Find and optional Replace with text, then select Find next, Replace, or Replace all. Track changes toggles tracked editing. Accept change/Reject change act on the selected change; Accept all/Reject all resolve the document's changes. Signed or protected documents may open read-only. Nawa does not run embedded VBA macros. Macro-enabled packages require a compatible destination when macro data is present; changing a filename extension is not a safe conversion.

**Review → Comments** lists comments and replies. Select text to add a comment, choose a thread to reply, edit its text, resolve/reopen it or delete it. The operations participate in native Undo and survive save/reopen. Existing tables of contents, figures, field instructions, structured controls and tracked paragraphs are retained by the supported Word bridge; accepting/rejecting changes updates the current model.

## Ask about a selection

Select text and choose **Ask about selection** beside File chat. Expand the captured-selection summary to inspect what will be sent. Selection mode sends that captured content and your current question, with document-wide context, prior conversation and tools excluded. A PDF selection can instead provide text or a bounded image region to a vision-capable model.

For Word, **Replace selection with this response** applies the chosen answer to the captured range through the native editor and its Undo history. If you edit the document or the session revision changes, capture the selection again before sending or replacing. This prevents a response from silently replacing a different passage. Ordinary File chat remains available for reviewed whole-document work.

## Save, recovery, and File chat

Save writes the current document. Save as selects a new destination. If the disk file changed outside Nawa, the save stops and retains your edits. Choose another destination or reconcile the external version. Closing changed work offers Save, Discard, or Cancel.

Recovery snapshots retain unsaved native editor content. After an interrupted session, review available copies from the recovery prompt or **See more → Recover unsaved documents**. Restore opens a copy for review; changed or missing originals require Save as. Recovery is separate from saving your document.

**File chat** captures the current in-memory version for the agent. Review proposed document operations, inspect the result in the editor, and save when satisfied. See [Files](file-ops), [Tabs and windows](tabs-and-windows), and [Fonts](fonts).

## Import Hangul documents

Open an HWP 5.x (`.hwp`) or HWPX (`.hwpx`) file from **Files** or **File → Open**. Nawa's managed C# importer opens an editable Word copy. Use **Save as** to create a new `.docx` file; the Hangul source is never overwritten. CLI/MCP extraction, indexed knowledge and supported Office attachments use the same native import content.

The import reconstructs Unicode text, character and paragraph formatting, font references, page sizes and margins, merged and nested tables, cell formatting, supported embedded pictures, and supported header/footer/page-number content. Read the conversion warnings shown with the imported document and compare pages when layout matters. Missing original fonts can change line breaks and pagination.

Some Hangul structures have a different result in Word: automatic numbering becomes editable static text, text-box content moves into document flow, and unsupported equations, decorative shapes, OLE behavior, footnotes/endnotes and field behavior are reported. Multiple columns, vertical text, extra odd/even headers, custom tab stops and some picture/table effects need review. Nawa does not save HWP/HWPX output. HWP 3.x, password/DRM/distribution-only files, protected personal-information files and signed sources are explicitly rejected; external linked resources and scripts are never executed or fetched.

Hancom acknowledgement:

> 본 제품은 한글과컴퓨터의 글 문서 파일(.hwp) 공개 문서를 참고하여 개발하였습니다.
