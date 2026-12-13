# Nawa-Explorer — native desktop with Copilot SDK

Nawa is a **.NET 10 / C# / Avalonia** application with a native desktop UI, the official Copilot SDK agent harness, native document engines, storage, cloud clients, CLI, and MCP server. This directory is an independent solution. Copy it to a new folder and build it there; no source or binary from the older Electron edition is required.

**Start here.** This README is the build and distribution entry point. [Copilot and workspace update](docs/COPILOT-WORKSPACE-UPDATE.md) describes the current runtime, MXC protection, workspace/editor chat, the six native editor experiences, local model management, validation and target-machine checks. Open **User Guide** in the app for searchable instructions, or read the complete single-file manual in [English](docs/USER-GUIDE.en.md), [日本語](docs/USER-GUIDE.ja.md), or [العربية](docs/USER-GUIDE.ar.md). [Document capabilities](docs/DOCUMENT-CAPABILITIES.md) explains format support and preservation rules. The [archived baseline validation](docs/VALIDATION.md) records the earlier Explorer release.

## Build and launch

Install the .NET 10 SDK and open PowerShell in the folder containing `Nawa.slnx`:

```powershell
dotnet restore .\Nawa.slnx --locked-mode --disable-parallel -m:1
dotnet build .\Nawa.slnx --no-restore -m:1 /p:UseSharedCompilation=false
dotnet run --project .\src\Nawa.Desktop\Nawa.Desktop.csproj --no-build
```

The first restore requires NuGet access. The official `Microsoft.Copilot.SDK` 2.0.12 build target also downloads and verifies its pinned Copilot runtime 1.0.125 from GitHub. Keep that complete platform-specific bundle with the application. No separate Node.js, npm, pnpm, Rust, Cargo, Python, Electron, or Microsoft Office installation is required to build the native shell and editors. A source Debug run uses the development policy. Windows Release distributions retain Nawa's signed PC-approval requirement.

Use the helper to run the automated checks:

```powershell
.\Build.ps1 -Test -Smoke
.\Build.ps1 -Configuration Release -Test -Smoke -Publish -Runtime win-x64
```

The publication is self-contained in `publish\win-x64`. Launch **Nawa.exe** and keep the whole folder together. Its `cli` subdirectory contains the independently executable C# command-line application. They are intentionally separate because Windows does not distinguish `Nawa.exe` from `nawa.exe` by letter case. Windows publications also include the separate C# administrator approval utility, `admin\nawa-approval.exe`. End users do not need the .NET runtime for a self-contained publication.

These commands produce a portable application. `Build-MSIX.ps1` stages, packs and signs a Windows package using your existing code-signing certificate and the Windows SDK; it can also produce an HTTPS App Installer update feed. The Windows system OCR API requires installed package identity, so use that package for OCR. See [Windows packaging](docs/WINDOWS-PACKAGING.md). Existing production PC approval remains required. Extract the complete source into a new directory instead of applying an incremental patch from a different revision.

On Linux/macOS:

```bash
bash build.sh --test --smoke
dotnet run --project src/Nawa.Desktop --no-build
bash build.sh --publish linux-x64
```

The helpers also accept win-arm64, linux-arm64, osx-x64, and osx-arm64. A cross-publish establishes build compatibility, not successful interaction on that operating system. Linux requires a graphical desktop and Avalonia's system libraries, including fontconfig and FreeType. WSL requires WSLg or another graphical environment for an interactive window. See the in-app Install topic for optional feature prerequisites.

## What is native

The main window, navigation, document controls, conversations, settings, history, analytics, recovery, account management, and help are Avalonia controls. The agent loop runs through the official Copilot SDK and its bundled runtime; the application owns tool execution, approvals, credentials, and persistence in C#. Office editing/calculation and PDF/OCR orchestration remain native C#. SQLite stores conversations, composer drafts, and knowledge. No Pi harness or earlier Electron application is used. The Copilot bundle includes its own native and JavaScript implementation assets; they are distinct from the native UI and document engines.

C# applications still use libraries. Avalonia, Skia, HarfBuzz, SQLite, PDFium and LibVLC include native graphics, font, database, PDF or media components. They are supplied through the .NET dependency graph. OCR uses a typed C# helper that calls `Windows.Media.Ocr`. The distribution contains no Tesseract engine or trained-data files. Office parsing, conversion, calculation and editor orchestration are C#; no GenOffice JavaScript or Rust engine is executed.

There are explicit optional integrations:

| Feature | Additional component |
| --- | --- |
| HTML/CSS preview | The operating system web component: WebView2 on Windows, WebKitGTK on Linux, WKWebView on macOS. Used by editor previews and bounded static HTML/CSS chat replies; no privileged Nawa bridge is exposed. Scripts require a separate editor permission and remain disabled in chat previews. |
| Office import | Native C# importers handle legacy Word, PowerPoint, RTF, binary spreadsheet and OpenDocument formats, with explicit format/fidelity limits. No external Office installation or converter is required. |
| OCR | Windows 10 build 19041 or later, installed Nawa package identity, and the selected Windows OCR language capability. Available languages are read from Windows. English, Japanese and Arabic are supported when their recognizers are installed; no alternate OCR backend is launched. |
| Slide media and narration | Bundled in-process LibVLC on Windows; optional compatible system LibVLC on other platforms. Recording uses the Windows audio capture API. Media remains separate from the C# Office engines. |
| Local model | The user-selected model-server executable and model files. Hosted model use does not start one. |
| Configured MCP server or command | Whatever runtime that explicitly configured tool needs; it is not a prerequisite for Nawa itself. |
| Printing on Linux/macOS | Available CUPS printers and the system printing command; Windows uses its native print dialog and spooler. |

The native Markdown renderer handles code, tables, Mermaid, equations, SVG, and images without a JavaScript renderer. SVG/Mermaid extensions are built from retained MIT source against the compatible Skia version; see `src/Nawa.Markdown.Svg/MARKDOWN-COMPATIBILITY.md`.

## Nawa layout and daily workflow

The main window follows modern Windows 11 File Explorer: folder/document tabs, an address/search row above the command bar, a named navigation pane, the main file/editor area, an optional right details/preview pane, and a bottom status bar. Home, This PC, familiar folders and pinned workspace folders provide local navigation. Folder tabs retain independent Back/Forward history, search, sort, and view state. Details and Large icons views use native controls; selection, opening, navigation, sort, and file commands perform real operations. Cut/Copy/Paste is an app-local file transfer clipboard, separate from the Windows system file clipboard. Nawa Agent, History, Knowledge, Analytics, Media, recovery, and User Guide remain available. Settings occupies the main content panel with seven sections: General, Connections, AI models, Search & media, Knowledge, Integrations, and About Nawa. The navigation pane collapses into an icon rail. History uses the full content height with title/type rows and metadata in tooltips and More details. See [Explorer layout and shortcuts](docs/EXPLORER-UI.md).

General agent, Workspace chat, and File chat share the same composer, streaming renderer, approvals, activity, and output receipts while keeping separate sessions and persistent drafts. General agent chat occupies the main area. Workspace and File chat appear in a resizable right sidebar beside the folder or editor. File chat captures the current document’s in-memory edits. The composer places mode/context controls on the left and model selection on the right. Tool activity appears in an expandable summary. Task context, selected skills, reasoning/approval choices, and artifact results stay with the task that used them.

1. Configure **Settings → AI models → Local models** or **Remote APIs**. Local models offers managed profiles, verified model downloads, and llama.cpp binary installation. The recommended preset is NVIDIA Nemotron 3.5 Bolt E4B `UD-IQ3_XXS`; downloads begin only when requested.
2. Choose defaults in **General**. Set an embedding model in **Knowledge** when semantic retrieval is wanted; keyword retrieval remains available.
3. Browse **Home** or **This PC**, pin a working folder, then open/create a document or start a general task. The file-list checkboxes select next-message chat sources. A single click on a supported file opens its editor and File chat; Ctrl-click selects a row for file commands. Search/index readiness and Analysis readiness come from the actual services.
4. Review approval cards for writes, commands, connected-service changes, and exports. A saved response is not proof that every proposed operation succeeded; inspect its receipts and resulting artifacts.
5. Use Save for documents and settings. Tabs retain drafts. On interrupted sessions, review unsaved recovery copies before restoring or discarding them.

English, Japanese, and Arabic UI copy and all guide topics are included. Arabic switches layout direction. Paths, protocol identifiers, provider errors, and user content retain their own language. The native Word renderer and its PDF exports include Noto fallback fonts for Latin, Japanese, and Arabic, while preserving the font names stored in a document. Install suitable system fonts for the rest of the UI and other formats on minimal Linux systems.

## Functional coverage

| Area | Implemented in the standalone solution |
| --- | --- |
| Conversations | Streaming; General, Workspace and File contexts; attachments; model selection; cancellation; approvals; tool activity; history search/star/rename/export/delete; retryable receipt persistence |
| Agent runtime | Official Copilot SDK sessions, streaming, resume and compaction; selected skills and project instructions; explicit task context; reviewed host tools for files, shell, web, MCP, documents, knowledge, accounts and artifacts; optional MXC policy enforcement |
| Models | Configured OpenAI-compatible, Responses, Anthropic and Gemini Interactions providers through Copilot; explicit Gemini migration confirmation; managed local chat/embedding profiles; Hugging Face model catalog; verified llama.cpp binaries and GGUF downloads; health-checked start/stop/restart, logs and opt-in startup |
| Files | Explorer-style folder tabs with independent history; Home/This PC/pinned folders; address/breadcrumb/search; Details/Large icons; sort; metadata/preview pane; app-local cut/copy/paste; favorites; new documents; rename; protected-root guards; private trash/restore; supported file opening |
| Word | Native paginated editing with bidirectional caret/selection; contextual ribbon, on-page header/footer/shape text; rich clipboard and paste modes; formatting/styles/lists; tables with shading/borders; pictures/crop/rotation; structured equations and content controls; comments/replies; tracked changes; recipient preview and mail merge; selected-content AI; PDF/print |
| Sheets | Virtual native grid with direct in-cell editing, header/range selection and fill handle; style-aware clipboard/Paste Special; anchored chart/slicer manipulation; supported shared/array/table formulas and tracing; styles/number formats; structural edits; sort/filter; 12 authored chart types and additional imported chart previews; pivot refresh and persisted slicers; drawing and in-cell images; validation/names/conditional formatting; Goal Seek; native imports; stored print areas/setup and PDF/print |
| Slides | Native master/layout/group scene; on-canvas rich text and table cells; slide/object multiselection and object clipboard; 187 DrawingML presets and custom paths; rich text/pictures/tables/charts; move/resize/style/order; independent duplicate notes/chart data; transition and animation playback; embedded media; narration/timings; supported GLB models; PDF/PNG/print |
| PDF and images | PDF rendering with thumbnails/zoom, inline text-object editing, actual content-object inventory/move/resize/delete/order, page workflows, annotations/forms, content redaction, Windows system OCR including mixed pages, selected-region AI, editable PDF-to-DOCX/XLSX/PPTX conversion, certificate signing, image preview/zoom/pan/OCR |
| Markdown/HTML | Native Markdown block editing with exact surrounding source preservation; diagrams/math/code/image preview; source/split editing; HTML element and inline-CSS inspector with undo; optional HTML/CSS/script preview with separate opt-ins and no native bridge; export/print |
| Email | Read-only EML/MSG headers/body, native compressed-RTF decoding, attachment inventory/save and bounded extraction with attachment provenance |
| Knowledge | Source fingerprints and integrity checks; selected-file or workspace indexing; structured page/sheet/slide/attachment locators; keyword/embedding search; filters/status; optional configured MyAgent backend |
| Analytics | Reviewed CSV/TSV/XLSX/XLSM/JSON/JSONL/NDJSON imports with schema/types/units/grain; filters, groups, joins, unions, statistics, read-only SQL, reviewed dataset exports and cancellation. XLSM imports stored values without executing macros. Correlation and linear regression are available through the agent/API statistics operation. |
| Connections | Google/Microsoft OAuth PKCE; selective service grants; refresh; Gmail/Outlook mail and attachments; Drive/OneDrive reads/uploads; Teams channel/chat/thread operations |
| Integrations | Native MCP stdio/HTTP clients, skill discovery/install; C# CLI and guarded MCP stdio server for automation |
| Resilience | Atomic saves; external-change/revision checks; per-document draft preservation; bounded recovery snapshots; profile process lock; protected credentials |

## Connected accounts

Configure a desktop OAuth application registration, then connect in **Settings → Connections**. This source contains no production client secret or account tokens. Sign-in opens the provider in the system browser and uses a loopback callback. Google/Microsoft scopes, account types, tenant policies, and consent still govern each operation.

Gmail supports search/read, attachments, drafts, and reviewed sends. Drive supports metadata search, supported content download/export, and small-file upload/update. Outlook supports read/search, attachments, drafts and reviewed sends; direct attachments have a combined 3 MiB limit. OneDrive supports search/read/download and small uploads. Teams covers supported work/school channels, chats, and thread replies; personal Teams accounts are not implemented. General connection downloads are bounded to 25 MiB. Consult Connections in the guide for exact commands and provider limits. Automated tests use HTTP fixtures; they do not authenticate your live accounts.

## Document fidelity and limits

The implemented controls perform real operations; unsupported operations return an explicit error or a visible fidelity warning. This is not a Microsoft Office compatibility certification. Complex typography, unsupported Excel functions/connections, advanced chart styling, unsupported animation triggers/media codecs/3D extensions, and specialized PDF features retain explicit boundaries in [Document capabilities](docs/DOCUMENT-CAPABILITIES.md). Presentation mode executes the supported timeline and media; static PDF/PNG output captures the slide appearance. VBA is not executed. Office formats are never converted merely by changing a filename extension.

Ordinary Office operations preserve unrelated package parts; the rich Word editor performs a model import/export and can normalize content. Imported legacy/ODF/tabular files require Save as and preserve their original source. View output before sharing when importing complex files. [GenOffice review](docs/GENOFFICE-REVIEW.md) records the inspected upstream commit, native changes, tests and remaining differences.

An optional, separate C# multiuser server is in `Nawa.Remote.slnx`. Its Blazor UI, authentication and isolated user profiles are described in [the server README](src/Nawa.Remote/README.md). The native `Nawa.slnx`, Desktop/CLI dependency closure and Windows packages exclude this server and ASP.NET runtime.

## Data, recovery, and Windows approval

The default profile is `%LOCALAPPDATA%\NawaStandalone` on Windows, with the equivalent local-application-data location on other systems. `NAWA_DATA_DIR` selects an independent absolute profile path. Only one process can hold a profile at a time, including the CLI. Back up the profile and source documents; recovery copies are bounded, periodically refreshed safeguards, not an unlimited backup system.

Windows protects keys/tokens with current-user DPAPI. Other platforms prompt for a vault passphrase; new passphrases require at least 12 characters. Existing encrypted data is not silently reset if its metadata is damaged. Credentials must be recovered with their original protection context/passphrase.

The Windows Release entry point validates the existing authority, machine identity, CNG key, license signature, expiry, and key possession before constructing the application. The native approval window exports `.nawa-request` and imports signed `.nawa-license` files. Compatible approvals remain in `%LOCALAPPDATA%\Nawa\Licensing\<authority-id>`. The authority's public data is included; no administrator signing key is distributed.

The [native administrator utility](docs/APPROVAL-ADMIN.md) issues approvals using your existing current-user DPAPI-protected authority key and the same signed file formats. It also lists the issuance ledger and supports encrypted key backup and restoration of a matching authority. It does not initialize or replace the trusted authority. The administrator workflow is C# as well; the old Node-based approval tool is not needed.

**Settings → About Nawa** provides explicit legacy-profile preview/import for compatible preferences and readable conversations, without modifying the older profile. Reconnect accounts and rebuild knowledge indexes. Internal sessions from old web editors are not replayed into the native editor.

## Source and verification

| Project/folder | Responsibility |
| --- | --- |
| Nawa.Desktop | Avalonia UI, theme, OS dialogs, printing, startup |
| Nawa.Presentation | UI state, drafts, recovery, commands, localization |
| Nawa.Core | Agent runtime, providers, connections, MCP, storage, analytics, knowledge |
| Nawa.Documents | Document sessions, formats, imports, rendering, OCR, recovery |
| Nawa.Platform / Nawa.Licensing | Credential protection and existing signed PC approval |
| Nawa.Cli | Command-line automation and MCP stdio server |
| tools/Nawa.ApprovalAdmin | Windows administrator approval, issuance ledger, encrypted backup and matching-authority restore |
| Nawa.Markdown.Svg / Nawa.Markdown.Mermaid | Native renderer compatibility assemblies with retained upstream license |
| Nawa.ProEdit.Layout / Nawa.ProEdit.Editing / Nawa.ProEdit.Rendering.Skia | Retained MIT source with coordinated bidirectional layout, caret, selection and rendering fixes; exact source provenance is included |
| Nawa.Ocr.Windows | Typed Windows system OCR, installed-language discovery and packaged acceptance checks |
| tools/Nawa.Distribution | MSIX/App Installer staging, package identity and installed OCR verification |
| Nawa.Remote.slnx | Optional C# server; independent from the native solution and publications |
| content/guide | 26 guide topics in each of English, Japanese, and Arabic |
| tests / tools/Nawa.Verify | Behavioral/format/UI tests, dependency audit, notices |

Lock files pin the resolved packages. Development uses `packages.lock.json`; runtime publications use separate `packages.<runtime>.lock.json`. The first publication for a different runtime generates its lock. Do not substitute incompatible Skia major versions or change PDFsharp's intentionally pinned MIT-licensed 6.2.4 release without review.

Run `Nawa.Verify audit` for source/build dependency checks and `notices` for the actual restored package graph, native components, copied source licenses, and published .NET runtime notices. These are architecture/license inventory checks, not a proof of feature parity or a substitute for OS and service acceptance testing. See the [current update validation](docs/COPILOT-WORKSPACE-UPDATE.md#build-and-verification) for this branch's evidence.
