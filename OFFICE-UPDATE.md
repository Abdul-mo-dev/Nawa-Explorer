# Nawa native Office update

Release work date: **12 December 2026**. Reference: GenOffice commit `f444c55a2ca04a8581bf84645a9f95c64d1c65d3` (11 December 2026). This is an implementation update to the independent .NET 10/C#/Avalonia application.

## What to download

- **Nawa-Native-Office-Source.zip** — the complete standalone source, native and optional server solutions, tests, pinned dependency graphs, three complete user guides, source provenance, notices and build/packaging tools. Extract into a new directory. It does not depend on the old monorepo applications or on an earlier patch.
- **Nawa-Native-Office-Windows-x64.zip** — self-contained native Release publication for ordinary x64 Windows PCs.
- **Nawa-Native-Office-Windows-ARM64.zip** — the corresponding ARM64 publication.
- **Nawa-Native-Office-Verification.zip** — build/test receipts, native screenshots and publication inventories. Read `VALIDATION.md` for the interpretation of these checks.
- **Nawa-Native-Media-Sources.zip** — retained source archives and notices for the included native media libraries and their contributed components. Keep this material available when redistributing those binaries; it is not required to launch Nawa or perform an ordinary .NET/NuGet source build.

Keep the entire Windows application folder together. Launch `Nawa.exe`; the command line is `cli/nawa.exe`, Windows OCR is `ocr/nawa-ocr.exe`, and the administrator utility is `admin/nawa-approval.exe`. Windows Release entry points use the existing signed PC-approval authority. This update does not replace the authority or include its private key.

## Native implementation boundary

The main window, chat, navigation, settings, Word editor, spreadsheet grid, slide canvas and PDF editor are native Avalonia controls. The agent, document sessions, Office parsers, calculation adapters, imports, exports, connection clients and automation are C#.

Office operations do not start Electron, Node.js, npm, Rust, WASM workers, Python, Microsoft Office or LibreOffice. The former external Office converter has been removed. C# still uses normal native libraries through .NET: Skia/HarfBuzz for drawing/fonts, SQLite for storage, PDFium for PDF operations, and LibVLC for local presentation media. An optional operating-system web control is confined to HTML/CSS preview. It does not host the main interface or the Office editors.

The optional `Nawa.Remote.slnx` is a separate C# server with authentication and isolated user profiles. It is not a dependency of the native desktop/CLI solution or Windows packages.

## Office engines and previews

### Word and imports

The native Word editor supports real paginated editing, styles and paragraphs, lists, tables, pictures, sections, headers/footers, comments/replies/resolution, content controls, structured equations, tracked-change handling and PDF output. This update improves Arabic/mixed-language caret movement, visual selection and glyph rendering, picture/TOC revisions, formatting marks, table properties and picture crop/size/rotation.

Mailings imports CSV, TSV or XLSX recipients, inserts actual MERGEFIELD fields, previews real generated DOCX records, and exports a combined document or a ZIP of individual documents. Selection-only AI captures the selected content with revision checks; applying a reviewed replacement remains undoable.

C# adapters now read Word 97–2003 DOC/DOT, RTF, PowerPoint PPT/PPS/POT, Hancom HWP5/HWPX, supported OpenDocument and binary spreadsheet formats. Imports open as editable modern copies and require Save as, preserving the original. Actual attachment extraction uses these same engines and retains source names, hashes and locators.

### Spreadsheets and charts

Native spreadsheet work includes live supported formulas and shared/fixed-array references, structured table references, formula tracing, pivots and slicers, anchored pictures and Excel native rich-value in-cell pictures. Pictures appear in the actual grid and PDF output. Source print areas/titles, paper settings, margins, scaling, manual breaks, header/footer text and page order feed the native print/PDF path.

The shared chart engine authors twelve classic types: column, bar, line, pie, doughnut, area, scatter, bubble, radar, stock, surface and supported combinations. Imported waterfall, histogram/Pareto, box-and-whisker, funnel, treemap and sunburst have native previews. Axis/date/theme handling, sparse/hidden values, labels, markers, error bars, supported trendlines, chart data tables and rotated labels are represented. The chart editor loads real source values and chart properties.

The latest formula-in-cell editing behavior is implemented. Integration checks also fixed an immediate-Apply formula draft race, stale image presentation after edits and overlap between the grid and formula bar when object controls expand.

### Presentations

The native slide renderer resolves supported masters/layouts/themes, group transforms, text, pictures and crop, charts, custom paths and all 187 standard DrawingML presets. Tables use their actual row/column sizes, merged cells, right-to-left ordering, rich text, margins, fills/gradients, borders, embedded styles and 74 standard PowerPoint table-style IDs.

The native slideshow supports click/with/after timing, supported motion/rotation/scale/color/opacity animations and transitions. Media uses an in-process native player. Narration can import WAV; Windows additionally has microphone recording controls with pause/resume, saved narration and automatic slide timing. GLB models remain real embedded 3D objects with a native static geometry renderer, view controls and a PowerPoint-compatible fallback.

### PDFs, images and OCR

PDF workflows include content-object inventory and selection, move/resize/delete/reorder, page arrangements, notes/highlights, forms, redaction, signing and editable PDF-to-DOCX/XLSX/PPTX reconstruction. IDs and edits are bound to source revisions. Region-only AI uses the selected area. New multilingual PDFs retain selectable text. Rotated-page extraction now retains sentences and real line breaks at 0°, 90°, 180° and 270°.

OCR calls **Windows.Media.Ocr** through a typed C# helper. It discovers actual installed recognizer languages and reports unavailable languages instead of substituting another backend. Mixed-page extraction accounts for native text and raster regions. The UI and manuals support English, Japanese and Arabic independently of which OCR languages a Windows PC has installed.

## Build and run from source

Install the .NET 10 SDK. Open PowerShell in the extracted `Nawa-Native-Office` directory:

```powershell
.\Build.ps1 -Configuration Debug -Test -Smoke
dotnet run --project src/Nawa.Desktop/Nawa.Desktop.csproj
```

For a portable Release build:

```powershell
.\Build.ps1 -Configuration Release -Test -Smoke -Publish -Runtime win-x64
```

Use `win-arm64` for an ARM64 publication. Initial restore needs NuGet access; a self-contained publication does not require an independently installed .NET runtime.

The three complete manuals are `docs/USER-GUIDE.en.md`, `docs/USER-GUIDE.ja.md` and `docs/USER-GUIDE.ar.md`. The application reads the same 26 localized topics through its Guide section. The feature-specific help now describes the implemented native workflows instead of the previous converters/OCR backend.

## Windows system OCR installation

Microsoft documents Windows.Media.Ocr as requiring package identity for desktop applications. Therefore the portable ZIP alone does not enable this API. Build/install a signed MSIX using your existing authorized code-signing certificate and the Windows SDK:

```powershell
.\Build-MSIX.ps1 `
  -Version '1.0.0.0' `
  -Identity 'Nawa.Desktop' `
  -PublisherDisplayName 'Nawa' `
  -CertificateThumbprint 'YOUR_EXISTING_CERTIFICATE_THUMBPRINT' `
  -Architecture x64
```

After installation and the normal Nawa PC approval, run:

```powershell
.\Verify-Windows.ps1 -Identity 'Nawa.Desktop'
```

The acceptance helper runs under the real installed identity and reports available languages and recognition results. It does not mark unexecuted UI, microphone, printer or live-account checks as passed. `docs/WINDOWS-PACKAGING.md` explains package versions, architecture, existing publications, signing and optional HTTPS App Installer feeds. Both fresh and reused publications undergo all four distribution audits before staging/signing.

Primary platform reference: https://learn.microsoft.com/en-us/uwp/api/windows.media.ocr

## Fidelity and remaining scope

This release has substantial native Office implementation and independent evidence. It is **not a claim of complete GenOffice or Microsoft Office parity**. Distinguish content that is preserved from content that can be previewed accurately or edited.

Concrete remaining differences include:

- Word-identical pagination for every complex floating layout, editable ink, every header-story/revision UI and all OMML/SDT extensions.
- Every Excel function/dynamic spill/external data feature; all imported pivot/slicer configurations; advanced conditional-format icon/data-bar/color-scale rules and picture-note backgrounds.
- Modern chartEx authoring, exact 3D chart projection and some split pie/bar layouts.
- Full master/group/SmartArt authoring, all animation triggers/effects, table picture/pattern fills/bevels and exact automatic table-height behavior.
- Animated/Draco-compressed/full-PBR 3D rendering.
- Lossless legacy/Hancom conversion. Unsupported structures produce explicit notices; HWP 3.x/protected variants and reverse HWP/HWPX saving are unavailable.
- Pixel-identical editable PDF reconstruction, XFA forms and complete certificate trust/revocation evaluation.
- Complete Markdown/HTML-to-DOCX, vault/backlinks/graph and a full interactive HTML DOM designer.

Physical Windows OCR, microphone/audio/video, printers and WebView2 still require the provided target-machine acceptance checks. Provider/OAuth tests use controlled fixtures; they do not authenticate your actual Microsoft or Google account.

`docs/DOCUMENT-CAPABILITIES.md` is the detailed current contract. `docs/GENOFFICE-REVIEW.md` maps the pinned upstream features and recent changes to the native implementations, evidence and remaining work. `docs/VALIDATION.md` records the final build/test/package outcome. Source licenses and hashes are retained alongside the implementations.
