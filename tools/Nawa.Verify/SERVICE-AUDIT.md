# Standalone build, service and dependency review

Reviewed on 2026-12-12. This report describes the C# implementation under `apps/standalone`. The prior Electron application and superseded hybrid `apps/dotnet` application are not part of this build graph.

## Application boundary

The standalone solution contains its own C# Core, Documents, Presentation, Platform, Licensing, Desktop, CLI and native Markdown extension projects, tests and verification tools. All project and source/resource references resolve inside this directory. Its build/start scripts invoke the .NET SDK. The UI and document engines remain native .NET/Avalonia. Agent tasks use the official Copilot SDK and its pinned runtime bundle; no Pi, Electron document worker, npm installation or ASP.NET server is used by the native application. MXC is the explicit optional containment boundary for agent commands and stdio MCP. See the current Copilot/workspace update document for runtime verification and target-host limits.

The UI is Avalonia. Word editing, the spreadsheet canvas, slide rendering, PDF tools, Markdown, Mermaid and mathematics execute through managed/native .NET libraries. The two copied MarkView extensions are compiled C# projects with retained upstream MIT attribution. They preserve the friend-assembly names while selecting the Skia 3 generation required by Avalonia 12; see `src/Nawa.Markdown.Svg/MARKDOWN-COMPATIBILITY.md`. The copied ProEdit Skia renderer retains its exact upstream MIT attribution and eight source-file hashes, with a bounded correction to Arabic run origins; see `content/licenses/PROEDIT-COMPATIBILITY.md`.

HTML documents have an **optional, on-demand operating-system web preview**. Opening an HTML source editor does not require that preview to be installed. Selecting HTML Preview/Split or requesting its browser-accurate PDF uses WebView2 on Windows, WebKitGTK on Linux, or the supported macOS system adapter. The source editor remains available if the adapter is unavailable. Document scripts and remote resources are separate explicit switches, disabled initially. No privileged host object/message bridge is exposed to document scripts. This exception is deliberately limited to `Avalonia.Controls.WebView` in the Desktop project and `SourceDocumentView`; the application shell and Office editors are native controls.

## Required and optional dependencies

| Path | Actual dependency and scope |
| --- | --- |
| Build and tests | .NET 10 SDK, pinned/restored NuGet dependencies and the source files in this standalone tree. No earlier application checkout or package manager is used. |
| Framework-dependent launch | .NET 10 runtime plus operating-system graphics/platform libraries. |
| Portable self-contained launch | Published .NET runtime plus selected native NuGet assets. The operating-system graphics, font and platform requirements still apply. Self-contained does not mean statically linked to every OS library. |
| Native text, charts, PDF and SQLite | Avalonia, Skia/HarfBuzz, PDFium and SQLite native assets. These are installed through NuGet and copied for the chosen runtime identifier; they do not build or launch the former runtime. |
| Native OCR | Tesseract/Leptonica through in-process native API calls, with English/Japanese/Arabic language models. Windows OCR requires its architecture's Visual C++ redistributable. Unix can use system Tesseract 5/Leptonica; the package's own Unix libraries require additional C++ and codec libraries. Missing OCR dependencies disable OCR with an explicit error, rather than blocking startup. |
| Modern Office and OpenDocument | The C# document engine edits OpenXML formats and imports supported ODF content. Spreadsheet XLS/XLSB import uses ExcelDataReader and does not require an Office installation. Converted inputs remain unchanged and require Save As for an editable modern copy. |
| Old Word/PowerPoint/RTF import | Optional installed LibreOffice, invoked only for a requested legacy conversion with a private temporary profile and macro/OLE automation disabled. It is not a shell or modern editor startup requirement. |
| Printing | Windows native print dialog/GDI, or configured CUPS `lp`/`lpstat` on Unix. Submission starts only after the user chooses Print and confirms the destination. |
| HTML live preview | Optional OS web component, used only in the source document preview described above. |
| Hosted AI and connected accounts | User-configured provider endpoints, credentials, Google/Microsoft OAuth application registration and required account/tenant grants. No authenticated cloud service is required to launch the local application. |
| Local AI | An installed server/executable explicitly configured by the user; hosted providers need no local model process. |
| MCP stdio | A configured third-party server executable. That server can have its own runtime requirements; no MCP server is required by Nawa itself. MCP HTTP uses the configured HTTP service. |
| Approved command tool | The operating-system shell plus programs present in the captured, approved command. This is user-authorized tool execution, not an application build dependency. |

The implementation does not silently install OS web components, Visual C++ redistributables, printer services, LibreOffice, model servers or MCP servers. Their availability and respective terms are separate from the portable .NET archive. Full target-platform installers, code signing and notarization are separate deployment work.

## Build and publish behavior

`Build.ps1` and `build.sh` restore the portable lock graph in locked mode, build the standalone solution, and run the source audit. Tests and native smoke runs are optional switches. Release publishing restores the requested runtime graph with `SelfContained=true`; an existing runtime lock is enforced. The first publish for a runtime without a lock creates its distinct `packages.<rid>.lock.json` files, which should be retained with the source. A deliberate dependency upgrade must regenerate the affected locks before a locked build can pass.

Publishing writes to a new staging directory. Desktop and CLI receive separate self-contained outputs because `Nawa.exe` and `nawa.exe` collide on case-insensitive Windows filesystems. Windows publications additionally include the optional native `admin/nawa-approval.exe` tool, which uses the existing authority and Windows protected storage; the publisher does not create private keys or issue approvals. Each application receives its own license/notice, resolved package inventory, retained publisher/component texts and .NET runtime notices. The post-publish verifier checks all outputs. Only a verified staging directory replaces the previous publish; a failed build or check leaves that previous output intact. The scripts do not merge fresh output into a directory that might contain obsolete binaries.

The portable archive must retain the complete runtime/native DLLs, `tessdata`, `Content`, and notice directories. Copying only the launcher is insufficient. The CLI subdirectory is independently runnable and independently inventoried; its lower package count is expected because it does not include the Desktop UI.

## Verification boundaries

`Nawa.Verify audit` resolves project/source/resource/solution references, rejects source symlinks or escaped inputs, detects legacy build manifests, rejects required legacy runtime launch commands, and identifies every process-launching source file. Six narrowly scoped, reviewed adapters cover user-configured MCP/local models, the approved shell, requested legacy Office conversion, requested OS printing, and user-requested OS file/folder/link handling. A new process-launching file is an audit error until its boundary is reviewed. The optional HTML control allowance is scoped by exact package and source path; native document-script bridges are rejected.

`Nawa.Verify distribution` reads the published dependency and runtime configuration files without executing the program. It checks the requested runtime identifier, self-contained .NET pack, required launcher/runtime/native files, native PE/ELF/Mach-O architecture headers, OCR language models and retained notice directories. The separate administrator profile requires Windows, the shared licensing assembly and protected-storage/machine-identity libraries; it rejects an unexpected dependency on the desktop, agent or document engines. It rejects copied legacy executables/build manifests and prohibited host dependencies. It is a package/layout check, not a dynamic-linker, malware, signature, platform-interaction or feature-parity proof.

`Nawa.Verify notices` reads the actual restored NuGet graph, including dependencies that supply only native or build assets. It retains package license files and files in native license directories. License expressions without retained text require a matching upstream source-manifest entry. Manifest package versions and every retained file's SHA-256 must match; copied MarkView source and PDF/OCR attributions have their own required content manifest. A shared publisher notice can cover both Desktop and CLI graphs, while versions are checked for each package actually present.

For self-contained output, the notice command reads the published dependency manifest, identifies the exact .NET runtime pack and copies its license and complete third-party notice text from the restored cache. A missing runtime pack or required notice fails generation. The report preserves publisher declarations and source provenance; it does not relicense the dependencies or perform a vulnerability/network scan.

## Publisher and component attribution

`licenses/manifest.json` retains the six matching PDFium platform notices and Inter's own OFL terms, plus upstream publisher texts omitted from expression-only NuGet packages. `content/licenses/manifest.json` retains copied MarkView/ProEdit sources' MIT licenses, source provenance and compatibility changes, native Tesseract and Leptonica terms, OCR model terms, miPDFlib attribution and Noto document-font OFL terms. Native Skia/HarfBuzz, SQLite and other package-supplied notices are retained from their restored archives. Keep all of them with a binary distribution.

Dependency terms are not uniformly MIT: OpenMcdf declares MPL-2.0, Svg.Custom declares MS-PL, the Hunspell port retains its upstream license choices, fonts have their own terms, and native libraries bundle third-party components. Source URLs/version records and source-availability information accompany the relevant entries. Package-version pins and actual text govern the reviewed distribution; a wrapper package's expression does not replace notices for bundled fonts, grammars or native components.

## Current implementation evidence and limits

The spreadsheet-focused validation completed 35 tests with no skips, including native formula/reference edits, chart/pivot persistence, real XLS/XLSB/ODS and variant imports, macro preservation, worksheet pagination and actual Skia PDF rendering followed by PDFium image rendering, plus the accompanying mail/OpenDocument preservation cases. These tests use current C# code and actual file formats; they do not invoke the former app.

Desktop compilation and native headless smoke tests, broader Core/Presentation suites, and target-platform publishing are tracked separately by the main implementation validation. See the current capability and guide documents instead of older notes that claimed spreadsheets had no formula engine/charts/pivots, PDF had no OCR, or printing and native Markdown diagrams were absent. This audit does not equate the implemented document workflows with every feature of Microsoft Office.

Physical print jobs, Windows/macOS desktop dialogs, hardware-protected Windows licensing, installed Unix native dependencies, real OAuth tenant grants and real hosted-provider billing require their respective environments. No verification command submits a printer job or accesses a real account. Optimistic document conflict checks and canonical path checks are not cross-process filesystem locks or an operating-system sandbox for approved shell/MCP tools.
