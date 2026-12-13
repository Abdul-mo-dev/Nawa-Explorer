# Copilot, MXC and workspace update

This is the implementation and validation entry point for the changes requested on **13 December 2026**. The current editor branch is `feat/nawa-agent-editor-parity`, building on the Copilot/MXC implementation and Office refinement at `6d5afbd0a85362b3a9f5875cd7541287be4f3505`. The original Explorer baseline was `8db95f798fa49563d2ae2d7554cdfadca6a1b214`. The reference application was inspected at nawa-agent commit `919ae7dc12d851d37a7b29376c0522bc9488456b`.

The application remains a native Avalonia/.NET desktop application. Conversations now use the official Copilot SDK. The shell, document editors, local-model manager, resource broker, approvals and persistent application state remain owned by Nawa. The subsequent editor work replaces the earlier cosmetic ribbon approximation with native editing interactions, selection-aware chat and the reference ribbon behavior described below.

## Requested behavior

| Request | Implementation |
| --- | --- |
| Replace Pi with GitHub Copilot SDK | `Microsoft.Copilot.SDK` 2.0.12 supplies the actual session, streaming, continuation and compaction runtime. Its pinned Copilot runtime is 1.0.125. No Pi package or worker is required or launched. |
| Microsoft MXC support | Real `Microsoft.Mxc.Sdk` 1.2.0 containment for agent commands and stdio MCP children, with a host broker for native file/network tools. Settings includes enable/disable, network policy, path grants/denials, command deadline, output budget and diagnostics. |
| Editor and conversion workflows | Native editor ribbons and guarded conversions work on the current document snapshot. Source Markdown/HTML can produce editable DOCX; Markdown can produce HTML; Word can produce Markdown/HTML. Existing PDF/Office conversions remain available with fidelity warnings. |
| Settings in the main panel | The Settings view is hosted in the main content area. Section and model-manager drafts survive navigation until explicitly saved or discarded. |
| Sidebar workspace/file chat | General agent chat occupies the main panel. An opened directory or editor has a resizable chat sidebar with its own conversation and composer draft. |
| Corresponding chat behavior and appearance | Shared chat presentation includes streamed responses, progress/tool details, approvals, evidence, artifacts, Markdown/diagrams/math, static HTML/CSS previews, attachments and model selection. Current directory, explicit file selections and editor snapshots are captured per task. |
| Editor ribbons | Word, Sheets, Slides, PDF, Markdown and HTML have organized native ribbons for their supported document capabilities; commands perform actual editor/session operations. See [Document capabilities](DOCUMENT-CAPABILITIES.md) for format and preservation boundaries. |
| Directory source columns and checkboxes | Indexing and analysis readiness appear separately alongside name, modified date, type and size. Chat-source checkboxes are independent of ordinary file-row selection. Clicking a supported file opens its editor and file conversation. |
| Model and binary management | Settings → AI models contains Local models and Remote APIs. Local models provides profile management, Hugging Face GGUF selection/download, official llama.cpp binary selection/download, process controls, status/logs and defaults. The recommended model is the requested Nemotron IQ3 XXS file. |
| Compact full-height history | History occupies the available panel height. Rows show title plus folder, extension or agent icon. Metadata is available in a tooltip and the three-dot menu's More details action. |
| Collapsible main sidebar | A collapse control switches between the expanded navigation pane and a narrow icon rail. |

## Nawa-agent editor experience

The six editors use Nawa-agent's reference ribbon behavior while retaining Explorer's native C# document engines. **File**, Save, Undo, Redo and Print share one 32-pixel tab row; conversion and file-chat actions sit at the trailing edge. Full commands occupy 80 pixels, compact commands 38 pixels, and collapsed mode retains the header only. **Ctrl+F1** toggles collapse and **Ctrl+Alt+K** toggles compact density. Clicking the selected tab collapses it; selecting a tab expands it. Density is remembered per editor. Tab and command rows scroll horizontally at narrow widths. Pop-up commands retain keyboard shortcuts. There is no second quick-access strip, group-caption row or replacement group-menu system.

The reference editor icon geometry is retained as 128 attributed SVG assets and rendered with native Avalonia shapes. File-list icons remain a separate Windows-shell integration. This does not embed the Electron application or require its Rust/JavaScript Office engines.

| Editor | Native interaction now implemented |
| --- | --- |
| Word | Selection-aware font and point-size fields, style/color/list/table galleries, rich HTML clipboard and paste choices, Format Painter, contextual table/picture/shape/header-footer tabs, editable header/footer and shape text on the page, section-aware paper sizes/margins/breaks, and shared native undo/save. |
| Sheets | In-cell text entry with IME/caret and formula-bar synchronization, F2/Enter/Escape, row/column/range selection, resizing, validation dropdowns, native/HTML/plain clipboard, Paste Special, supported Cut moves and fill series/formulas/styles, Format Painter, contextual pictures, and anchored chart/slicer selection, drag, resize and filtering. |
| Slides | Native on-canvas rich text with real character formatting and draft history, editable table cells and table operations, rendered slide thumbnails, slide/object multiselection, native object clipboard, group/ungroup, pointer move/resize/rotation and contextual formatting. |
| Markdown | Default formatted block editor; direct prose editing with normal Undo/Redo/Save; F2/source editing for complex blocks; exact surrounding source preservation; real insert dialogs, outline, native preview/export and graph/backlinks. |
| HTML | Exact source plus original-element selection in preview, native inner-HTML/CSS inspector with Undo/Redo, element-only chat, AI theme requests and a presentation window. The earlier optional whole-body simple formatter keeps its explicit Apply/Discard restriction. |
| PDF | Page thumbnails and zoom/Fit width, actual object selection/manipulation, F2/Enter/double-click editing of one existing text object, native draft/undo/save and selection chat. Existing forms, redaction, page tools, OCR, signatures and conversions remain available. |

AI ribbon commands prepare a request in the shared file-chat sidebar. They use the current source/range/block/object, including an unsaved draft, rather than a stale saved text cache. Captured scopes are labeled accurately: a rich Markdown block and a selected slide object are not described as exact character selections. Slide table cells retain row/column scope; spreadsheet drawings capture the selected chart/slicer/image, not the previous cell range. Source and Word reviewed replacements reject changed selection/revision/draft identities. Opening full File chat after a selection-only conversation starts a separate whole-file conversation and preserves the earlier draft.

**File → Auto save** uses the normal atomic save/fingerprint path after the configured idle interval. It saves existing editable files, does not choose a destination for a new/imported file, and leaves separately reviewable staged content for explicit application. A failure preserves the document and suspends further automatic attempts until the setting is toggled again.

These are native implementations of the interaction contracts, not a claim that Explorer is binary-identical to Electron/Univer or Microsoft Office. The formula and renderer limits in [Document capabilities](DOCUMENT-CAPABILITIES.md) still apply. PDF text-object editing retains the original font mapping and rejects text that cannot safely round-trip; it does not reflow paragraphs. HTML uses the OS web component and does not expose a privileged Nawa bridge. Windows clipboard formats, display scaling, WebView2, installed printing and IME input still need target-machine acceptance.

File lists retain dense Explorer-style rows and 14-pixel selection artwork within a 24-pixel pointer target. Source selection is independent of opening a file. Indexed files use the same library glyph as Knowledge. Windows icons come from the current machine's registered file associations with a bounded cache; other platforms use bundled native artwork.

The earlier Word viewport correction is retained: resizing/reflow repaints without advancing document edit history. Exact retained source and icon provenance is recorded in the license manifest.

## Copilot execution and conversation ownership

The NuGet package currently published by the official SDK project is named `Microsoft.Copilot.SDK`; the implementation uses that package directly. It is not an OpenAI-compatible HTTP loop renamed to look like Copilot.

The SDK owns the live agent session and context compaction. Nawa owns the visible SQLite conversation, composer drafts, selected files, approvals and operation receipts. A resumed conversation reuses its SDK session. Importing a conversation from the previous runtime uses a bounded transcript snapshot while retaining its full visible history. Directory sessions are keyed by their actual canonical directory and registered workspace identity, so two opened subfolders do not silently share one chat. An unregistered local directory can be chatted with; indexing still requires workspace registration.

Only Nawa's explicitly registered tools are exposed to the model. SDK built-in shell/file tools, ambient extensions, discovered plugins and automatic scheduling are disabled, so model requests cannot bypass Nawa's approval and resource-policy path. General agent chat still has Nawa's approved command execution, file/document operations, web/network tools, configured MCP tools and selected skills. Enabled protection can further limit these tools.

Model credentials remain in the host. The SDK's official request-handler hook receives a placeholder credential and forwards the model request only to the explicitly configured endpoint, with its real credential applied by the host. The handler binds scheme, host, port and base path and rejects redirects and WebSockets. Supported provider settings are translated explicitly; unsupported combinations produce an error. Existing Gemini profiles require confirmation that the configured endpoint/model supports the SDK's Gemini Interactions protocol. Listing models is not proof of that compatibility.

Approvals are bound to the actual tool and arguments. Operation receipts are persisted separately from model turns. If a completed operation's receipt cannot be saved, the runtime stops; it does not let the model repeat the mutation as a recovery strategy.

Cancellation closes admission to new host-tool callbacks and waits for every accepted callback to finish its receipt handling before publishing completion or disposing the SDK/session resources. A persistence error keeps precedence over a cancellation-only outcome. Application shutdown follows the same cleanup boundary. Controlled real-SDK tests deliberately hold receipt persistence open, exercise save failure and recovery without rerunning the command, and verify shutdown during that pending save.

### Rendering

Chat uses native Markdown, diagrams, mathematical notation, evidence and artifact controls. Closed HTML/CSS reply blocks can also produce a static OS-web-component preview. That chat preview has a bounded allowlist and restrictive content policy: no scripts, remote resources, local file reads, forms, frames or native host bridge. Its source remains inspectable and can be opened as an unsaved document. If the OS preview component is unavailable, the source is shown explicitly. An intentionally interactive HTML document in the source editor has its own visible preview permissions; those do not enable scripts in chat previews.

## MXC protection

Open **Settings → General → Agent protection · Microsoft MXC**. Protection is initially disabled for compatibility with existing installations. Enable it, review grants, save, and use **Save and test isolation** before starting a protected task.

| Control | Effect |
| --- | --- |
| Enable MXC protection | New tasks capture an immutable policy. Enabled tasks require a real native containment preflight; failure blocks execution. |
| Network blocked / allowed | Applies to agent network tools and contained workloads. Allowed includes local-network destinations. The configured model API is a separate trusted host connection. |
| Additional read-only folders | Adds read access to the current workspace/selected-file grants. |
| Writable folders | Allows a filesystem location to be written, subject to the existing tool approval. An approval does not grant additional locations. |
| Denied folders | Overrides broad read/write grants. Nawa's private profile, credentials and SDK session data are denied to agent file tools. |
| Command deadline | A bounded wall-clock limit, from 1 to 600 seconds. |
| Output limit | A UTF-8 byte budget of 4–1024 KiB, applied separately to stdout, stderr and each MCP response. Truncation preserves Unicode scalar boundaries and includes its notice inside the limit. |
| Check availability | Inspects native backend availability and limitations. This is advisory. |
| Save and test isolation | Saves configuration and attempts an actual contained no-network command. A successful launch is not a complete filesystem/network boundary test. |

The native backend is Windows **ProcessContainer**, Linux **Bubblewrap**, or macOS **Seatbelt**. There is no automatic weaker-backend or uncontained retry. Desktop/clipboard isolation is requested on Windows/macOS; the Linux backend does not implement that policy. The selected MXC process API does not expose CPU or memory quotas. The UI and diagnostics report these limits rather than implying quotas exist.

Containment does not encompass the entire desktop application, the Copilot harness process, the administrator-managed model server, or every native document decoder. Nawa's trusted host broker checks native tool resources; child command and stdio MCP workloads additionally run in MXC. Actual target-platform tests are required to establish OS-level boundary behavior.

## Editor and data workflows

Conversions use the current document/session revision, preserve the source, and expose warnings when a format cannot retain all structure or appearance. Unsaved native/source drafts are included only through the editor's guarded snapshot path. Stale revisions and unsupported destructive round-trips are rejected.

Word includes native styles, themes/colors/fonts, page borders, watermark, citation/bibliography/index fields, and a Draw ribbon with pen/highlighter/stroke eraser/clear. Ink is stored inside DOCX as SVG plus a PNG fallback and guarded anchor metadata, with native undo and normal Save. PDF preserves the ink's appearance without the editable Word ink model. Native DOCX round-trip and schema validity are tested; installed Microsoft Word interoperability is a separate check. Slides includes themes, supported shared-master authoring, and actual pen/highlighter strokes saved as DrawingML paths. Stroke width/opacity, erase/clear, undo, and PNG/PDF output are supported. Detailed operations and import/export limitations are maintained in [Document capabilities](DOCUMENT-CAPABILITIES.md), rather than treating every Office feature as interchangeable.

**References → Zotero** uses the real framed local integration protocol for add/edit citation, add/edit bibliography, refresh, document preferences and unlink. It connects only to `127.0.0.1:23116` after an explicit editor action. A staged transaction becomes one undo step only after protocol completion and a valid unchanged editor/session revision; ordinary Save still persists the document. Real field codes, rich RTF results and citation preferences survive DOCX round-trip. Cancellation, navigation, disposal, timeout, disconnect and concurrent edits cannot commit stale staged content. Track changes must be off. Note-based citation styles, note HTML, placeholder conversion, document transfer, nested/cross-cell fields and structurally unsafe field replacements are explicitly refused. A paragraph containing an ink stroke or another floating object is protected from citation-field replacement; remove that paragraph's ink before an affected Zotero rewrite. Controlled TCP-peer tests cover the protocol and document behavior; an installed Zotero desktop integration check remains necessary.

Markdown's **View → Graph / Backlinks** opens a native Links tab. It resolves ordinary Markdown/reference links and wiki links within the closest registered workspace, or the saved file's containing folder. The current editor's unsaved source is included; other documents are read from disk. Incoming/outgoing documents can be opened directly. Ambiguous wiki names remain unresolved. The scan is bounded to 400 Markdown files, 10,000 entries, 16 MiB total text, 1 MiB per file and 8,000 links; it skips dependency/build directories and detected symbolic links/junctions. The drawing displays at most 60 nodes and 160 edges, with complete bounded-scan lists available separately. Refresh after external edits. This is a read-only view and does not rewrite links.

Knowledge indexing and data analytics remain independent. A file can be indexed for retrieval without being reviewed for analysis, and vice versa. Readiness is based on actual records and source versions, not merely a recognized extension. Analytics import now accepts **CSV, TSV, XLSX, XLSM, JSON, JSONL and NDJSON**. XLSM reads stored values without running macros. JSON properties become columns, nested values remain JSON text with warnings, and the preview/review/commit flow retains exact numeric text and source fingerprints.

## Recommended local model

The preset points to:

```text
Repository: unsloth/NVIDIA-Nemotron-3.5-Bolt-E4B-GGUF
File: NVIDIA-Nemotron-3.5-Bolt-E4B-UD-IQ3_XXS.gguf
SHA-256: e678b2bdc79a31a6f954062fedeb43b41e5bab105c3743a4d1a1926f2a9be173
```

1. Open **Settings → AI models → Local models**.
2. In **Model files**, choose the recommended Nemotron file or search Hugging Face for another GGUF. Review the file/revision, then download it. A large model is not downloaded automatically at app startup.
3. In **Binaries**, select an official llama.cpp release and an archive suitable for your OS, architecture and acceleration backend. To use an existing installation, choose **Profiles → llama-server executable → Browse** instead.
4. In **Profiles**, select the model and server paths, review context/GPU/port settings, and save.
5. Start the profile. Nawa checks the executable, GGUF header, port and server health before reporting it as running. Inspect logs if startup fails.
6. Choose **Use as default** when replacing an existing default. The first saved chat or embedding profile becomes default only when that default is empty. Enable automatic start only if desired.

Downloads are cancellable, use temporary files and verify advertised size/digest. GGUF headers are checked. Binary extraction rejects path traversal and unsafe links; allowed internal tar links are materialized from verified archive content. Runtime libraries remain beside the server. Profile edits use revision checks, running profiles cannot be silently reconfigured, and stop/dispose cancels in-progress startup. No external model download or hardware performance claim is part of the automated test result.

## Build and verification

Use .NET 10. The official Copilot SDK downloads and verifies its pinned runtime bundle for the target RID during the build. Keep that bundle and its notices with a published application; shipping only the managed SDK DLL is insufficient. Distribution verification now checks both the Copilot bundle and MXC native assets.

```powershell
dotnet restore Nawa.slnx --locked-mode --disable-parallel -m:1
dotnet build Nawa.slnx --no-restore -c Debug -m:1 /p:UseSharedCompilation=false
dotnet test Nawa.slnx --no-build -c Debug -m:1
dotnet run --project tests/Nawa.Desktop.Smoke --no-build -- TestResults/native
dotnet run --project tools/Nawa.Verify --no-build -- audit .
dotnet run --file tools/GenerateUserGuides.cs -- --check
```

For a self-contained Windows publication, use `./Build.ps1 -Configuration Release -Test -Smoke -Publish -Runtime win-x64` or `win-arm64`. Existing installer signing, PC approval and Windows OCR requirements continue to apply. The archived [baseline validation](VALIDATION.md) records earlier release results and must not be substituted for this branch's verification.

### Verified result for the native Nawa-agent editor experience

The complete .NET 10 `Nawa.slnx` Debug build passed with **0 warnings and 0 errors**. The six automated suites passed **988 tests**, with **3 opt-in MXC operating-system boundary tests skipped** and **0 failures**: Core 187, Documents 605, Presentation 89, CLI 27, Platform 27 and verification tools 53. The existing locked restore was reused; this editor update does not change package versions.

The final full native application run passed **487 integration checks** and produced **50 captures**. The Office editor run passed **477 checks** with **38 captures**. The focused PDF editing run passed **24 checks**; the separate native-popup Word run passed **53 checks**. These runs overlap and are reported separately. They exercise the six editors, actual native editing controls, clipboard and selection behavior, current-draft chat capture, contextual ribbons, chart/slicer interaction, rich slide text and table cells, PDF text replacement, save/reopen, undo/redo, and responsive/localized layouts. The full-application drawing check navigates the worksheet before dragging its slicer with chat open and verifies the real pointer target.

Source audit passed for **27 projects, 41 project references and 589 application/approval source files**, with **0 warnings and 0 errors**. Strict notices cover **108 packages**, including **100 with runtime/native assets**, with **0 unknown licenses**. The user-guide check passed for **78 localized topics, 304 links, 39 code blocks and 3 generated manuals**.

These results come from the Linux native Avalonia/Skia host. Windows shell associations, actual IME composition, Windows clipboard interoperability, display scaling, WebView2, installed printing, Office and Zotero integration still require target-machine acceptance. The three skipped MXC boundary tests are not successful containment tests. This source update does not include a newly published Windows installer.

### Earlier verified result for the Office ribbon refinement

The refinement passed a fresh locked restore and complete `Nawa.slnx` Debug build with **0 warnings and 0 errors**. The six automated suites completed with **921 tests passed, 3 opt-in native MXC boundary tests gated, and 0 failures**. The Documents suite now contains **555 passing tests**, including two regressions proving that Word viewport changes preserve the edit version while real formatting, undo/redo and synchronous edits from a viewport notification retain their normal history. Core, Presentation, CLI, Platform and verification-tool counts remain 176, 84, 26, 27 and 53 passing tests respectively.

The final complete native application run passed **405 integration checks**. The separate complete Office ribbon run passed **325 checks** and produced **36 native captures**. These runs overlap and are reported separately. They exercise six editors at wide, 1366-pixel/sidebar and narrow/sidebar sizes, dark and Japanese layouts, Arabic canvas direction, the real indexed-file library glyph, compact checkboxes, native formatting and undo, retained text selections, clipboard ranges, responsive inspectors, source workflows and PDF pane/object editing. Both definitive default runs finished with no failures.

The additional separate-popup headless diagnostic passed the new compact-ribbon keyboard case on an actual `PopupRoot`; its broader sequence did not complete later Slides pointer actions. That exploratory log is retained separately and is not counted as a passing suite. The complete default runs pass the corresponding clipboard/editing operations. Actual Windows UI acceptance remains a target-machine check.

The fresh source audit passed with **27 projects, 41 project references, 553 application/approval source files, 0 warnings and 0 errors**. Strict notice validation covered **108 NuGet packages**, including **100 with runtime/native assets**, with **0 unknown licenses**; the retained Word controller has separate verified source attribution. The guide check passed for **78 localized topics, 304 links, 39 code blocks and 3 generated manuals**. Portable and Windows dependency locks were refreshed for the controller project without changing the desktop package pins. The two optional remote lock graphs were also refreshed and passed locked restore; the optional remote application was not executed for this interface update.

The refinement was built and exercised in the Linux native/headless host. Windows shell association icons, actual Windows display scaling and installed Office interoperability require target-machine acceptance. This source handoff does not include a newly published Windows installer.

### Verified result for the Copilot/MXC workspace base

The results in this subsection belong to the completed base commit `d9ff8d0e5f84ba5c8fa67393eb371918bf7da4f8`. They establish the previous runtime/workspace update and are not new test totals for the subsequent ribbon refinement.

The final locked restore and complete `Nawa.slnx` Debug build passed. The build reported **0 warnings and 0 errors**. The definitive automated run completed with **919 tests passed, 3 native-boundary tests explicitly gated, and 0 failures**:

| Suite | Passed | Gated | Total |
| --- | ---: | ---: | ---: |
| Core | 176 | 3 | 179 |
| Documents | 553 | 0 | 553 |
| Presentation | 84 | 0 | 84 |
| CLI | 26 | 0 | 26 |
| Platform | 27 | 0 | 27 |
| Verification tools | 53 | 0 | 53 |
| **Total** | **919** | **3** | **922** |

The separate full native UI run passed **351 integration checks**. It exercised the main-panel Settings view, folder/editor sidebars, selected-file sources, history, icon rail, local-model controls, unsaved response documents, native Markdown graph, Word and Slides ink, and PDF object editing with ribbon-state preservation. These checks render and operate real native controls in the headless/Skia host; they do not replace Windows/macOS OS-web-component or installed-application acceptance. Focused development runs are not added again to these totals.

The source audit passed with **26 projects, 38 project references, 510 source files, 0 warnings and 0 errors**. Strict notice generation covered **109 resolved NuGet packages**, including **101 with runtime/native assets**, with **0 unknown licenses**. All **78 localized guide topics, 304 links, 39 code blocks and 3 generated manuals** passed the guide check. Retained source/publisher notices and exact provenance hashes are included.

Locked restores also passed for Desktop, CLI, OCR and the administrator utility on both **win-x64 and win-arm64**. The official SDK verified both Windows Copilot runtime archives; their wrapper and native runtime binary headers were checked for the expected architecture. Those are static dependency/asset checks. This update was not cross-published as a new Windows installer or executed on Windows hardware.

The verification bundle contains final TRX files, build/audit/notice logs, native captures and the actual MXC probe result. It separately retains the cancellation regression that failed before the callback-drain fix and passed afterward; those earlier diagnostics are not final-suite failures. The optional remote-server solution is separate from `Nawa.slnx` and was not rerun for this desktop update.

### Platform acceptance

On the actual Windows installation, validate a path containing spaces, user-profile access, persisted/resumed SDK sessions, junction/reparse paths, and MXC enable/disable across restart. With protection enabled, test denied reads, writes outside an explicit grant, blocked network versus explicitly allowed loopback, cancellation of a child process tree, and readable diagnostics when MXC cannot initialize. Verify signed-install/PC-approval and OCR behavior independently.

The three native boundary tests in `AgentSecurityTests` are explicitly opt-in via `NAWA_RUN_MXC_BOUNDARY_TESTS=1` on a provisioned backend. This Linux host loaded the real MXC library but its contained launch was blocked by `NETLINK_ROUTE` socket permissions. Nawa reported the operation as blocked and did not retry outside MXC. This is evidence of fail-closed behavior on this host, not successful Windows containment validation.

Also verify a real local Nemotron download/start on the target GPU and one installed Zotero citation/bibliography save-and-reopen workflow. Automated tests use controlled model/download/protocol endpoints, and do not establish model quality, GPU memory requirements, or compatibility with every Zotero installation.
