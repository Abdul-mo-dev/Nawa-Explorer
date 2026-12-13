# Native PDF and Windows OCR components

Nawa uses managed C# document services and native libraries through .NET bindings. It does not ship Tesseract, Leptonica, OCR trained-data files, a Node/Electron runtime, or a Rust/WASM Office worker.

| Component | Pinned version | Role and retained notice |
|---|---|---|
| miPDFlib | 1.9.0 | Managed PDF text, table, image and geometry extraction; Apache-2.0 and miPDFlib-NOTICE.txt |
| PDFtoImage | 5.2.1 | Managed PDFium rendering bridge; publisher MIT license |
| PDFium | 160.0.8193 | Native PDF rendering and guarded object editing; matching platform component licenses in licenses/pdfium |
| PdfPig | 0.1.16 | Managed PDF text inspection; publisher Apache-2.0 license |
| PDFsharp | 6.2.4 | Managed PDF generation/editing; the pinned MIT release |
| Windows.Media.Ocr | Windows system API | OCR runs in the typed C# Nawa.Ocr.Windows helper using the installed Windows recognizers. The OS engine and language packs are not redistributed by Nawa. |

## OCR deployment

The Windows helper targets Windows 10 build 19041 or later and uses a real package identity. Build-MSIX.ps1 stages the desktop, CLI and helper into one signed package. It does not generate a trusted certificate or bypass Nawa's existing device approval. The helper discovers installed OCR languages and reports exact BCP-47 language tags. The native UI exposes automatic selection and the installed language list; it does not claim Arabic recognition if the current Windows installation has no Arabic recognizer.

The helper returns readiness and language diagnostics on unsupported or unpackaged installations. OCR is unavailable on Linux/macOS; all non-OCR native document operations remain available. There is no hidden fallback OCR engine. Verify-Windows.ps1 runs the installed helper's recognition acceptance checks and records the actual package identity, available languages and result in a JSON report.

Primary sources: https://learn.microsoft.com/uwp/api/windows.media.ocr.ocrengine ; https://github.com/Mibuw/miPDFlib ; https://github.com/sungaila/PDFtoImage ; https://github.com/bblanchon/pdfium-binaries .
