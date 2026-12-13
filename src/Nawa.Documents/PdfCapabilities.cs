using System.Text.Json.Nodes;

namespace Nawa.Documents;

/// <summary>Executable native PDF operations and explicit format boundaries.</summary>
public static class PdfCapabilities
{
    public static JsonObject Get()
    {
        var operations = new JsonArray();
        void Add(string operation, string description, string sample) => operations.Add(new JsonObject { ["name"] = operation, ["operation"] = operation, ["description"] = description, ["mutating"] = true, ["example"] = JsonNode.Parse(sample) });
        Add("add_annotation", "Add a PDF note using bottom-left PDF point coordinates.", """{"page":1,"text":"Review this section","x":36,"y":700,"width":24,"height":24}""");
        Add("delete_annotation", "Remove a note/markup by its returned annotation ID.", """{"page":1,"annotationId":"annotation:0"}""");
        Add("rotate_page", "Set the page rotation (0,90,180,270).", """{"page":1,"degrees":90}""");
        Add("add_blank_page", "Append an A4 page.", "{}");
        Add("delete_pages", "Remove selected pages, preserving at least one page.", """{"pages":[2]}""");
        Add("reorder_pages", "Reorder all pages; one-based numbers must list every page exactly once.", """{"pages":[2,1,3]}""");
        Add("merge_pages", "Import in-memory PDF pages at a zero-based insertion index. Each source is guarded against signatures/encryption.", """{"documents":[{"base64":"<PDF bytes>","pages":[1]}],"index":0}""");
        Add("fill_form", "Fill standard AcroForm values, validating names, choices, read-only flags and lengths.", """{"fields":{"Customer":"Nawa"}}""");
        Add("flatten_form", "Turn selected or all form appearances into permanent page content.", """{"names":["Customer"]}""");
        Add("add_form_field", "Create a text, checkbox or choice field in a page area.", """{"page":1,"name":"Customer","type":"text","x":36,"y":600,"width":250,"height":30}""");
        Add("replace_text", "Remove matching single-line glyphs and fit replacement text in their boxes. Optional fontBase64 embeds a Unicode font.", """{"page":1,"find":"Old","replace":"New","matchCase":true}""");
        Add("add_text", "Draw text in a page rectangle. Unicode text requires fontBase64 for an appropriate embedded font.", """{"page":1,"text":"New text","x":36,"y":500,"width":300,"height":60,"fontSize":14}""");
        Add("transform_objects", "Move or scale actual page objects together while retaining their existing fonts and graphics. First read documents.pdfObjects(documentId,page,expectedRevision); use its current revision and hash-bound IDs. Target is the selection's union rectangle in unrotated PDF points.", """{"page":1,"objectIds":["<id returned by documents.pdfObjects>"],"x":72,"y":500,"width":250,"height":40}""");
        Add("delete_objects", "Delete actual page objects by current hash-bound IDs. Requires expectedRevision. This is ordinary editing, not sensitive-data redaction; use redact_area/text for that purpose.", """{"page":1,"objectIds":["<id returned by documents.pdfObjects>"]}""");
        Add("reorder_objects", "Bring selected content objects to the front or send them behind other page content, preserving their relative stacking order. Requires current IDs and expectedRevision.", """{"page":1,"objectIds":["<id returned by documents.pdfObjects>"],"position":"front"}""");
        Add("edit_text_object", "Edit exactly one actual page text object while retaining its font, color and transform. Requires current hash-bound object IDs and expectedRevision. Single line only; fonts that cannot round-trip the requested characters reject the edit without changing the document.", """{"page":1,"objectIds":["<id returned by documents.pdfObjects>"],"text":"Updated text"}""");
        Add("highlight_text", "Add highlight annotations over matching text.", """{"page":1,"text":"important"}""");
        Add("flatten_annotations", "Flatten annotation appearances on one page; form fields are handled separately.", """{"page":1}""");
        Add("redact_text", "Permanently remove exact text across all pages and related metadata, remove hidden information, then independently verify extraction before applying.", """{"text":"Confidential value","matchCase":true}""");
        Add("redact_area", "Remove underlying glyphs, image pixels, vectors and annotations in an area; clear hidden information and fully rewrite the PDF.", """{"page":1,"x":36,"y":500,"width":200,"height":50}""");
        Add("add_ocr_text", "Add reviewed invisible words using baseline x/y, width/height and optional counterclockwise rotation in unrotated PDF points. Supports rotated pages; bundled fonts cover English, Japanese and Arabic, and optional fontBase64 supplies other scripts.", """{"page":1,"words":[{"text":"Nawa","x":36,"y":700,"width":50,"height":14,"rotation":0}]}""");
        return new JsonObject
        {
            ["kind"] = "pdf", ["implementation"] = "dotnet-and-native-libraries", ["create"] = true, ["read"] = true, ["save"] = true, ["undo"] = true, ["redo"] = true,
            ["operations"] = operations,
            ["limitations"] = Input.Strings([
                "Signed/encrypted PDFs remain read-only. PKCS#12 signing is a local Sign & Export action; private keys/passwords never enter agent tool arguments. Offline integrity inspection does not establish certificate trust, revocation or a trusted timestamp.",
                "PDF text editing fits replacement glyphs in existing areas; it does not reflow arbitrary page layouts. Object movement and resizing transform real content while preserving fonts and geometry. Form XObjects are whole groups, so shared children are not edited independently. Unicode additions require a font containing the characters; new PDF creation uses the native multilingual document renderer.",
                "Standard AcroForms are supported; dynamic XFA is rejected. Existing signature fields are guarded even if unsigned.",
                "Redaction fully rewrites content and clears hidden metadata/attachments/active content. Review the rendered result before sharing; text redaction cannot recognize text inside image pixels without an area selection.",
                "OCR uses Windows.Media.Ocr through the packaged .NET helper and installed Windows recognition languages, with a 45-second recognition deadline and 40-megapixel image bound. Package identity and existing PC approval are required; portable and non-Windows OCR are explicitly unavailable. Windows exposes no confidence score. Extraction handles up to 100 scanned or mixed text/image pages, retaining native text once and adding only raster-region OCR words not already covered by native text geometry. Review recognized text.",
                "Native page rendering uses PDFium. Merge/page workflows are bounded to 2,000 pages and resulting files to 64 MiB. Searchable OCR layers preserve rotated page geometry and reject duplicate embedded text."
            ])
        };
    }
}
