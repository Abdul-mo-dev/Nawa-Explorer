using System.Text.Json.Nodes;

namespace Nawa.Documents;

public sealed class DocumentOperationException(string code, string message) : InvalidOperationException(message)
{
    public string Code { get; } = code;
}

public sealed record DocumentContent(string Text, JsonObject Structure, IReadOnlyList<string> Warnings, bool ReadOnly = false);
internal sealed record DocumentEdit(byte[] Bytes, string Summary, int Changes = 1);

internal interface IDocumentFormat
{
    string Kind { get; }
    byte[] Create(string title, string content);
    DocumentContent Read(byte[] bytes);
    DocumentEdit Apply(byte[] bytes, string operation, JsonObject arguments);
}

internal static class Input
{
    public static string Text(this JsonObject value, string name, string fallback = "") => value[name] is JsonValue v && v.TryGetValue<string>(out var s) ? s : fallback;
    public static string Required(this JsonObject value, string name, int max = 1_000_000)
    {
        var result = value[name] is JsonValue v && v.TryGetValue<string>(out var s) ? s : throw new ArgumentException($"{name} is required.");
        if (result.Length > max) throw new ArgumentException($"{name} exceeds the {max} character limit.");
        return result;
    }
    public static bool Flag(this JsonObject value, string name, bool fallback = false) => value[name] is JsonValue v && v.TryGetValue<bool>(out var b) ? b : fallback;
    public static int Int(this JsonObject value, string name, int fallback = 0) => value[name] is JsonValue v && v.TryGetValue<int>(out var n) ? n : fallback;
    public static double Number(this JsonObject value, string name, double fallback = 0) => value[name] is JsonValue v && v.GetValueKind() == System.Text.Json.JsonValueKind.Number && double.TryParse(v.ToString(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var n) && double.IsFinite(n) ? n : fallback;
    public static JsonArray Strings(IEnumerable<string> values) => new(values.Select(x => (JsonNode?)JsonValue.Create(x)).ToArray());
    public static void Unsupported(string kind, string operation) => throw new DocumentOperationException("UNSUPPORTED_OPERATION", $"The native {kind} engine does not support '{operation}'. Check documents.operations for supported operations.");
}

public static class DocumentCapabilities
{
    public static string NormalizeKind(string kind) => kind.ToLowerInvariant().TrimStart('.') switch
    {
        "docx" or "docm" or "dotx" or "dotm" or "docs" => "docs", "xlsx" or "xlsm" or "xltx" or "xltm" or "sheets" => "sheets", "pptx" or "pptm" or "ppsx" or "ppsm" or "potx" or "potm" or "slides" => "slides",
        "pdf" => "pdf", "md" or "markdown" => "markdown", "html" or "htm" => "html", "text" or "txt" => "text", "image" => "image", "email" or "eml" or "msg" => "email", "csv" or "tsv" => "sheets",
        _ => throw new DocumentOperationException("UNSUPPORTED_FORMAT", $"The standalone engine does not support '{kind}'.")
    };
    public static string Extension(string kind) => NormalizeKind(kind) switch { "docs" => ".docx", "sheets" => ".xlsx", "slides" => ".pptx", "pdf" => ".pdf", "markdown" => ".md", "html" => ".html", _ => ".txt" };
    public static JsonObject Get(string kind)
    {
        kind = NormalizeKind(kind);
        if (kind == "sheets") return SpreadsheetCapabilities.Get();
        if (kind == "pdf") return PdfCapabilities.Get();
        if (kind == "slides") return PresentationCapabilities.Get();
        if (kind == "email") return EmailCapabilities.Get();
        if (kind == "image") return new JsonObject { ["kind"] = "image", ["implementation"] = "managed-dotnet", ["create"] = false, ["read"] = true, ["save"] = false, ["undo"] = false, ["redo"] = false, ["operations"] = new JsonArray(), ["limitations"] = Input.Strings(["Read-only native image preview. documents.extract uses Windows system OCR with one installed recognition language (BCP47 tag or auto). The installed Nawa MSIX package, PC approval and Windows OCR language capability are required. Other platforms report OCR unavailable. Recognized text needs review; Windows exposes no confidence score."]) };
        var operations = new JsonArray();
        void Add(string name, string description, string example) => operations.Add(new JsonObject { ["name"] = name, ["operation"] = name, ["description"] = description, ["mutating"] = true, ["example"] = JsonNode.Parse(example) });
        string[] limitations;
        if (kind == "docs")
        {
            Add("replace_text", "Replace exact text within paragraphs, preserving surrounding runs and unrelated archive parts.", """{"find":"Old title","replace":"New title","matchCase":true} """);
            Add("set_paragraph_text", "Replace one paragraph's textual content. The first run supplies the replacement formatting; drawings and paragraph properties stay intact.", """{"paragraphId":"p:0","text":"New paragraph"}""");
            Add("append_paragraph", "Append a paragraph before the final section properties.", """{"text":"New paragraph","styleId":"Normal"}""");
            Add("format_paragraph", "Set paragraph alignment and simple run formatting.", """{"paragraphId":"p:0","alignment":"center","bold":true,"fontSize":18}""");
            Add("insert_table", "Append a basic table with the supplied text cells.", """{"rows":[["Name","Value"],["Revenue","123"]]}""");
            Add("set_theme", "Apply native Office/Facet/Ion/Retrospect theme fonts and colors to document defaults and built-in styles. Direct formatting remains explicit.", """{"preset":"ion","fonts":true,"colors":true}""");
            Add("set_theme_fonts", "Set the native heading/body/East Asian theme font pair.", """{"headingFont":"Arial","bodyFont":"Calibri","eastAsianFont":"Yu Gothic"}""");
            Add("set_page_border", "Set or remove page borders in all sections. Width is document pixels.", """{"enabled":true,"color":"#64748B","width":1}""");
            Add("set_watermark", "Set a native header text watermark across sections, or remove the Nawa watermark with empty text. Unrelated header text remains.", """{"text":"DRAFT","diagonal":true,"fontSize":48,"color":"#C7CBD1"}""");
            Add("set_citation_source", "Store document citation metadata. Existing tags require replace:true. Native display is basic author/year, not a certified citation style.", """{"tag":"Study2026","type":"Report","author":"Research Team","title":"Study","year":"2026","publisher":"Publisher","url":"https://example.com/study"}""");
            Add("append_citation", "Append a paragraph containing a real CITATION field for a stored source.", """{"tag":"Study2026"}""");
            Add("append_bibliography", "Append a real BIBLIOGRAPHY field with basic native source formatting.", """{}""");
            Add("append_index_entry", "Append supplied text and a real XE index-entry marker without replacing existing content.", """{"text":"Photosynthesis converts light energy.","term":"Photosynthesis"}""");
            Add("append_index", "Append an INDEX field for already marked entries.", """{}""");
            Add("append_bookmark", "Append supplied text wrapped by a native bookmark.", """{"name":"Conclusion","text":"Final conclusion"}""");
            Add("append_cross_reference", "Append a REF or PAGEREF field for an existing bookmark returned by documents.read.", """{"bookmark":"Conclusion","pageNumber":false}""");
            Add("update_fields", "Refresh supported native fields, including citations, bibliography, index and cross-references.", """{}""");
            limitations = ["The native paginated UI supports formatted text, tables, pictures, headers/footers, tracked changes and PDF export. Complex imported Office layouts can differ and should be reviewed before sharing.", "Basic agent text operations preserve unrelated package parts. Design and reference operations use the same native model as the visual editor and refuse if opaque parts or external references would be discarded. They append new references; selection-based insertion remains available in the ribbon.", "Encrypted, protected and digitally signed documents are read-only or explicitly rejected. VBA is preserved in macro-enabled files but never run."];
        }
        else
        {
            Add("set_content", "Replace the document source while preserving its detected encoding and byte-order mark.", """{"content":"# New content\n"}""");
            Add("replace_text", "Replace an exact text fragment in the source.", """{"find":"old","replace":"new","matchCase":true}""");
            limitations = kind == "html" ? ["Native HTML source editor. HTML scripts are never executed by the document service; browser rendering is not part of this library."] : kind == "markdown" ? ["Native Markdown source editor. Markdown layout/preview is a UI capability, separate from file operations."] : ["Text/source editing only. Binary encodings and files containing NUL characters are rejected."];
        }
        return new JsonObject { ["kind"] = kind, ["implementation"] = "managed-dotnet", ["create"] = true, ["read"] = true, ["save"] = true, ["undo"] = true, ["redo"] = true, ["operations"] = operations, ["limitations"] = Input.Strings(limitations) };
    }
}
