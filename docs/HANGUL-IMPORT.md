# Native Hangul document import

Nawa imports Hangul documents into ordinary editable Word documents using C#. The source is read as bytes, the document is reconstructed in memory, and the editor requires **Save as** to a new `.docx` file. The source's SHA-256 revision remains attached to the import session. Conversion never writes the source, executes a script, starts Hancom Office, or calls an external Office converter.

## Formats and reconstruction

The HWPX path reads a bounded ZIP/OWPML package, follows `Contents/content.hpf` spine order, and reads the section and style XML. It preserves Unicode paragraphs and runs, language font references, text size/color/emphasis, paragraph alignment/indent/spacing, section page sizes/margins, nested tables and merged cells, cell borders/fills/margins, embedded PNG/JPEG/GIF/BMP pictures, inline/floating placement, header/footer content and images, and page-number fields. Bitmap pictures are normalized to PNG. Original font names are retained; the native renderer uses its installed/bundled fallback fonts when necessary.

The HWP5 path reads a bounded OLE compound file, validates `FileHeader`, decompresses raw-Deflate `DocInfo` and `BodyText/SectionN` streams when the file requests it, and maps the actual binary records into the same editable document writer. It reads document font/character/paragraph/numbering/border tables, paragraph text/style runs, page definitions, object controls, merged and nested table cell lists, and embedded `BinData` pictures. Text is read from paragraph records; the cached `PrvText` preview is never substituted for the document body.

Native CLI/MCP extraction and indexed knowledge use the same imported Word content. Imported EML/MSG Office attachments can also be decoded in memory within the existing attachment budgets; extracted attachment blocks retain their original file name, locator, source format and source-byte SHA-256.

The output is a DOCX import copy. Editing or saving back to HWP/HWPX is not an available output format. HWP 3.x is rejected explicitly; it must first be saved as HWPX by a compatible application.

## Fidelity reports and protected files

Each imported document includes warnings. Unsupported structures are counted or identified instead of silently presented as complete fidelity. Current conversion boundaries are:

- Automatic paragraph numbering is retained as editable static text. Extended binary numbering levels above seven are reported.
- Shape text boxes become editable paragraphs in document flow. Decorative vector shapes, text art, equations, embedded OLE behavior, footnote/endnote content, and unknown field behavior are reported when omitted. Stored display text remains ordinary editable text when it is present in the paragraph stream.
- Multiple-column controls, vertical writing, custom tab stops, repeated or different odd/even headers, side captions, table zone overrides, picture effects, crop differences and grouped-picture positioning may require layout review. These cases appear in the import warnings when encountered.
- Paginated layout can differ with original-font availability, floating-object placement and the source application's line-breaking rules. The original file remains available for comparison.
- Binary password/certificate encryption, DRM, distribution-only documents, personal-information protection and digital signatures are explicitly rejected. HWPX encrypted/signature packages are also rejected. No protection is bypassed. External image/file links are not accessed.
- Scripts, embedded executable behavior and historical/track-change metadata are not executed or copied; applicable losses are reported.

## Input limits

The import limit is 64 MiB of original bytes and 128 MiB of total expanded content. The XML package has at most 10,000 parts, each XML part at most 32 MiB, XML nesting at most 128 levels, and at most 1,024 body sections. ZIP member paths, duplicate parts, actual lengths and CRC-32 are checked. DTDs and external XML entities are prohibited.

Binary streams use the same expansion budget, at most 2,000,000 records and 64 record nesting levels, with cancellation throughout parsing. Editable conversion has an explicit work budget. Tables have at most 4,096 rows, 63 Word columns and eight nested tables. Embedded raster pictures have bounded bytes and decoded dimensions. Output DOCX bytes are also limited to 64 MiB.

## Implementation and source notices

The XML mapping adapts the HWPX branch of GenOffice `packages/hwp2docx` at commit `f444c55a2ca04a8581bf84645a9f95c64d1c65d3`, licensed under Apache-2.0. GenOffice's `rhwp` Rust/WASM binary-HWP implementation is not included or invoked. The binary adapter is C# code written against Hancom's public HWP5 format specification and checked against small real document fixtures.

Official format references:

- [Hancom HWPX/OWPML structure](https://tech.hancom.com/hwpxformat/)
- [Hancom HWP5 public format, revision 1.3](https://cdn.hancom.com/link/docs/%ED%95%9C%EA%B8%80%EB%AC%B8%EC%84%9C%ED%8C%8C%EC%9D%BC%ED%98%95%EC%8B%9D_5.0_revision1.3.pdf)
- [GenOffice package source](https://github.com/genspark-ai/genoffice/tree/f444c55a2ca04a8581bf84645a9f95c64d1c65d3/packages/hwp2docx)

Required Hancom acknowledgement:

> 본 제품은 한글과컴퓨터의 글 문서 파일(.hwp) 공개 문서를 참고하여 개발하였습니다.

The small real `.hwp`/`.hwpx` regression fixtures come from the MIT-licensed rhwp sample corpus at `bc38ff55a7e8acb65aebebe237dca0542480d381`. Only the document bytes are used. Their source paths, SHA-256 values and full license are recorded beside the fixtures in `tests/Nawa.Documents.Tests/Fixtures/LegacyOffice/hangul-fixtures-SOURCES.md` and `hangul-fixtures-MIT.txt`. No rhwp code, package or runtime is part of Nawa.

## Validation status

The combined Documents regression run passed **63/63**, with no skipped tests and no compilation warnings or errors. The Hangul portion includes six HWPX cases, fourteen HWP5 cases and four actual imported-Office attachment cases. It validates real same-source HWP/HWPX paragraph and image pairs; a real 19×9 merged grid and nested tables; native Word opening, source-protected Save as and structured extraction; raw-Deflate and plain record streams; exact Unicode content and formatting; Open XML schema; actual PDF text and raster output; protected/signature rejection; truncated record/picture tails; cancellation; and EML attachment text with original source hashes. The paired fixture reader preserves XML whitespace, so whitespace-only source paragraphs are compared faithfully.

The shared run also includes the rotated-PDF extraction, Unicode PDF, document-session, RTF/MSG and email regressions. Its receipt is `TestResults/hangul-pdf-email/native-hangul-pdf-email.trx`. The standalone CLI/MCP extraction cases are recorded separately in `TestResults/hangul-cli/native-hangul-cli.trx`.

The paired real HWP/HWPX fixtures also check format details that are ambiguous in the published binary tables: table-cell list headers use an eight-byte base in these files, and border type zero represents no border. The reader prefers the measured eight-byte layout and accepts the older six-byte layout only when every cell address, span and size passes the same bounds checks.
