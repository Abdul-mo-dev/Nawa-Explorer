# PDF pages, forms, text, OCR and signatures

Open a PDF in **Files**. Nawa displays the actual page beside its operation inspector. The native ribbon contains **Home**, **Edit**, **Pages**, **Comment**, **Forms**, **Protect** and **OCR**. Choose a ribbon action to open the corresponding page, form, text, redaction, OCR or signature tools in the inspector. Home contains the page control, AI-region selection and Stop. Pages contains rotation, blank-page insertion and merge. Stop cancels an active operation.


## Text objects and page navigation

The **View** ribbon controls zoom, Fit width and the page-thumbnail pane. Click a thumbnail to change the current page. File and quick actions share the tab row; Ctrl+F1 collapses the command band and Ctrl+Alt+K selects its compact density.

With **Edit objects** active, double-click a text object or select it and press **F2/Enter** to edit it in place. Enter applies the edit; Escape cancels it. Save includes the current text draft. The operation changes the existing text object and retains its font, color and transform; it does not reflow a paragraph. Unsupported glyphs, multi-line replacements, unsafe font mappings or spacing that cannot be verified after reopening produce an explicit error and retain the draft. Use the separate Add text workflow with a suitable font when necessary.

A PDF can store a visible line as many separate glyph objects. The selected object is the actual edit scope; this tool does not automatically reconstruct or merge a whole sentence.

## Save and review changes

Edits change the open document in memory. **Save** writes them to the original file; **Save as** keeps a separate PDF copy. **Undo** and **Redo** use the current session's retained history. Switching tabs keeps open work available. Closing unsaved work asks whether to save, discard or cancel; a canceled or failed save keeps the document open. External changes or stale revisions stop unsafe overwrites and preserve your draft.

The **Format support** information button lists warnings and limits for the file. Signed PDFs, PDFs containing signature fields and encrypted PDFs are protected from editing. Password entry for encrypted PDFs is not provided. A page that cannot be rendered reports an error.

## Pages and annotations

Choose **Pages → Reorder / extract / remove**, enter the complete page order, such as 3, 1, 2, and choose **Apply order**. Every current page must appear exactly once. **Merge PDFs** selects a PDF and appends its pages. Sources whose encryption or signatures would be lost are refused. **Comment → Page notes** opens the same inspector's annotation controls.

The **Pages to export or remove** field accepts page numbers separated by commas, spaces or semicolons. **Export selected pages…** writes a new PDF in that order. **Remove selected pages** changes the current document; at least one page must remain.

Existing notes appear with **Remove annotation**. Enter a **New page note** and choose **Add note** to create a real PDF note. Notes and highlights remain annotations readable by compatible applications. They do not remove underlying content.

## Forms

Choose **Forms → Fill / create / flatten fields** to list AcroForm fields. Enter values and use **Apply** or **Save**; field edits participate in the normal unsaved-document workflow. Choice fields show accepted options. Required, read-only and length restrictions are validated. **Flatten all form fields** makes the field appearances permanent page content and removes their editable controls.

Expand **Add field to selected area** to create a text field or checkbox. Supply a unique name, type and area, then choose **Add field**. XFA forms are not edited by this engine.

## Text and areas

Choose **Edit → Find / replace / add text**. **Find text on this page** and **Replace with** perform a real content replacement on the selected page. Matching old glyphs are removed and replacement text is fitted into their area. The tool does not reflow complete paragraphs. **Highlight matches**, also reached from **Comment → Highlight text**, adds highlights on that page. Entering a Find query alone does not change the document or mark it as unsaved.

Fill **Add text in an area**, select its area and choose **Add text**. Drag a rectangle on the page, or enter X, Y, Width and Height in unrotated PDF points from the bottom-left corner. Page rotation and crop offsets are handled automatically. Area values are shared between tools. Choose a local TTF/OTF font for additions whose characters are unavailable in the default font, including Japanese or Arabic. The font must contain the required glyphs; inspect shaping, fit and alignment.

## Select, move and resize page objects

Turn on **Edit objects**, then click existing text, a picture, a vector shape or a group on the page. **Shift-click** adds or removes objects from the selection. Drag the selection to move it; drag its lower-right handle to resize it. Hold **Shift** while resizing to preserve its proportions. The selection remains active after an edit, so the arrow keys can move it by one PDF point; **Shift + arrow** moves it by ten points. The **Position and size** section also accepts an exact target rectangle for **Apply to selected objects**.

Right-click a selection to **Copy selected text**, **Bring to front**, **Send to back** or **Delete selected objects**. These actions edit actual page content and retain existing fonts and graphics when moving or scaling. They do not cover an old object with a new rectangle. A form XObject is treated as a whole group; its shared children are not changed independently. Ordinary object deletion does not sanitize hidden information. Use **Redact** when the purpose is removing sensitive content.

Each completed move, resize, deletion or stacking operation participates in **Undo**. Stale selections are rejected if the document changes. Turn off **Edit objects** to return to area selection for the other tools.

## Redaction

**Redact** removes underlying content. **Remove text everywhere** matches text across the document. **Remove selected area** removes content within the current page rectangle. Review the text or area and tick the confirmation checkbox first. Changing the selection clears that confirmation.

Redaction rewrites the PDF and also removes hidden metadata, embedded attachments and active content. It can affect content overlapping the selection. Inspect affected pages, save a reviewed copy and reopen it before sharing. A note, highlight or white rectangle is not redaction. Undo can restore the prior state while it remains in session history.

## Windows OCR for scanned and mixed pages

OCR uses the Windows system recognition API. Install and launch the signed Nawa MSIX package on Windows 10 version 2004 or later, and complete the normal PC approval flow. The portable application lacks the package identity this Windows API requires. Linux and macOS still read embedded document text, but no OCR provider is configured there.

In **OCR**, choose **Automatic — Windows preferences** or a language actually listed as installed. English, Japanese and Arabic are available only when the installed Windows recognizers support them. To add a supported OCR language, open Windows **Settings → Time & language → Language & region**, install its **Optical character recognition** capability, then choose **Refresh languages** in Nawa. Nawa does not bundle language models, combine multiple recognizers in one request or silently substitute a missing selected language.

**Recognize this page** runs locally and displays the recognized text and actual recognition language. Windows does not provide a confidence score, so none is invented. Compare words and numbers with the page, tick **I reviewed the recognized words**, and choose **Add searchable text layer**. The layer contains invisible selectable words at their recognized positions while preserving the visible page. Adding it requires the same page and revision that were reviewed. Rotated pages are supported. Bundled fonts cover English, Japanese and Arabic searchable text; another script can use an explicitly selected compatible font. **Stop** cancels active recognition.

Mixed pages retain their embedded text once. Nawa detects raster image regions, recognizes the page, and omits OCR words already covered by native text at the same location or outside those raster regions. A repeated word in a different image location is retained. File extraction and Knowledge indexing keep page numbers, actual OCR language/provider and partial-extraction warnings. Automatic extraction attempts OCR on up to 100 scanned or mixed pages per document. If OCR is unavailable, existing embedded text remains readable and uncovered image content is reported.

Recognition accepts images up to 40 million pixels, 12,000 pixels per side and 64 MiB of encoded data. Large images are recognized in overlapping tiles where needed; review reading order across tile boundaries. Each recognition request has a 45-second deadline. Use smaller images or fewer pages when a budget is reached.

## Read text in a standalone image

Open a supported raster image from **Files**. Use **Fit**, **100%**, the zoom slider or **Ctrl/Command + mouse wheel** to inspect it; the middle mouse button pans. Expand **Text recognition**, choose an installed language and run **Recognize text**. Review the result, then use **Copy text**. **Cancel** stops recognition. The image itself stays unchanged. The same Windows package, approval and language requirements apply. Extraction and file chat can also read image text when OCR is ready.

## Convert a PDF into an editable Office file

Choose **Convert** in the document toolbar, then select **Word document (.docx)**, **Excel workbook (.xlsx)** or **PowerPoint slides (.pptx)**. For scanned content, enable **Recognize scanned text with Windows OCR** and select an installed language. Choose **Choose output file…** and a new destination. The source PDF and other open documents are protected from overwrite.

Word output reconstructs editable paragraphs, inferred tables and pictures. Workbook output creates a worksheet for each PDF page, converting detected tables into cells and retaining other text in reading order; it does not recover original spreadsheet formulas. Presentation output creates a slide for each page with editable text, tables, vector paths and pictures. Converting a PDF reconstructs its content; it cannot recover the original Office source or preserve every font, clipping effect, reading order or page break. Review the output and conversion warnings. A PDF signature is not transferred to the new Office file.

Conversion accepts up to 500 pages and applies image and output-size budgets. OCR is optional; without it, a scanned page's pictures can be retained while its image text remains uneditable. Conversion and document automation run through the native C# engines.

## Digital signing

In **Sign**, choose **Sign and export…**, select a PKCS#12 .pfx or .p12 certificate, and enter its password and optional reason. The native dialog signs a captured document snapshot and asks where to save it. This export leaves the open original unchanged. Apply pending editor changes before preparing the snapshot.

This creates a cryptographic PDF signature. Certificate and password inputs stay local and are not included in agent operation arguments. Signature details report integrity where it can be checked. Nawa does not validate certificate trust, revocation or the signer's real-world identity; recipients should verify these in their trusted PDF application. A signed export reopens read-only in Nawa.

## File chat and limits

**File chat** provides the current document snapshot to the agent, which can inspect available operations and request approved edits. Certificate entry remains in the native signing dialog. A chat answer alone is not an edit; review the document and save when ready.

To discuss a specific area, choose **Select region for AI** and drag a rectangle. Then use **Ask about selection**. Only text intersecting that region is prepared; a sparse or scanned region includes a cropped PNG rather than the full page. Review the selection in chat before sending it to a model. Editing the document or selecting another page invalidates the old region. Object-editing mode and AI-region mode are separate selections.

Automation can query current object IDs with `documents.pdfObjects` or the CLI command `nawa pdf objects <file> --page 1`. The native MCP server exposes the same read-only `pdf_objects` tool. Object mutations require the current revision and IDs bound to the exact PDF bytes. See [CLI](help://cli) and [MCP](help://mcp) for root permissions and reviewed writes.

Files and results are limited to 64 MB; merge, page-count, image and OCR budgets also apply. Unsupported structures are reported explicitly. The interface and guide support English, Japanese and Arabic through **Settings**. See [Files](help://file-ops), [AI models](help://ai-models) and [Tabs and windows](help://tabs-and-windows).
