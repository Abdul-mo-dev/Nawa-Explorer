# Spreadsheets

Nawa's spreadsheet editor is a native C# grid with formula calculation, formatting, data tools, charts and pivot tables. Its Office-style ribbon groups commands under **Home**, **Insert**, **Page Layout**, **Formulas**, **Data** and **View**. Home contains clipboard, formatting and cell tools; View contains worksheet management, zoom and freezing. The formula bar and cell address stay above the grid; worksheet tabs stay below it. Compact labeled groups open as dropdowns when space is limited, and the single tab row scrolls horizontally. Use the ribbon arrow or **Ctrl+F1** to collapse or expand the command band. The active tab is retained while the grid updates.

The compact quick-access bar provides **Save**, **Undo**, **Redo** and **Print** around the document title. Open **File** at the start of the ribbon for **Save as**, opening/creating documents, print, conversion/export, format support and closing the tab. Convert and File chat also have direct controls when space permits; Print and Convert remain available in File at narrow widths.

## Open, create and save

Open a workbook from **Files**, or use **New document → Spreadsheet** to create one. Modern `.xlsx`, `.xltx`, `.xlsm` and `.xltm` packages open directly. Save retains the workbook/template and macro-enabled package type. **Save as** can switch between these modern types and updates the package's internal declaration. A workbook containing VBA or macro-sheet parts must remain `.xlsm` or `.xltm`; Nawa refuses a change that would silently discard them. Macro parts are retained but never executed.

Legacy `.xls`, `.xlt`, `.xlsb`, OpenDocument `.ods`/`.ots` and `.csv`/`.tsv` open as editable modern copies. The source remains unchanged, including during import. The first save asks for a modern workbook destination. Read the conversion notice: binary spreadsheet formulas become their saved calculated values; supported OpenDocument formulas and ordinary local/cross-sheet references are translated, while unsupported formulas use saved values that may be stale. Cell data, basic date/number formats and simple merges are retained where supported. Source charts, images, macros, named ranges and full formatting are not imported.

Changes stay in the open tab until **Save**. **Undo** and **Redo** apply to the current session, including structural edits. If another application changes the file, saving stops and preserves your work for Save as or reconciliation. Closing unsaved work offers Save, Discard or Cancel; a failed or canceled save keeps the tab open.

## Navigate and edit

Click a cell, use the arrow keys, or enter `B12` or `A1:C20` in the address box. Shift extends the selection. Scrollbars and the mouse wheel move through the sheet; Ctrl+wheel changes zoom. F2 or typing starts editing in the formula bar. Enter moves vertically and Tab horizontally; Shift reverses the direction. Escape restores the value from before the edit. **Apply** commits pending cell entries to the session, and Save applies them before writing the file.

Start a formula with `=`, for example `=SUM(B2:B20)`. Ordinary numeric and Boolean entries retain their types. The grid displays calculated, formatted results; while you build a formula, its current draft is also visible in the target cell. The formula bar shows the underlying entry. Backspace/Delete while editing remove characters at the cursor, including Arabic text, rather than clearing the whole cell. The footer reports the selection’s count, sum and average where applicable.

Ctrl+C copies selected displayed values as TSV; Ctrl+V imports tabular clipboard data. Clipboard import treats formula-looking strings as text. Use **Data → Clean and transform → Copy range → All cells** to copy formulas and styles with relative references adjusted, or choose Values only/Format only. Delete clears the selected contents. Merged ranges are edited at their upper-left cell.

## Format and arrange

**Home** has Bold, Italic and common number formats. **Home → Format cells** adds font size/family, text and fill colors, alignment, wrapping, borders, merge/unmerge and conditional formatting. Number formats include decimal, currency, percentage, date and custom Excel format strings. Merge refuses to discard populated cells other than the upper-left cell.

**View → Manage sheets** adds, renames, reorders or deletes worksheets. The same sheet/cell tools are available through **Home → Insert / delete / resize**, including row/column operations at the selection. Row height is in points; column width uses spreadsheet character units. Set a size to zero to hide a row/column, or drag a header boundary to resize it. Restore a positive size to show it again. At least one visible worksheet must remain. Sheet names are unique, 1–31 characters and cannot contain `[]:*?/\`.

Ordinary A1 references, defined names, chart references and supported local table references follow row/column insertion and sheet changes. Shared-formula followers expose their own relative formulas. Structural changes involving unsupported external or three-dimensional references are refused atomically. Fixed-array outputs must be changed as a whole; protected ranges and pivot outputs also reject unsafe writes. Defined names `R` and `C` are reserved, regardless of case.

**View** controls zoom and frozen leading rows/columns. Freezing keeps the selected leading rows and columns visible as you scroll. **Unfreeze** removes the split.

## Data tools and formulas

**Data** sorts selected rectangular rows with an optional header row and a chosen column. Include all related columns so a record stays together. Filtering hides rows that fail one chosen column condition; applying another filter replaces the previous filter. Clearing it restores rows hidden by that native filter while preserving rows you hid manually.

**Clean and transform** finds/replaces text, fills arithmetic series down/across, removes duplicate rows while retaining the first occurrence, and copies ranges. **Named ranges** creates workbook-scoped or current-sheet names used by formulas. Deleting a name can cause dependent formulas to return `#NAME?`.

**Goal Seek** changes one numeric input to make a formula reach a chosen result within input bounds. It commits only a converged solution. Failed convergence leaves the workbook unchanged, and Undo restores a successful input change.

**Data validation** sets literal lists, integer/decimal bounds or text-length bounds. Invalid cell edits are rejected atomically, including a batch containing other valid edits. Native entry preserves unsupported imported rules and refuses changes when it cannot evaluate them safely. List entries cannot contain commas, quotation marks or newlines. Conditional-format preview supports constant numeric comparisons and text containment; other imported rule types are retained without full native preview.

**Recalculate workbook** evaluates supported formulas with the managed ClosedXML engine. It calculates ordinary and shared formulas, supported fixed-array expressions, cross-sheet names and local table structured references while retaining their original formula syntax in the saved file. Fixed arrays have a fixed output rectangle; this is not a claim of complete dynamic-spill or Excel function coverage. What-if data tables, external-data refresh and VBA are not calculated. Unsupported results and dependent calculations are explicitly unavailable rather than fabricated or silently taken from stale caches.

## Formula tracing and pictures

Select a cell, then use **Formulas → Trace precedents** to list its direct source ranges or **Trace dependents** to find formulas that reference it. Click a result to select the corresponding sheet/range. Local defined names, table references, shared followers and fixed-array outputs are resolved. Dynamic `INDIRECT`/`OFFSET`, external or unsupported references are marked incomplete. This is a direct-reference list, not a live dependency-arrow overlay.

**Insert → Pictures → Picture in cell** inserts a PNG/JPEG/GIF into an empty cell using Excel’s native rich-value image metadata. It follows cell size, copies, and safe row/column changes. Typing a new value replaces that cell’s picture. **Picture over cells** creates a normal anchored drawing. In the same menu, choose a drawing’s **Position and crop** to change its cell anchor, pixel offsets, dimensions, rotation, and crop percentages. Cropping keeps the original embedded image bytes. These supported pictures appear in the grid and native PDF output. Linked images are retained but never downloaded. Unsupported formats/effects, grouped pictures and picture-note backgrounds may remain in the source without a complete native preview.

Pictures are limited to 16 MiB and 40 megapixels each; a preview loads at most 1,000 images and 64 megapixels in total. CSV/TSV cannot carry pictures.

## Charts and pivot tables

Use **Insert → Chart** to create column, bar, line, pie, doughnut, area, scatter, bubble, radar, stock, surface or combination charts. Read the source-layout hint in the menu: most charts use categories then numeric series; scatter uses X then Y columns; bubble uses X then Y/size pairs; stock uses category then Open/High/Low/Close. Standard caches follow cell changes. The shared native vector renderer also previews imported chartEx funnel, waterfall, histogram, Pareto, box-and-whisker, treemap and sunburst charts, although the editor does not author chartEx. Source date labels, theme colors, supported rotated axis labels and chart data tables are rendered. Secondary pie splitting and full 3D projection remain limited and generate notices. Open **Charts, pivots and slicers** below the grid to inspect objects.

Use **Insert → Pivot table** with a source range including headers. Enter row-field names, optional column-field names, a value-field name and aggregation, then choose an existing destination sheet and empty start cell. The engine creates standard pivot definitions/caches and a visible summary. After source changes, use **Refresh pivot**. Output cells cannot be overwritten directly, and refresh will not expand across unrelated user data. Delete the pivot to reuse its output area. Imported pivot layouts remain preserved; native refresh is available for pivots created by Nawa.

The UI exposes sum, count, average, minimum and maximum. Supported agent operations also expose multiple value fields and additional numeric aggregates. Chart sources support up to 20 series and 10,000 data rows; pivot output is bounded to 100,000 cells.

## Slicer controls

After creating a native pivot with a row or column field, use **Insert → Slicer**. Choose the pivot, filter field, caption, and the anchor used by its standard Excel control. Expand **Charts, pivots and slicers** to search its members, select one or more values, and **Apply selection**. Multiple slicers on different fields intersect. **Select all / clear filter** prepares all members; click Apply to clear that field’s filter.

Filtering recomputes the visible pivot summary while retaining its complete source cache and standard slicer bindings. **Refresh pivot** incorporates source changes and keeps the cache identity. A selection whose member disappeared is rejected for review instead of silently changing meaning. Deleting a native slicer clears its own filter; delete connected slicers before deleting their pivot or worksheet. Native editable slicers target one Nawa-created pivot’s row/column field. Imported table, OLAP, multi-pivot or other unsupported bindings retain their original state and display a restriction rather than pretending to filter them.

## CSV, TSV, PDF and printing

The **Data → Sort / filter** menu includes **Import CSV / TSV**, which accepts a file or pasted quoted data, delimiter and starting cell. Replacing occupied cells requires the overwrite option. Leading-zero identifiers and formula-like strings remain text. Its **Export CSV/TSV** actions, also available through the common **Convert** menu, export the current worksheet's formatted values; they do not preserve workbook styles, multiple sheets or chart objects. Formula-like text receives an apostrophe to reduce accidental formula interpretation in another spreadsheet application.

**Page Layout → Paper / margins / print area** uses the workbook’s saved print setup by default: print areas, repeated row/column titles, paper, margins, orientation, scale/fit, centering, manual breaks, page order, and text header/footer fields. Turn that option off to preview custom A4, Letter, Legal, Tabloid, A3, A5 or B5 settings, range, scale, repeated leading rows and optional grid/headings/charts. **Apply page layout** changes the current session’s output options; **Save page setup in workbook** writes them into the workbook. Header/footer fields include `&L`, `&C`, `&R`, `&P` (page), `&N` (pages) and `&A` (sheet). Header pictures and some complex drawing effects remain outside native print coverage.

**Page Layout → Export PDF** creates paginated sheets with formatted values and cell styles. Hidden/filtered rows and columns are omitted. Supported charts receive separate pages. Review merged cells crossing page boundaries, unusually large cells, font substitution and complex imported drawings. Unsupported formula results print as `#UNAVAILABLE`; unsupported charts receive a notice instead of a misleading partial drawing. A worksheet PDF range is limited to 250,000 cells and 500 pages.

The shared **Print** command prints a current PDF snapshot, including applied unsaved cell edits. Windows opens its native printer dialog. Linux and macOS use configured CUPS queues with printer, page range, copies and duplex choices. A submitted receipt means the operating system accepted the job; it does not confirm physical output. No Node, npm, Rust or Python runtime is required for these workflows.

## File chat, languages and practical limits

**File chat** shares the current applied document snapshot with the agent. The agent can inspect concrete capabilities, read cells and propose supported edits. Review changes and choose Save when you want them written to disk. A chat response by itself is not proof that a workbook changed.

The editor and guide support English, Japanese and Arabic; change the language in Settings. Cell coordinates retain their standard left-to-right order while text uses the appropriate script direction. Formula names and A1 references follow Excel syntax.

Calculation is bounded to one million stored cells, cell-edit batches to 10,000 cells and most range operations to 100,000 cells. Delimited input is limited to 16 MiB; binary/OpenDocument sources to 64 MiB with additional expansion and used-range limits. Protected or signed packages can limit editing. Open the **Format support** information button for the current file's warnings. See [Tabs and windows](help://tabs-and-windows) and [Data analytics](help://knowledge-analytics).
