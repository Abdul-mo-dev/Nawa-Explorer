# Source editor validation

This note distinguishes native source-editor checks from operating-system HTML integration checks. It supplements `VALIDATION.md`; it is not a claim that Windows WebView2 was exercised in a Linux headless run.

## Automated native coverage

`tests/Nawa.Desktop.Smoke/SourceEditorSmoke.cs` is invoked from the native Avalonia smoke application after its multilingual Markdown/Mermaid/math fixture is opened. The final smoke run and result are recorded in `VALIDATION.md`.

The helper checks:

- Switching to Formatted leaves advanced Markdown unchanged and prevents lossy rich editing.
- Simple formatted typing creates a separate reviewable draft; Apply updates the source and Discard preserves it.
- The actual native Markdown presenter produces selectable text and vector graphics in PDF, checked with independent PdfPig extraction and PDFium rasterization; a page-sized raster substitute is rejected.
- A long document exports beyond the visible viewport with complete content across multiple pages; supported visible links retain PDF URL annotations.
- A source change during PDF rendering rejects the stale result.
- Local HTML assets reject direct/encoded traversal, outside file URIs, web/UNC inputs and (on Unix) file/directory symlink escapes.
- Prepared HTML contains one restrictive CSP and a snapshot token; document base, refresh, child frames, duplicate CSP and unchecked srcset paths are removed.
- Local stylesheet images resolve relative to their stylesheet while staying inside the source folder; private outside bytes are never embedded.
- Advanced Markdown constructs and HTML scripts/layout remain outside the simple formatter; simple HTML body replacement retains its exact document envelope.
- PDF pagination moves fitting protected lines/images without losing the total rendered height.

The pure HTML policy checks do not start a native browser. Markdown PDF records native Skia drawing commands, including text, math/diagram paths and supported links. Pictures embedded in the source remain raster pictures. The implemented native export is selectable/searchable where the font mapping permits, but does not claim tagged PDF accessibility structure or identical pagination to other Markdown engines. These checks passed in the 163-check native editor interaction checkpoint; consult `VALIDATION.md` for the final release run.

## Windows HTML integration gate — manual, not executed by the headless checks

Run these checks on the published Windows application with WebView2 installed. Also test an installation without the component to verify the readable error and continued Source editing. A successful .NET build alone does not satisfy this gate.

1. Open an HTML file containing a same-folder image, a stylesheet in a subfolder that references another image, an inline script that changes a visible label, and an HTTP image served by a controlled test endpoint. With both options off, local assets should display, the script label should remain unchanged and the endpoint should receive no request.
2. Enable **Run document scripts** with remote content still off. The local label should change; the remote endpoint should remain unused. Then enable **Load remote content** and verify that its image can load. The page must have no application file/settings/connection bridge.
3. Try a local asset outside the document folder, a symlink/junction escape, a document-supplied base, a meta refresh, an iframe, a new-window link and a script-initiated data/about/file navigation. The preview must not escape its prepared document. Supported external web/email links should require **Open selected link**.
4. Change a heading in Source without saving, immediately choose **Export PDF**, and inspect the generated PDF with an independent reader. It must contain the new heading. Repeat after switching between Preview and Split so a hidden older native web control cannot supply the result.
5. Use a controlled slow image endpoint to hold readiness, start PDF export, then change Source or preview options. The old export must fail instead of opening a destination dialog for stale content. A page that never becomes ready must stop with the documented deadline.
6. Export a document containing print CSS, loaded images and local/remote fonts. Inspect page breaks and content in an independent reader. Record the actual OS backend behavior; unsupported PrintToPdf must report an error and preserve source.
7. With a running script/remote preview, revoke its option while changing the source to exceed the preview size bound. The failure must unload the previous active page and show an error, rather than leaving that script/network context active behind the new settings.
8. Open complex HTML with scripts, style/layout, custom attributes and comments. Visit Formatted and return to Source; compare the source exactly. Confirm simple HTML edits use Review/Apply/Discard, and saving a formatted draft cannot bypass that review.

Record Windows build, WebView2 version, pass/fail, any unavailable platform operation and resulting sample PDFs. Do not describe this gate as passed until those observations exist.
