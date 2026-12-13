# Files and workspaces

The main file browser uses a Windows 11 Explorer layout. The navigation pane selects a location, and the center shows that folder's files. A pinned workspace is a registered folder path; pinning or unpinning does not move or delete its contents.

## Browse and search

Use **Home** for pinned folders and recent files, **This PC** for local drives, or the navigation pane for familiar folders and pinned locations. **Pin a folder** registers another directory. Folder tabs retain independent location/history/search/view state, so moving in one tab does not replace another tab's history. The address row offers Back, Forward, Up, Refresh, breadcrumbs, and an editable absolute folder path.

Use the separate search field to find items in the current location. Clear the query to return from the results. File-name browsing/search does not replace the full document-content index in Knowledge. **Index workspace** targets the selected workspace folder, independently of file attachments chosen for chat.

The Details table shows individual source checkboxes, Name, Index status, Analysis readiness, Modified, Type and Size. Index and Analysis reflect actual index/dataset checks; hover for warnings. Name/date/type/size headings sort the rows. Single-click a supported file to open its editor and File chat; double-click a folder to navigate. Ctrl/Shift-click selects for file operations. Checkboxes only choose sources for the next workspace message and do not open files. Large icons also retains source selection. Optional file Details/Preview remains separate from the right chat sidebar.

The small square checkboxes select chat sources, with a larger click target around each square. File selection for rename/copy/move remains separate. The Index column uses the same **library** status glyph as Knowledge and retains warning indicators; hover to read the actual status. On Windows, file-type icons come from the operating system's file associations and load in the background. A paper/type-badge icon appears while loading or when an association is unavailable, and is also used on other platforms.

An item's context menu contains its available actions, including open, open location, favorites, copying its path, and file operations. **Open file location** uses the operating system. Favorites is Nawa's saved collection. Nawa chat attachment selection is separate from the row selected for a file operation. Audio/video files open in an appropriate external application; supported raster images also have a native read-only viewer.

## Create, transfer, rename, and delete

Use **New** in the command bar to create a folder or a supported document. Choose its type and name. A suitable extension is added when needed, and creation refuses an occupied destination. Opening an existing document retains the native format-specific editor and save/recovery behavior.

**Cut**, **Copy**, and **Paste** operate on the selected local item and an open destination folder inside Nawa. Cut records a pending move; it does not remove the source until Paste succeeds. This file clipboard does not interoperate with Windows Explorer's system file clipboard. Existing destination names are not silently overwritten. Read any error before retrying a transfer.

For **Rename**, select the item and enter a name without a directory path. Open affected documents follow their existing close/save handling first; canceling an unsaved-document prompt cancels the file operation. Pinned workspace roots use **Unpin from Quick access** to remove their registration. Filesystem Rename/Delete are disabled for protected roots.

**Delete** asks before moving an ordinary item into Nawa's private trash. **Restore last deleted item** restores the most recent deletion available in the current file-browser session and refuses an occupied original location. This is separate from Windows Recycle Bin and from deleting a conversation. After renaming or removing a browsed folder, the browser follows the renamed path or returns to a surviving parent.

## Supported documents and sources

Nawa opens DOCX, XLSX, PPTX, PDF, Markdown, HTML and supported text/source files in native editors. Word provides paginated editing; Sheets calculates supported formulas and provides data, chart and pivot tools; Slides uses an editable canvas. Each format guide describes its actual tools and import limits. Template, macro-enabled and presentation-show package variants are recognized; macros are not executed.

Markdown has a native preview for tables, code, diagrams, equations and images. HTML offers source/formatted editing and a preview through the operating system web component. Script execution and remote content are separate preview options; use the HTML guide to understand them. Supported raster images open read-only and can be read through local OCR. Audio and video use an external application.

## Import legacy Office and OpenDocument

Open the source file normally in **Files**. Supported imports create an editable modern copy in the document tab and keep the original source unchanged. **Save** opens the Save As workflow for an imported copy. Choose its modern extension: DOCX for Word, XLSX for spreadsheets, or PPTX for slides. The source cannot be overwritten by the imported editor.

ODT/OTT and ODP/OTP are converted locally by the .NET OpenDocument adapter without LibreOffice. ODT import preserves supported headings, paragraphs, inherited character/paragraph formatting, lists, safe hyperlinks, table spans/fills, embedded PNG/JPEG/GIF/BMP pictures and page size. ODP import preserves text boxes and pictures at supported positions, basic formatting and slide size. It rebuilds a flat editable deck; master-page behavior, complex shapes, animations, notes, presentation tables, equations and other unsupported objects produce counted warnings. Check the **Format support** information before saving.

DOC/DOT (Word 97–2003), RTF and PPT/PPS/POT now import through native C# engines. No LibreOffice installation or converter-path setting is needed. Word imports supported text, formatting, lists, nested/merged tables, sections, headers/footers, notes/comments, fields and pictures. Legacy PowerPoint imports supported text, shapes, grouped geometry and pictures; notes, timing, OLE and some effects are reported as not converted. Check the conversion notices and layout before sharing. Word 6/95, encrypted inputs and invalid records are rejected explicitly. The original remains unchanged, and no file is created beside it until you choose Save as.

HWP 5.x and HWPX also import as editable DOCX through the native C# engine. Supported text/styles, nested/merged tables and embedded pictures are reconstructed from the real body records or XML. Numbering may become static text and text boxes may become flow paragraphs; equations, OLE, notes and other unsupported structures produce warnings. HWP 3.x and protected/distribution-only/signed sources are refused. No source overwrite or reverse HWP save is offered. See [Word](help://docs) for the full import boundaries.

Spreadsheet imports include CSV/TSV, XLS/XLSB/XLT and ODS/OTS. The import result reports limitations, including formulas retained only as saved values when the source reader cannot translate them. See [Sheets](help://sheets). Files are limited to 64 MB and archive expansion, text, image, table and page budgets apply. Encrypted or signed import sources are refused where the operation would discard their protection.

## Read EML and MSG messages

Open an EML or MSG file to use the read-only message viewer. The header card shows subject, sender, recipients and date. **Message** shows safe plain text; an HTML body is converted to text without scripts, remote images or tracking requests. **Headers** shows the message's available header fields. Message files do not become a connected mail account; use [Connections](help://connections) for live Gmail, Outlook or Teams access.

**Attachments** lists each filename, type and decoded size. Supported EML attachments, by-value MSG attachments and embedded message attachments have **Save attachment…**, which asks for a local destination and confirmation before replacing an existing file. Export does not launch the attachment, overwrite the original message or ignore a destination change while saving. MSG compressed RTF bodies are decoded as safe text. External attachment references and OLE objects are listed but not downloaded or executed; encrypted bodies are not decrypted. Unsupported content produces a warning. Mail signatures and sender authenticity are not verified.

**File chat** and Knowledge extraction can read message headers/body and bounded EML/MSG attachment text, supported Office documents, PDFs and OCR images. Extracted blocks retain attachment names and page information where applicable. Nested messages follow at most four levels; attachment extraction has size, text and OCR limits and reports partial results. The viewer accepts messages up to 64 MB, shows up to 100 attachments and limits displayed body text to 2 million characters.

## Saving safely

Save writes an open document's current session. Save As chooses a different path and confirms replacement when needed. The app detects external file changes and stale document revisions; reconcile those conflicts instead of forcing an older draft over newer work.

Review imported formatting and content before sharing. Each format guide lists supported operations and remaining limits. See [Tabs and windows](tabs-and-windows), [Word](docs), [Sheets](sheets), [Slides](slides), and [PDF](pdf).
