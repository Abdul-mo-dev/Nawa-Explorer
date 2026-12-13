# Knowledge indexing, source verification and analytics

Knowledge turns supported workspace files into searchable passages while preserving their source identity. Data analytics, described below, stores explicitly reviewed tables for structured queries. Both keep their own records; removing a record does not delete its original file.

## Select sources and index

Register a folder in **Files**, then open **Knowledge** and select it. The inventory lists supported files and their current status. Filter it, refresh it, and use **Previous/Next** to move between pages. Choose **Index workspace** from the Index menu for a complete scan, **Choose files** for individual sources, or select inventory checkboxes and **Index selected**. Selecting files here does not attach them to chat.

Selected-file indexing refreshes only those files and keeps other records. A completed recursive workspace scan also prunes deleted files from that workspace's local index. **Stop** cancels the active job; completed files remain available. Progress reports processed files, the current source and errors. Inspect warnings before assuming the whole folder was indexed.

Supported native extraction covers text, Word, spreadsheets, slides, PDF, images and email formats supported by the document engines. Package variants and native import adapters retain their actual format warnings. Optional legacy conversion must be configured where needed; encrypted, corrupt or inaccessible sources can fail. Selecting a folder does not bypass format or size limits.

## Native retrieval and OCR

In **Settings → Knowledge**, select Native, then keyword-only retrieval or an enabled embedding profile. Configure chunk size, smaller overlap, result count and OCR language, then save. Choose an embedding model appropriate for your document languages. Change its revision when the same model identifier begins producing incompatible embeddings. Reindex after model, revision, chunk or OCR-language changes.

Image and PDF OCR uses the Windows system API when the signed MSIX installation, PC approval and installed Windows OCR language are available. The default is `auto`, using the Windows user language preferences; alternatively choose one installed language tag such as `en-US`, `ja` or `ar-SA`. The actual supported tags appear in the PDF/image language picker. Older `eng`, `jpn` and `ara` settings map to the corresponding language, but combined model codes are rejected. Extraction considers scanned and mixed text-and-image PDF pages, keeps embedded text once, and filters recognized text overlapping that native text. At most 100 PDF pages undergo OCR per document. Page, attachment, provider, language and recognition mode are retained where applicable; Windows supplies no confidence score. Partial coverage and missing prerequisites are reported. Review important names and numbers against the original. See [PDF and images](pdf).

Extraction retains available page numbers, worksheet names and row numbers, slide numbers and speaker notes, Word paragraph/section locators, and email attachment locators. Word paragraph locations are not guessed page numbers. Keyword and semantic retrieval operate on these bounded passages, not the original visual layout. Large or partly decoded sources report partial coverage.

## Search, open and verify

Enter a query and select **Search**. Use the selection-only option to limit it to checked files. Results show passages, source paths, available citations, warnings and fingerprints. **Open file** opens the source; **Verify** checks whether the file still matches the source snapshot used for that hit. Ask the agent for more passages when an answer requires wider coverage.

Source status distinguishes ready, changed, missing, unavailable, failed and unindexed files. Nawa compares current hashes and physical paths before using indexed evidence. A detached workspace, redirected source or changed file is excluded from current retrieval until it is correctly registered and refreshed. A verified passage only proves its source version; it does not prove a conclusion is correct or that every page was extracted.

Workspace chat searches its selected registered workspace. Its attached files and current open-document snapshots remain separate sources. Indexing reads disk files, so save a document before asking the index to reflect its latest edits.

Search can include adjacent passages from the same page, worksheet, slide or section for context. Expand the existing evidence details to read them; they keep their own citation IDs and do not duplicate primary result cards. If the configured embedding service is unavailable, keyword retrieval can still use current source-verified text and reports the fallback explicitly.

## MyAgent backend

Choose MyAgent in Knowledge settings when using a compatible service. Save its URL, protected API key, timeout and explicit remote-access choice, then **Test**. Remote access requires HTTPS; local loopback HTTP is supported. The service must advertise roots that cover the same selected files. Nawa sends relative selections inside those roots rather than an unrestricted server-wide request.

Indexing tracks the service job and supports cancellation. A file becomes ready only after the service reports its embedded document version and Nawa verifies the local source hash. Searches pin the selected document IDs, content hashes and index revisions, then recheck returned provenance. No selected sources means no unrestricted fallback search.

The agent can discover the service's document-tool catalog. Content tools require explicit selected files, verified source versions and individual approval. Server-only catalog discovery returns tool metadata, not permission to read arbitrary server documents. Source content is processed by the configured service; configure a server appropriate for those files.

## Maintain records

Use **Index selected** after editing individual files, or reindex the workspace after broad changes. **Remove selected** and the index-removal action remove local index records or MyAgent mappings after review. They do not delete your files or the service's source data. Separate overlapping workspaces retain their own scope.

Native document decoding accepts files up to 64 MiB; plain-text indexing has its own smaller byte/text bounds. Inventory, selected-file requests and retrieval batches are bounded; use pagination and narrower selections for large collections. Reported limits and partial warnings are part of the result, not successful full-corpus indexing.

## Data analytics

Open **Data analytics** from the main navigation. Its left catalog lists reviewed datasets; the current dataset opens in **Data**, **Query**, **Statistics**, **SQL** and **Import** tabs. This catalog is separate from the Knowledge index.

### Import and review a dataset

Choose **Import** and select CSV, TSV, XLSX, XLSM, JSON, JSONL or NDJSON. For spreadsheets and delimited files, set the applicable worksheet, delimiter, header row and first data row. XLSM reads stored values without executing macros. JSON accepts an object or an array of objects; JSONL/NDJSON accepts one object per nonempty line. Object property names become columns. Nested objects and arrays remain JSON text with a warning; they are not silently flattened. JSON uses a fixed synthetic header and one-based record locations. Use **Preview** to inspect sample rows. Preview does not add the source to the catalog.

Review each column's name, type, unit, inclusion and key status. Types include text, integer, decimal, real, Boolean, date and date/time. Describe the **grain**: what one row represents, such as one invoice line or one daily measurement. Select the culture used to parse numbers and dates, then choose whether invalid values reject the import or become null. Mark the review complete and choose **Commit import**. Changing source options or column definitions clears the review so stale assumptions are not committed.

Keys must match the source's real uniqueness. Nawa does not silently remove duplicate rows or aggregate imports. Imports accept up to 32 MiB, 100,000 rows, 128 columns and two million cells. If the source changes after preview or a reviewed dataset is replaced elsewhere, repeat preview/review before committing. The catalog fingerprints sources and tracks dataset generations.

### Inspect, combine and query

The **Data** tab shows a paginated, read-only table. Use Previous/Next and the row limit. Choose **Reimport** after changing the source and review the new definition. Removing a catalog item leaves the original source file intact.

In **Query**, include the columns you need, add typed filters, choose grouping columns and add named metrics. Metrics include count, distinct count, sum, average, minimum, maximum, median, sample variance and sample standard deviation. Set sorting and the result limit, then run the query. A result limit controls displayed rows; it does not turn a partial result into a complete export.

Under **Combine datasets**, select compatible reviewed datasets for a union, or add a left/inner lookup join. Union schemas, types, units and grain must agree; keys are checked for overlap. A lookup's right key must be unique and match the left key's type. These checks avoid accidental multiplication or misinterpretation of rows.

### Statistics, SQL and exports

**Statistics** computes per-column counts, missing values and supported numeric summaries, including histograms. The displayed summaries use the selected dataset relationship and current filters. Missing or nonnumeric values are not invented as zero. Correlation is available to supported agent operations; there is no separate correlation control on this page.

**SQL** accepts a read-only SELECT query over reviewed datasets. Statements that mutate the database, attach files or run extensions are refused. Interactive SQL is limited to 2,000 rows and a five-second execution budget. Use the table names shown in the SQL help; the visual query builder is easier when you do not need SQL.

**Export CSV** writes the selected reviewed dataset. **Export SQLite** writes the selected datasets into a new database. These buttons export catalog data, not an arbitrary on-screen query result. Choose a new output path: existing files are not overwritten. TSV export is also available through supported analytics agent operations. **Stop** cancels the current operation; inspect the status and warnings before relying on a result.
