# Upstream component notices

These files supplement the license declarations in NuGet metadata. Keep this directory with a source distribution. `Nawa.Verify notices` verifies the manifest hashes and package versions, then copies these files into a binary distribution's `licenses/upstream` directory alongside the generated package inventory.

## PDFium 160.0.8193

The six platform directories retain `LICENSE`, `VERSION`, and the complete `licenses` directory from the non-V8 PDFium archives in the [chromium/8193 upstream release](https://github.com/bblanchon/pdfium-binaries/releases/tag/chromium/8193): Linux x64/arm64, Windows x64/arm64, and macOS x64/arm64.

For every archive, its SHA-256 was checked against the GitHub release asset digest. Its native PDFium library was then hashed and compared with the same runtime asset in the installed `bblanchon.PDFium.Linux`, `bblanchon.PDFium.Win32`, or `bblanchon.PDFium.macOS` NuGet package, version 160.0.8193. All six comparisons matched. The manifest records archive URLs, archive hashes, native binary hashes, and a hash of every retained file.

These notices include PDFium and the third-party components shipped by that particular upstream binary distribution. They are additional to the NuGet wrapper package's Apache-2.0 declaration. The files are retained verbatim; the source versions and license choices stated in them govern those components.

## Inter font 3.019

`Avalonia.Fonts.Inter` 12.2.1 identifies Avalonia source commit `f82550b9cd828c89a362de308cf57e433b6f147f` in its NuGet metadata. All six font files at that commit were inspected: Regular, Bold, Light, Medium, SemiBold, and Thin. Each font's name table identifies `Version 3.019;git-0a5106e0b` and the SIL Open Font License 1.1.

`inter/3.019/LICENSE.txt` is retained verbatim from [that Inter source revision](https://raw.githubusercontent.com/rsms/inter/0a5106e0b/LICENSE.txt). `FONT-COPYRIGHT.txt` records the font's embedded copyright/version text. The manifest records each font's hash and relevant name-table entries. The Avalonia package's MIT license covers its code; the bundled Inter font has its own OFL terms.

## .NET runtime and other packages

After a self-contained publish, `Nawa.Verify notices` reads the published application's dependency manifest, identifies the exact runtime packs, and copies their license and third-party notices into `licenses/dotnet`. Ordinary .NET runtime packs require both bundled publisher files. The Windows SDK projection pack `Microsoft.Windows.SDK.NET.Ref/10.0.19041.57` has an explicitly reviewed exception because its archive contains only a license URL: [its dedicated catalog](windows-sdk-net-ref/10.0.19041.57/README.md) retains official SDK terms, the REDIST list, matching C#/WinRT MIT/NOTICE texts, and exact package/runtime hashes. Unreviewed versions and changed bytes fail. Publishing alone is not assumed to retain the required notices.

The same command inventories the selected application's restored assets graph and copies separate license/notice files listed in those packages into `licenses/<package>/<version>`. Desktop is the default; the CLI and administrator tool use their own `--assets` graph and notices. The manifest supplies exact publisher license texts when a package declares a license expression without retaining that text. Version variants are recorded explicitly: for example, the desktop and document-only SVG graphs currently resolve different reviewed versions; an unrecorded version fails verification.

`SOURCE-AVAILABILITY.md` identifies retained upstream source archives for the MPL-covered OpenMcdf and WeCantSpell.Hunspell components. Grammar and CSharpMath font notices preserve the separate upstream notices for their bundled assets. The full Microsoft grammar notice catalog includes upstream components that may not be present in Nawa; it does not indicate that the Visual Studio Code application is included.

## Copied source, OCR and document fonts

`../content/licenses/manifest.json` separately records copied MarkView extensions, retained ProEdit Layout/Editing/Word-controller/Skia source and equation controls, GenOffice C# adaptations, DrawingML definitions, Hancom acknowledgment, miPDFlib, native media components and embedded document fonts. Source revisions, local changes and hashes are retained with their applicable notices. Unlisted retained renderer/editing source files fail verification. Noto metadata records actual font names, versions, copyright strings and SHA-256 hashes alongside OFL texts.

OCR uses the typed C# `Windows.Media.Ocr` helper, installed Windows recognizers and package identity. No Tesseract library or language-data model is shipped. The OCR helper uses the same native approval authority; the separate administrator utility additionally requires its own protected private-key storage. The generated notices use each application's real dependency graph.

The build copies reviewed content notices into `licenses/content` for relevant publications. Native LibVLC media has exact module/payload receipts and corresponding source material described in `../content/licenses/VLC/README.md`. Platform OCR requirements are in `../content/licenses/PDF-OCR-NOTICES.md`; actual recognition must be checked in an installed Windows package.

A license expression or a wrapper package declaration is not a substitute for bundled component notices. New native libraries, fonts, changed package versions, or a different publishing process require a fresh review and updated manifest. The manifest checks verify the retained evidence and applicable dependency graph; they do not replace a review of upstream license terms.

Collected and checked on 2026-12-12. Source URLs and exact hashes are in `manifest.json`.

## Copilot SDK and MXC update

The exact `Microsoft.Copilot.SDK` 2.0.12 and `Microsoft.Mxc.Sdk` 1.2.0 dependencies are included in the restored graph. The SDK's MIT publisher notice is retained separately from the bundled Copilot runtime 1.0.125 redistribution license. The runtime's license, Unicode and Windows OneAuthInterop notices, and official release checksum list are retained in `supplements/Copilot-Runtime-1.0.125`. The SDK build target verifies the selected runtime archive before extraction. `Microsoft.Extensions.AI.Abstractions` 11.0.1 has its publisher license from the exact source commit in the NuGet package metadata.

The initial repository had normalized line endings in six VLC notice files while keeping upstream byte hashes. Their exact CRLF bytes have been restored and `content/licenses/**` is now marked `-text` in Git attributes, so future checkouts preserve those receipts. The DrawingML geometry XML was also reformatted in the initial repository: its element names, attributes, text and element order were checked against the pinned Apache POI source, and the manifest records both the upstream hash and the actual equivalent source hash. No publisher terms were edited.
