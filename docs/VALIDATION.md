# Validation records

The current Git-based Copilot/MXC and workspace-parity implementation is documented in [Copilot and workspace update](COPILOT-WORKSPACE-UPDATE.md). Its verification and outstanding platform checks supersede the archived baseline counts below.

## Archived Explorer baseline before the Copilot update

The following report is retained as a historical record of the supplied Explorer baseline. References to ZIP-only provenance, separate Settings windows and native-only agent orchestration describe that earlier snapshot, not the current branch.


Release work date: **2026-12-13**. This report covers Nawa's native Avalonia Explorer redesign and the Office, agent and service functionality retained in the C# application. It supersedes the Office update's test totals and former icon-rail layout description.

The working source was restored from **`Nawa-Native-Office-Source.zip`**, SHA-256 **`e1fdd280bffdf42e6663f728e2659d22a049109f69c29f37a360a69350080693`**. This working directory is **not a Git checkout**. The source ZIP, final source inventory and release checksum manifest identify the inputs and deliverables; no Git commit is presented as the identity of this Explorer release.

The earlier GenOffice review checkpoint, `f444c55a2ca04a8581bf84645a9f95c64d1c65d3` dated 2026-12-11, is carried forward from the supplied Office baseline. **GenOffice was not newly reviewed during this Explorer task.** See [GenOffice review](GENOFFICE-REVIEW.md) for that earlier comparison and [Document capabilities](DOCUMENT-CAPABILITIES.md) for the native engine contract.

## Verified outcome

The complete clean **Release build succeeded with 0 warnings and 0 errors**. The final full native-solution test run passed **798 tests, with 0 failures and 0 skips**. The native Avalonia harness separately passed **284 integration checks**, including Explorer interactions and English/Japanese/Arabic, light/dark and compact layouts, alongside the existing Office editor checks.

The source audit passed with **26 projects, 38 project references and 467 application/approval source files, 0 warnings and 0 errors**. The user-guide check passed for **78 localized topics, 301 links, 42 code blocks and 3 complete manuals**.

Both **Windows x64 and ARM64** were freshly cross-published as self-contained Release applications. All **8 final distribution audits passed**, covering Desktop, CLI, Windows OCR helper and administrator utility on both architectures. Strict notice generation succeeded for all 8 application graphs with no unknown licenses. These are static package and binary checks, not execution on Windows hardware. The optional C# server's earlier **7 passing tests** belong to the supplied baseline; its separate solution was **not rerun for this Explorer release** and is not included in the 798-test total.

## Environment and source independence

| Item | Configuration |
| --- | --- |
| Build/test host | Linux x64 |
| .NET SDK | 10.0.405 |
| Application target | .NET 10; Windows OCR helper targets Windows 10 build 19041 APIs |
| Native UI | Avalonia 12.2.1, C#/XAML controls and locally authored vector icons |
| Graphics | SkiaSharp 3.119.4 |
| PDF raster conversion | PDFtoImage 5.2.1 with PDFium 160.0.8193 |
| Office | Open XML SDK, ClosedXML, retained native ProEdit and C# format/render services |
| Media | LibVLCSharp 3.10.0 and the retained reviewed native media components |
| Windows release targets | win-x64 and win-arm64; self-contained, untrimmed; all 8 final distribution audits passed |
| Included .NET runtime | Microsoft.NETCore.App 10.0.16 |

The source audit checks the restored application tree directly. It rejects old runtime/build manifests, source references outside that tree, required legacy workers and unreviewed process adapters. Desktop/CLI dependency closure excludes the optional server and ASP.NET. The optional OS HTML preview remains a narrowly scoped view.

The main shell is now an Explorer layout: native title tabs, address/search row, command bar, text navigation pane, central file/document area and status bar. Settings remains a separate native window. There is no required Node/npm/Rust/Electron Office engine or LibreOffice conversion process. Native graphics, shaping, SQLite, PDFium and media libraries remain .NET/OS dependencies; a C# application does not imply the absence of native libraries. Windows OCR uses the system API rather than bundled Tesseract engines or language models.

The source-input inventory hashes compiled source, build and resource inputs. Final archives and their checksum manifest establish the release's actual contents. Generated build directories and older application implementations are excluded from the source package.

## Current test results

These counts are from the **final full solution run**, rather than a sum of overlapping focused runs.

| Project | Passed | Principal coverage |
| --- | ---: | --- |
| Nawa.Cli.Tests | 26 | Actual CLI/MCP document commands, read/write/root restrictions, profile locking, exports, formula tracing, mail merge and Hangul extraction |
| Nawa.Core.Tests | 120 | Agent/provider protocols, streaming, tool continuations, approvals/cancellation, context, MCP, OAuth/connection scope behavior, storage, knowledge, analytics and filesystem operations |
| Nawa.Documents.Tests | 505 | Office/PDF structure and mutation, independent readers, native imports, images/tables/charts/formulas, bidi geometry, media/timing/3D package parts, exports, OCR contracts and source/revision protection |
| Nawa.Platform.Tests | 27 | Vault behavior, native approval validation, machine identity and administrator operations using synthetic keys/adapters |
| Nawa.Presentation.Tests | 70 | Draft/session ownership, revision conflicts, save/discard/cancel, Explorer navigation and folder-tab state, file-operation guards, file-chat context, knowledge and recovery |
| Nawa.Verify.Tests | 50 | Source/closure checks, native package architectures/dependencies, payload hashes, notices/provenance, MSIX/feed/report contracts, Windows SDK pins and separate OCR/admin requirements |
| **Native solution total** | **798** | **0 failed; 0 skipped** |

The optional `Nawa.Remote.Tests` solution has **7 earlier baseline passes, not rerun in this task**. Those results do not extend the current native total.

### Native Explorer and retained application evidence

The **284 native UI checks** create real Avalonia windows and controls in the headless host, drive keyboard and pointer actions, manipulate temporary files, inspect layout/pixel output, save documents and independently read exported PDFs. The evidence includes:

- **Shell geometry:** title tabs above address/search and commands; navigation beside the content viewport; separate address and search fields; bounded status and content areas; compact layouts without the previous icon rail or sidebar overlay assumptions.
- **Real browsing:** Home pinned workspaces, actual available drive roots, directory contents, folder-first sort, Details columns and Large icons. A single click selects; double-click or Enter opens the selected folder/file as appropriate.
- **Location and focus:** address entry and breadcrumbs, folder search and clearing search, Back/Forward/Up, refresh, and keyboard focus behavior. Text fields keep their text-editing commands rather than accidentally dispatching file operations.
- **Independent tabs:** creating, switching, cycling and closing folder tabs preserves their own location, selection, view and navigation history. Opening or closing a document does not remove its file or discard the remaining folder state.
- **File operations:** native New Folder/Rename dialogs, real rename/copy/move/delete behavior, internal file clipboard and recoverable Nawa trash. Dirty-document guards retain the Save/Discard/Cancel decision and protect cancellation from proceeding with a conflicting filesystem change. Registered workspace roots and filesystem roots remain protected.
- **Details/Preview:** selected-file metadata and bounded native previews use the actual file. Selection and preview do not implicitly create an Office document tab. Details and Preview are one combined pane in this implementation.
- **Preserved Nawa workflows:** independent General/Workspace chat drafts and sessions, next-message source attachments, the floating History panel, separate Settings window, native Office editors and guide navigation remain accessible from the Explorer shell.
- **Language/theme matrix:** English, Japanese and Arabic in light and dark themes, including compact captures, Arabic reading direction and a physically stable title-bar brand. Document typography retains its own editor behavior.

The file clipboard is **internal to Nawa**. These tests do not establish interoperability with the Windows shell clipboard, cloud shell namespaces, every Windows Share handler or all Windows File Explorer extensions.

### Retained Office evidence

The current full run retains the native Office regressions from the supplied baseline:

- **Word:** Arabic/mixed-language caret traversal and hit testing; selected-text capture, stale replacement refusal and undo; comments, equations, content-control and Mailings dialogs; selectable multilingual PDF with independent glyph/raster checks. Legacy import coverage includes real fixtures and complex tables, stories, images and drawings.
- **Sheets:** in-progress formula text, Arabic Backspace and immediate Apply; native grid/PDF images; pointer-operated slicers and pivot refresh; source formula/reference preservation, theme/date1904 and print layout. Chart tests include authoring, imported preview and independent PDF behavior.
- **Slides:** preset/custom geometry, masters/layout/group resolution, table styles and merged/RTL table rendering; multilingual PDF text; saved timing, animation, media/narration and GLB structure. Native controls exercise narration and slideshow click/advance/pause/resume.
- **Hangul and attachments:** HWPX/HWP5 paired documents, merged/nested tables and pictures; original-source protection, Save as, knowledge routing and CLI/MCP extraction. Imported attachments preserve source format, name/hash and locators.
- **PDF:** object inspection, pointer/keyboard transformations and undo, rotated/cropped extraction, native glyphs and OCR-region deduplication, Office reconstruction, forms, redaction/signing bounds and rotated sentence/line structure.
- **Markdown:** selectable vector multilingual PDF, diagrams, pagination and URI annotations. The bounded formatted editor continues to protect advanced source content.

These checks preserve the documented distinction between **preservation, preview and editing**. They do not certify complete Microsoft Office/GenOffice feature or layout parity, nor a fresh comparison against upstream changes after the earlier GenOffice checkpoint.

## Windows publication and retained notices

Fresh Explorer publications passed the following strict notice and distribution checks. Each row has its own JSON receipt under `TestResults/explorer-publication/<runtime>/` in the verification archive.

| Runtime | Application | Resolved NuGet packages | With runtime/native assets | Distribution audit |
| --- | --- | ---: | ---: | --- |
| win-x64 | Desktop | 105 | 97 | Passed |
| win-x64 | CLI | 64 | 61 | Passed |
| win-x64 | Windows OCR helper | 2 | 2 | Passed |
| win-x64 | Administrator utility | 3 | 3 | Passed |
| win-arm64 | Desktop | 105 | 97 | Passed |
| win-arm64 | CLI | 64 | 61 | Passed |
| win-arm64 | Windows OCR helper | 2 | 2 | Passed |
| win-arm64 | Administrator utility | 3 | 3 | Passed |

Every completed application must retain its own dependency manifest, bundled .NET runtime and applicable notices. Desktop contains the UI, document engines and media; CLI is independently executable; OCR contains the Windows system API projection and approval client; the administrator utility retains its additional protected signing-key storage. Their folders remain separate because Windows treats `Nawa.exe` and `nawa.exe` as the same filename when colocated.

Strict notice generation and distribution verification remain release gates. The retained media audit checks every payload's path, byte length, SHA-256 and architecture against its reviewed receipt; missing, changed or extra files fail. The prior media/source receipts establish provenance, not a new reproduction of a vendor compiler toolchain or a physical playback test.

The existing SDK.NET projection exception remains narrowly pinned to `10.0.19041.57` and its package/runtime hashes. Its official REDIST/license and matching C#/WinRT MIT/NOTICE texts remain in `licenses/windows-sdk-net-ref/10.0.19041.57`. This is not a general waiver for packages without notices. The receipts above were produced from the fresh Explorer builds; earlier Office publication receipts are historical evidence only.

## Native appearance and Windows acceptance limits

Nawa implements the Windows 11 File Explorer arrangement and interaction patterns with native Avalonia controls. It remains the Nawa application, not an embedded Windows File Explorer process. The test host verifies native control layout and rendered output; **it does not establish exact pixel identity across Windows versions, operating systems, fonts, DPI/scaling, accessibility settings or graphics backends**. Installed Windows fonts, real window decorations and Mica behavior require target-device review. Solid fallback chrome remains necessary where the backdrop is unavailable.

The following were **not executed on this Linux host**:

- Installing/signing an MSIX with a real certificate and Windows publisher trust.
- Actual installed-identity `Windows.Media.Ocr` recognition and the recognizer languages available on the target PC.
- Real Windows window management, Mica, DPI/multimonitor behavior, input methods, assistive technology, OS HTML/WebView2 integration and the printer spooler.
- Physical microphone capture and native audio/video output on target devices.
- Live Microsoft/Google OAuth consent, tenant scopes, messaging or cloud-file access using user accounts.
- Apple/Linux native media installation, platform installers and manual cross-application comparison in Microsoft Office.

Use `Build-MSIX.ps1` and `Verify-Windows.ps1` as described in [Windows packaging](WINDOWS-PACKAGING.md). Windows OCR requires a real installed package identity and an available system recognizer; a portable self-contained ZIP is not evidence of either. The existing PC approval authority remains intact. Contract tests and cross-compilation are not reported as successful OCR recognition or physical-device execution.

## Reproduce and inspect

From the restored source root with the .NET 10 SDK:

```powershell
.\Build.ps1 -Configuration Release -Test -Smoke -Publish -Runtime win-x64
```

Use `win-arm64` for the other publication. The scripts restore locked graphs, build, optionally test, audit source, generate strict notices and audit every published application before replacing a completed output. The optional server uses its separate solution; run it separately when current server evidence is needed:

```powershell
dotnet test Nawa.Remote.slnx -c Release
```

The complete user-guide check validates **26 topics per language, 78 localized topics in total, 301 links, 42 code blocks and 3 complete manuals**:

```powershell
dotnet run --file tools/GenerateUserGuides.cs -- --check
```

The Explorer evidence archive is **`Nawa-Explorer-Verification.zip`**. It records final test/build and native UI evidence, multilingual/theme/compact captures, the source-input inventory, source audit and guide validation, together with both publication logs, all 8 strict notice inventories and all 8 distribution reports. Focused development receipts are not added to the final suite totals.

See [Explorer implementation](EXPLORER-UI.md) for the shell layout, behavior and shortcut contract, [Document capabilities](DOCUMENT-CAPABILITIES.md) for native Office support, and [GenOffice review](GENOFFICE-REVIEW.md) for the carried-forward upstream comparison.
