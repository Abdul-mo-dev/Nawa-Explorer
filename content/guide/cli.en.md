# Native command line and automation

The `nawa` command is a standalone C#/.NET executable using the same document engines, agent and profile services as the native desktop. The UI and command line do not need Node, npm, Rust or a browser runtime. Optional external MCP servers and configured local model executables can have their own requirements. Office imports run through the native C# parsers.

## Start from source or a published package

Use the .NET 10 SDK from the standalone directory. A published package provides `nawa.exe` on Windows or `nawa` on other supported platforms. From source, put arguments after `--`:

```powershell
dotnet run --project src/Nawa.Cli/Nawa.Cli.csproj -- help
dotnet run --project src/Nawa.Desktop/Nawa.Desktop.csproj -- "C:\Work\Report.docx"
```

From the Windows publication folder, run the included CLI directly with `.\cli\nawa.exe help`. You can also add that `cli` folder to PATH. The desktop remains `Nawa.exe`.

Desktop startup arguments open existing files. Commands below assume the published CLI is on PATH. Quote paths with spaces. Use `--json` for a structured status/detail/error result; diagnostics and approval prompts use standard error. Ctrl+C requests cancellation.

## Inspect and create files

```powershell
nawa info "C:\Work\Report.docx" --json
nawa read "C:\Work\Report.docx" --json
nawa extract "C:\Work\Report.pdf" --json
nawa guide sheets --json
nawa check "C:\Work\Report.docx" --json
nawa create --type markdown --out "C:\Work\Summary.md" --content "# Summary"
```

`info` reports format, revision, warnings and capabilities. `read` returns native text, structure and stable IDs. `extract` returns source-aware text blocks, including native OCR when available. `guide` is the current operation catalog; use it before editing. `check` verifies readable native structure and stable bytes, not layout or factual correctness.

`create` accepts `--type`, `--out`, optional `--title`, `--content` or `--from`, and an optional operation batch. Creation never overwrites an existing file. Types include docs, sheets, slides, PDF, Markdown, HTML and text; the file extension must match.

## Apply an operation batch

Write an operation array to a UTF-8 JSON file, for example `edit.json`:

```json
[{"operation":"append_paragraph","args":{"text":"Reviewed conclusion"}}]
```

Preview it, then save a copy:

```powershell
nawa docs apply "C:\Work\Report.docx" --ops edit.json --dry-run --json
nawa docs apply "C:\Work\Report.docx" --ops edit.json --out "C:\Work\Report-reviewed.docx" --json
```

`--ops` accepts a JSON file, inline JSON, or `-` for standard input. The whole batch succeeds in memory before a single disk save. Dry-run leaves disk unchanged. Without `--out`, a successful batch updates the source; `--expected-file-revision` can require the SHA-256 returned by a prior read. Overwriting an existing copy requires `--overwrite`. Format aliases are `docs`, `sheet`, `slides` and `pdf`.

## Export

```powershell
nawa docs export "C:\Work\Report.docx" --out "C:\Work\Report.pdf" --json
nawa slides export "C:\Work\Deck.pptx" --out "C:\Work\Deck.pdf"
nawa sheet export "C:\Work\Sales.xlsx" --out "C:\Work\Sales.csv" --sheet "Sheet1"
```

The destination extension selects PDF, TXT, CSV or TSV; `--format` can make it explicit. Native PDF rendering covers Word, spreadsheets, slides, PDFs and images. Delimited export requires one worksheet ID or name from `read`; add `--formulas` only when formulas are the intended output. Export refuses an existing destination or the source path. Inspect warnings and open the result to review layout.

## Profile, agent and analytics commands

`nawa chat "Your task"` runs the real agent and waits for completion. Optional flags choose `--model`, `--conversation`, `--workspace`, `--skills id,id`, `--reasoning` and `--profile`. It requires a configured chat model. Tool actions request individual terminal approval; redirected input denies approvals. A prior command's permission is not a future approval.

Without `--profile`, profile commands use `NAWA_DATA_DIR` when set, otherwise the same local-application-data `NawaStandalone` folder as the desktop (`%LOCALAPPDATA%\NawaStandalone` on Windows). File-only commands do not open or lock a profile. Profile commands lock the selected profile exclusively. Close the desktop before using the same profile. Linux/macOS encrypted profiles require `NAWA_VAULT_PASSWORD` or a hidden interactive password prompt; do not put a password in command arguments. Windows Release profile commands retain PC approval.

Unsaved document edits made by a profile command are checkpointed at normal process exit for desktop recovery. This does not save or overwrite the original; request an explicit save when a finished file is required.

`nawa analytics` exposes catalog, dataset, query, statistics, SQL, previewImport, import, export and remove. Use `--args request.json` for the relevant request. First preview the source and review its returned hash, sample, column IDs/types, culture and row grain. A separate `analytics import` command uses this structure:

```json
{
  "source":{"path":"C:\\Work\\sales.csv","headerRow":1},
  "review":{
    "sourceHash":"COPY_THE_REVIEWED_SOURCE_HASH",
    "reviewed":true,
    "grain":"One sale per row",
    "columns":[{"id":"c1","name":"Sale ID","type":"text"}],
    "invalidValues":"reject"
  }
}
```

Import rechecks the exact source before committing that explicit schema. Preview IDs are temporary within one process; do not reuse a preview ID from a previous terminal invocation. The native MCP session supports preview/commit while it remains running. See [Data analytics](knowledge-analytics).

`nawa api method --args request.json` is trusted local-user access to the application's registered APIs. It is not exposed as an unrestricted MCP tool. Use `nawa chat` instead of `api chat.send` to wait for completion and handle approvals. The CLI does not control unsaved tabs in an already-running desktop.

## MCP server

```powershell
nawa mcp --root "C:\Work"
nawa mcp --root "C:\Work" --allow-write
```

This is a stdio server, with document tools and operation-guide resources. Read-only is the default; `--allow-write` is a process-startup grant limited to the pinned roots. Add `--profile` for source-scoped analytics tools. Clients cannot expand the roots or enable writes through a tool argument. See [MCP](mcp) for configuration, cancellation and scope.

## Mail merge automation

Use a Word template with actual **MERGEFIELD** fields. Import recipients from CSV, TSV, or XLSX, inspect their column names and values, then preview one record before exporting. Preview returns a DOCX as base64 and the exact source hash without writing a destination or changing the template.

```powershell
nawa mailmerge import "C:\Work\people.xlsx" --sheet "Recipients" --json
nawa mailmerge preview "C:\Work\Letter.docx" --record recipient.json --json
nawa mailmerge export "C:\Work\Letter.docx" --records recipients.json --out "C:\Work\Letters.docx" --expected-file-revision REVIEWED_SHA256 --json
nawa mailmerge export "C:\Work\Letter.docx" --records recipients.json --out "C:\Work\Letters.zip" --mode archive --expected-file-revision REVIEWED_SHA256 --json
```

`recipient.json` contains one object such as `{"Name":"Amina"}`; `recipients.json` contains an array of these objects. Use the source hash returned by preview or read for `--expected-file-revision`; a changed template stops export. Combined mode creates one DOCX, while archive mode creates a ZIP containing separate DOCX files. Exports accept at most 1,000 records and require a new destination name. They never send mail or overwrite the template. Optional `--delimiter` selects one delimiter character during import.

The native MCP server exposes the same fixed `mailmerge_import`, `mailmerge_preview`, and `mailmerge_export` tools. Import/preview are read-only; export additionally needs the process’s `--allow-write` grant, an output inside its granted roots, and the reviewed hash. In chat, the agent’s export tool requests individual approval and registers the output for explicit verification.

## Trace spreadsheet formulas

Use `read` to obtain a worksheet ID, then inspect direct inputs or formulas that reference a cell:

```powershell
nawa sheet trace "C:\Work\Sales.xlsx" --sheet "1" --cell "D6" --direction precedents --json
nawa sheet trace "C:\Work\Sales.xlsx" --sheet "1" --cell "B2" --direction dependents --json
```

Trace is read-only. It returns referenced cells and ranges, the source revision, and warnings for dynamic or unsupported references. It does not silently treat an unresolved reference as a complete dependency graph. In the native MCP server, `sheet_trace` uses the same granted roots; pass `expectedFileRevision` to bind the result to the reviewed bytes. The agent's `trace_spreadsheet_formula` tool likewise requires the document revision. The desktop exposes the same operation beside the formula controls.
