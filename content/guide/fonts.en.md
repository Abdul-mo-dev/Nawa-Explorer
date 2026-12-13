# Text appearance and languages

Nawa supports English, Japanese, and Arabic in its interface and guide. Select the language in **Settings → General** and save. Arabic changes layout direction; document contents, file paths, and API identifiers retain their original form. The guide follows the selected language. Ask the agent explicitly if you want its answers in a particular language.

## Interface and editor fonts

General controls base chat text size, light/dark/system appearance, and background patterns. Code, headings and document canvases use their own typography. The app bundles Inter for its interface and uses system fonts for additional scripts. On a minimal Linux system, install fonts covering Japanese and Arabic, such as the corresponding Noto families, then restart Nawa if glyphs are missing.

The Word Home tab chooses the document font and size. Sheets supports font/number-format/alignment controls. Slides has text color and size in the object inspector. These are document edits and become persistent when saved; changing the UI font size does not rewrite a document's styles.

## Rendering and output

Native Word pages and Word PDF exports include bundled Noto fallback fonts for Latin, Japanese and Arabic when the requested system font is missing or cannot render the text. The font names stored in the document remain unchanged. Sheet grids, slide canvases and other formats use their document styles and available fonts. Substitution can still change line breaks, shape bounds and pagination; bundled fallback coverage does not guarantee identical Office layout. PDF displays use embedded fonts when present. Unicode PDF text insertion/OCR layers need a font covering the target characters; the PDF editor allows selecting the required font where the operation needs one.

Markdown renders code, math, Mermaid and supported SVG as native content. Source editing keeps the source text, independent of its preview. HTML preview uses the OS web component with its normal font selection. Test representative Japanese, Arabic and mixed-direction content before sharing PDFs or presentations; interface translation and identical rendering of every imported document are different capabilities.

See [Word](docs), [Sheets](sheets), [Slides](slides), [PDF](pdf), and [Settings](settings-integrations).
