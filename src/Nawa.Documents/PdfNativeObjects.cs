using System.Globalization;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;

namespace Nawa.Documents;

/// <summary>A real page-content object. Bounds and matrices use unrotated PDF points.</summary>
public sealed record PdfNativeObject(string Id, int Index, string Kind, string Text, PdfOcrBounds Bounds,
    double[] Matrix, bool Visible, bool Grouped)
{
    public JsonObject ToJson() => new()
    {
        ["id"] = Id, ["index"] = Index, ["kind"] = Kind, ["text"] = Text,
        ["bounds"] = PdfNativeObjects.BoundsJson(Bounds),
        ["matrix"] = new JsonArray(Matrix.Select(value => (JsonNode?)JsonValue.Create(value)).ToArray()),
        ["visible"] = Visible, ["grouped"] = Grouped
    };
}

/// <summary>A hash-bound, bounded inventory of the actual root content objects on one PDF page.</summary>
public sealed record PdfNativeObjectPage(int Page, string SourceHash, PdfOcrBounds CropBox, int Rotation,
    IReadOnlyList<PdfNativeObject> Objects, IReadOnlyList<string> Warnings)
{
    public JsonObject ToJson() => new()
    {
        ["page"] = Page, ["sourceHash"] = SourceHash, ["cropBox"] = PdfNativeObjects.BoundsJson(CropBox), ["rotation"] = Rotation,
        ["objects"] = new JsonArray(Objects.Select(item => (JsonNode)item.ToJson()).ToArray()), ["warnings"] = Input.Strings(Warnings)
    };
}

/// <summary>
/// Typed PDFium interop for object inventory, movement, resizing, deletion and stacking.
/// It edits actual content objects and retains their existing fonts, images and graphics.
/// </summary>
public static class PdfNativeObjects
{
    private const int MaximumObjects = 20_000, MaximumSelection = 256, MaximumTextCharacters = 2_000_000;
    // PDFium requires global serialization. This is the documented source-level
    // synchronization key in the pinned PDFtoImage 5.2.1 NativeMethods implementation
    // (commit 0eb81fdffb9bcd27ba34a4fa0bac63318844de1b). Sharing it also serializes
    // our calls with its renderer without reflection or access to private handles.
    private static readonly object PdfiumGate = string.Intern("e362349b-001d-4cb2-bf55-a71606a3e36f");

    public static Task<PdfNativeObjectPage> ReadAsync(byte[] bytes, int page, CancellationToken cancellationToken = default) =>
        Task.Run(() => Read(bytes, page, cancellationToken), cancellationToken);

    public static PdfNativeObjectPage Read(byte[] bytes, int page, CancellationToken cancellationToken = default) =>
        WithPage(bytes, page, cancellationToken, (_, handle) => Inventory(bytes, handle, page, cancellationToken));

    internal static JsonObject BoundsJson(PdfOcrBounds bounds) => new() { ["x"] = bounds.X, ["y"] = bounds.Y, ["width"] = bounds.Width, ["height"] = bounds.Height };

    internal static bool Supports(string operation) => operation is "transform_objects" or "delete_objects" or "reorder_objects" or "edit_text_object";

    internal static DocumentEdit Apply(byte[] bytes, string operation, JsonObject args)
    {
        var pageNumber = args.Int("page", -1);
        return WithPage(bytes, pageNumber, CancellationToken.None, (document, page) =>
        {
            var inventory = Inventory(bytes, page, pageNumber, CancellationToken.None);
            if (args["objectIds"] is not JsonArray ids || ids.Count is < 1 or > MaximumSelection || ids.Any(item => item is not JsonValue))
                throw new ArgumentException("Select 1–256 object IDs returned by documents.pdfObjects.");
            var names = ids.Select(item => item!.GetValue<string>()).ToArray();
            if (names.Distinct(StringComparer.Ordinal).Count() != names.Length) throw new ArgumentException("Object IDs must be unique.");
            var byId = inventory.Objects.ToDictionary(item => item.Id, StringComparer.Ordinal);
            var selected = names.Select(id => byId.TryGetValue(id, out var item) ? item : throw new DocumentOperationException("STALE_PDF_OBJECTS", "The PDF objects changed. Read documents.pdfObjects again before editing.")).OrderBy(item => item.Index).ToArray();
            var handles = selected.Select(item => Native.FPDFPage_GetObject(page, item.Index)).ToArray();
            if (handles.Any(handle => handle == 0)) throw new InvalidDataException("PDFium could not resolve a selected page object.");

            switch (operation)
            {
                case "edit_text_object":
                {
                    if (selected.Length != 1 || selected[0].Kind != "text") throw new ArgumentException("Select exactly one native PDF text object.");
                    var text = args.Text("text");
                    if (text.Length is < 1 or > 32000 || text.Any(character => char.IsControl(character)))
                        throw new ArgumentException("A PDF text object must contain 1–32,000 characters on one line. Use separate text objects for additional lines.");
                    var buffer = Marshal.AllocHGlobal(checked((text.Length + 1) * 2));
                    try
                    {
                        var encoded = Encoding.Unicode.GetBytes(text + '\0'); Marshal.Copy(encoded, 0, buffer, encoded.Length);
                        if (Native.FPDFText_SetText(handles[0], buffer) == 0) throw new InvalidDataException("The original PDF font cannot encode this text. Choose a replacement font using Add text.");
                    }
                    finally { Marshal.FreeHGlobal(buffer); }
                    break;
                }
                case "transform_objects":
                {
                    var before = Union(selected.Select(item => item.Bounds));
                    var target = new PdfOcrBounds(args.Number("x", double.NaN), args.Number("y", double.NaN), args.Number("width", double.NaN), args.Number("height", double.NaN));
                    ValidateTarget(target, inventory.CropBox);
                    if (before.Width <= 0.0001 || before.Height <= 0.0001) throw new ArgumentException("This selection has no measurable area. Select an object with a nonempty rectangle.");
                    var sx = target.Width / before.Width; var sy = target.Height / before.Height;
                    if (sx is < .001 or > 1000 || sy is < .001 or > 1000) throw new ArgumentException("Object scaling must stay between 0.001 and 1,000 times the original size.");
                    var tx = target.X - before.X * sx; var ty = target.Y - before.Y * sy;
                    foreach (var handle in handles) Native.FPDFPageObj_Transform(handle, sx, 0, 0, sy, tx, ty);
                    break;
                }
                case "delete_objects":
                    foreach (var handle in handles)
                    {
                        if (Native.FPDFPage_RemoveObject(page, handle) == 0) throw new InvalidDataException("PDFium could not remove the selected object.");
                        Native.FPDFPageObj_Destroy(handle);
                    }
                    break;
                case "reorder_objects":
                {
                    var position = args.Text("position");
                    if (position is not ("front" or "back")) throw new ArgumentException("Choose front or back for the object stacking position.");
                    // Detached objects belong to this method until inserted again.
                    var detached = new HashSet<nint>();
                    try
                    {
                        foreach (var handle in handles)
                        {
                            if (Native.FPDFPage_RemoveObject(page, handle) == 0) throw new InvalidDataException("PDFium could not detach the selected object.");
                            detached.Add(handle);
                        }
                        var at = position == "back" ? 0 : Native.FPDFPage_CountObjects(page);
                        foreach (var handle in handles)
                        {
                            // InsertObjectAtIndex takes ownership even when insertion
                            // fails (PDFium wraps the argument in a unique_ptr).
                            detached.Remove(handle);
                            if (Native.FPDFPage_InsertObjectAtIndex(page, handle, checked((nuint)at++)) == 0) throw new InvalidDataException("PDFium could not change the object order.");
                        }
                    }
                    finally { foreach (var handle in detached) Native.FPDFPageObj_Destroy(handle); }
                    break;
                }
                default: throw new ArgumentException("Unsupported PDF object operation.");
            }
            if (Native.FPDFPage_GenerateContent(page) == 0) throw new InvalidDataException("PDFium could not generate the edited page content.");
            var result = Save(document);
            // Reparse the resulting bytes independently before a session can accept them.
            using var verified = MiPdf.PdfDocument.Open(result);
            if (verified.PageCount != Native.FPDF_GetPageCount(document)) throw new InvalidDataException("The edited PDF did not retain its page count.");
            if (operation == "edit_text_object")
            {
                // Reopening exercises the saved font/ToUnicode mapping. An unsupported glyph must
                // not silently turn into a blank or replacement character in the saved document.
                var reopened = Read(result, pageNumber);
                if (reopened.Objects.FirstOrDefault(item => item.Index == selected[0].Index)?.Text != args.Text("text"))
                    throw new InvalidDataException("This PDF text object cannot round-trip the exact characters and spacing with its original font. The edit was not applied; choose a replacement font using Add text.");
            }
            return new DocumentEdit(result, $"Applied {operation} to {selected.Length} actual PDF content object(s)." + (operation == "delete_objects" ? " Object deletion does not sanitize hidden data; use Redact for sensitive information." : ""));
        });
    }

    public static PdfOcrBounds Union(IEnumerable<PdfOcrBounds> items)
    {
        var values = items.ToArray(); if (values.Length == 0) throw new ArgumentException("Select at least one object.");
        var left = values.Min(value => value.X); var bottom = values.Min(value => value.Y);
        return new(left, bottom, values.Max(value => value.Right) - left, values.Max(value => value.Top) - bottom);
    }

    private static void ValidateTarget(PdfOcrBounds target, PdfOcrBounds crop)
    {
        if (!Finite(target) || target.Width <= 0 || target.Height <= 0 || target.X < crop.X - .01 || target.Y < crop.Y - .01 || target.Right > crop.Right + .01 || target.Top > crop.Top + .01)
            throw new ArgumentException("The object's target rectangle must fit within the PDF crop box in unrotated points.");
    }
    private static bool Finite(PdfOcrBounds bounds) => double.IsFinite(bounds.X) && double.IsFinite(bounds.Y) && double.IsFinite(bounds.Width) && double.IsFinite(bounds.Height);

    private static PdfNativeObjectPage Inventory(byte[] bytes, nint page, int pageNumber, CancellationToken ct)
    {
        var hash = Convert.ToHexStringLower(SHA256.HashData(bytes)); var count = Native.FPDFPage_CountObjects(page);
        if (count is < 0 or > MaximumObjects) throw new DocumentOperationException("PDF_OBJECT_LIMIT", "One page can contain at most 20,000 interactive PDF content objects.");
        var hasCrop = Native.FPDFPage_GetCropBox(page, out var left, out var bottom, out var right, out var top);
        if (hasCrop == 0 && Native.FPDFPage_GetMediaBox(page, out left, out bottom, out right, out top) == 0) throw new InvalidDataException("The PDF page has no readable bounds.");
        var crop = new PdfOcrBounds(left, bottom, right - left, top - bottom);
        if (!Finite(crop) || crop.Width <= 0 || crop.Height <= 0) throw new InvalidDataException("The PDF page bounds are invalid.");
        var objects = new List<PdfNativeObject>(); var warnings = new List<string>();
        var handles = new nint[count]; var textHandles = new HashSet<nint>();
        for (var i = 0; i < count; i++)
        {
            ct.ThrowIfCancellationRequested(); var handle = Native.FPDFPage_GetObject(page, i);
            if (handle == 0) throw new InvalidDataException("PDFium could not enumerate a page object.");
            handles[i] = handle; if (Native.FPDFPageObj_GetType(handle) == 1) textHandles.Add(handle);
        }
        var textPage = Native.FPDFText_LoadPage(page);
        try
        {
            Dictionary<nint, StringBuilder> objectText = textPage != 0 ? ReadObjectText(textPage, textHandles, ct) : [];
            for (var i = 0; i < count; i++)
            {
                ct.ThrowIfCancellationRequested(); var handle = handles[i];
                var type = Native.FPDFPageObj_GetType(handle);
                if (Native.FPDFPageObj_GetBounds(handle, out var x, out var y, out var r, out var t) == 0 || Native.FPDFPageObj_GetMatrix(handle, out var matrix) == 0)
                {
                    warnings.Add($"Object {i.ToString(CultureInfo.InvariantCulture)} has no editable geometric bounds and was omitted."); continue;
                }
                var bounds = new PdfOcrBounds(x, y, r - x, t - y);
                if (!Finite(bounds) || bounds.Width < 0 || bounds.Height < 0) { warnings.Add($"Object {i.ToString(CultureInfo.InvariantCulture)} has invalid bounds and was omitted."); continue; }
                var text = objectText.TryGetValue(handle, out var content) ? content.ToString() : "";
                var visible = type != 1 || Native.FPDFTextObj_GetTextRenderMode(handle) is not (3 or 7);
                objects.Add(new($"pdfobj:{hash}:{pageNumber.ToString(CultureInfo.InvariantCulture)}:{i.ToString(CultureInfo.InvariantCulture)}", i,
                    type switch { 1 => "text", 2 => "path", 3 => "image", 4 => "shading", 5 => "group", _ => "unknown" }, text, bounds,
                    [matrix.A, matrix.B, matrix.C, matrix.D, matrix.E, matrix.F], visible, type == 5));
            }
        }
        finally { if (textPage != 0) Native.FPDFText_ClosePage(textPage); }
        if (objects.Any(item => item.Grouped)) warnings.Add("Form XObjects are edited as whole groups. Their shared child objects are not modified independently.");
        return new(pageNumber, hash, crop, Native.FPDFPage_GetRotation(page) * 90, objects, warnings);
    }

    private static Dictionary<nint, StringBuilder> ReadObjectText(nint textPage, HashSet<nint> handles, CancellationToken ct)
    {
        var result = new Dictionary<nint, StringBuilder>();
        if (handles.Count == 0) return result;
        var count = Native.FPDFText_CountChars(textPage);
        if (count < 0) throw new InvalidDataException("PDFium could not enumerate page characters.");
        if (count > MaximumTextCharacters) throw new DocumentOperationException("PDF_TEXT_LIMIT", "A PDF object inventory is limited to two million text characters.");
        var total = 0;
        // FPDFTextObj_GetText is a layout extraction: it can append an inferred
        // space outside the selected object's content after a per-glyph edit.
        // Public character APIs identify the actual owning object and synthetic
        // layout characters. Never trim real whitespace; exact round-trip
        // validation rejects text whose characters or spacing cannot be verified.
        // https://pdfium.googlesource.com/pdfium/+/refs/heads/main/public/fpdf_text.h
        for (var i = 0; i < count; i++)
        {
            if ((i & 255) == 0) ct.ThrowIfCancellationRequested();
            var generated = Native.FPDFText_IsGenerated(textPage, i);
            if (generated < 0) throw new InvalidDataException("PDFium could not identify a page character.");
            if (generated != 0) continue;
            var owner = Native.FPDFText_GetTextObject(textPage, i);
            if (!handles.Contains(owner)) continue;
            var unicode = Native.FPDFText_GetUnicode(textPage, i);
            if (!result.TryGetValue(owner, out var text)) result.Add(owner, text = new StringBuilder());
            // U+0000 records an unmapped character and is forbidden as edit
            // input. Substituting U+FFFD here could falsely verify a requested
            // replacement character that the embedded font did not encode.
            if (unicode is 0 or > 0x10ffff) { text.Append('\0'); total++; }
            else if (unicode <= 0xffff) { text.Append((char)unicode); total++; }
            else { text.Append(char.ConvertFromUtf32((int)unicode)); total += 2; }
            if (total > MaximumTextCharacters) throw new DocumentOperationException("PDF_TEXT_LIMIT", "A PDF object inventory is limited to two million text characters.");
        }
        return result;
    }

    private static T WithPage<T>(byte[] bytes, int pageNumber, CancellationToken ct, Func<nint, nint, T> action)
    {
        ArgumentNullException.ThrowIfNull(bytes); ct.ThrowIfCancellationRequested();
        if (bytes.Length < 8 || bytes.LongLength > DocumentEngine.MaximumDocumentBytes) throw new InvalidDataException("PDF inputs must contain at most 64 MiB.");
        // No caller-provided library path or process is accepted. These symbols resolve
        // from the exact PDFium runtime already shipped for native page rendering.
        lock (PdfiumGate)
        {
            ct.ThrowIfCancellationRequested(); Native.FPDF_InitLibrary();
            var pinned = GCHandle.Alloc(bytes, GCHandleType.Pinned); nint document = 0, page = 0;
            try
            {
                document = Native.FPDF_LoadMemDocument64(pinned.AddrOfPinnedObject(), checked((nuint)bytes.Length), 0);
                if (document == 0) throw new InvalidDataException("PDFium could not open the PDF.");
                var pages = Native.FPDF_GetPageCount(document);
                if (pages > 2000) throw new DocumentOperationException("PDF_PAGE_LIMIT", "Interactive PDF workflows are limited to 2,000 pages.");
                if (pageNumber < 1 || pageNumber > pages) throw new ArgumentException("Choose an existing one-based page number.");
                page = Native.FPDF_LoadPage(document, pageNumber - 1); if (page == 0) throw new InvalidDataException("PDFium could not load the selected page.");
                ct.ThrowIfCancellationRequested(); return action(document, page);
            }
            finally
            {
                if (page != 0) Native.FPDF_ClosePage(page);
                if (document != 0) Native.FPDF_CloseDocument(document);
                pinned.Free();
                // PDFtoImage owns the process-wide PDFium lifetime. Never destroy it here.
            }
        }
    }

    private static byte[] Save(nint document)
    {
        using var output = new MemoryStream(); Exception? error = null;
        Native.WriteBlock write = (_, pointer, nativeSize) =>
        {
            try
            {
                var size = checked((int)nativeSize.Value);
                if (size < 0 || output.Length + size > DocumentEngine.MaximumDocumentBytes) throw new InvalidDataException("The edited PDF exceeds the 64 MiB document limit.");
                var buffer = new byte[Math.Min(size, 81_920)]; var copied = 0;
                while (copied < size) { var count = Math.Min(buffer.Length, size - copied); Marshal.Copy(pointer + copied, buffer, 0, count); output.Write(buffer, 0, count); copied += count; }
                return 1;
            }
            catch (Exception caught) { error = caught; return 0; }
        };
        var writer = new Native.FileWrite { Version = 1, Callback = Marshal.GetFunctionPointerForDelegate(write) };
        var ok = Native.FPDF_SaveAsCopy(document, ref writer, new CULong(2)); GC.KeepAlive(write);
        if (error is not null) throw new InvalidDataException("The edited PDF could not be serialized safely.", error);
        if (ok == 0 || output.Length == 0) throw new InvalidDataException("PDFium could not save the edited document.");
        return output.ToArray();
    }

    private static class Native
    {
        [StructLayout(LayoutKind.Sequential)] internal struct Matrix { internal float A, B, C, D, E, F; }
        [StructLayout(LayoutKind.Sequential)] internal struct FileWrite { internal int Version; internal nint Callback; }
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] internal delegate int WriteBlock(nint self, nint data, CULong size);
        // The pinned PDFium distribution and PDFtoImage binding both use the C ABI.
        // CULong is intentional: unsigned long is 32 bits on Windows and 64 on Unix.
        [DllImport("pdfium", CallingConvention = CallingConvention.Cdecl)] internal static extern void FPDF_InitLibrary();
        [DllImport("pdfium", CallingConvention = CallingConvention.Cdecl)] internal static extern nint FPDF_LoadMemDocument64(nint bytes, nuint size, nint password);
        [DllImport("pdfium", CallingConvention = CallingConvention.Cdecl)] internal static extern void FPDF_CloseDocument(nint document);
        [DllImport("pdfium", CallingConvention = CallingConvention.Cdecl)] internal static extern int FPDF_GetPageCount(nint document);
        [DllImport("pdfium", CallingConvention = CallingConvention.Cdecl)] internal static extern nint FPDF_LoadPage(nint document, int pageIndex);
        [DllImport("pdfium", CallingConvention = CallingConvention.Cdecl)] internal static extern void FPDF_ClosePage(nint page);
        [DllImport("pdfium", CallingConvention = CallingConvention.Cdecl)] internal static extern int FPDFPage_GetCropBox(nint page, out float left, out float bottom, out float right, out float top);
        [DllImport("pdfium", CallingConvention = CallingConvention.Cdecl)] internal static extern int FPDFPage_GetMediaBox(nint page, out float left, out float bottom, out float right, out float top);
        [DllImport("pdfium", CallingConvention = CallingConvention.Cdecl)] internal static extern int FPDFPage_GetRotation(nint page);
        [DllImport("pdfium", CallingConvention = CallingConvention.Cdecl)] internal static extern int FPDFPage_CountObjects(nint page);
        [DllImport("pdfium", CallingConvention = CallingConvention.Cdecl)] internal static extern nint FPDFPage_GetObject(nint page, int index);
        [DllImport("pdfium", CallingConvention = CallingConvention.Cdecl)] internal static extern int FPDFPageObj_GetType(nint obj);
        [DllImport("pdfium", CallingConvention = CallingConvention.Cdecl)] internal static extern int FPDFPageObj_GetBounds(nint obj, out float left, out float bottom, out float right, out float top);
        [DllImport("pdfium", CallingConvention = CallingConvention.Cdecl)] internal static extern int FPDFPageObj_GetMatrix(nint obj, out Matrix matrix);
        [DllImport("pdfium", CallingConvention = CallingConvention.Cdecl)] internal static extern void FPDFPageObj_Transform(nint obj, double a, double b, double c, double d, double e, double f);
        [DllImport("pdfium", CallingConvention = CallingConvention.Cdecl)] internal static extern int FPDFPage_RemoveObject(nint page, nint obj);
        [DllImport("pdfium", CallingConvention = CallingConvention.Cdecl)] internal static extern int FPDFPage_InsertObjectAtIndex(nint page, nint obj, nuint index);
        [DllImport("pdfium", CallingConvention = CallingConvention.Cdecl)] internal static extern void FPDFPageObj_Destroy(nint obj);
        [DllImport("pdfium", CallingConvention = CallingConvention.Cdecl)] internal static extern int FPDFPage_GenerateContent(nint page);
        [DllImport("pdfium", CallingConvention = CallingConvention.Cdecl)] internal static extern nint FPDFText_LoadPage(nint page);
        [DllImport("pdfium", CallingConvention = CallingConvention.Cdecl)] internal static extern void FPDFText_ClosePage(nint textPage);
        [DllImport("pdfium", CallingConvention = CallingConvention.Cdecl)] internal static extern int FPDFText_CountChars(nint textPage);
        [DllImport("pdfium", CallingConvention = CallingConvention.Cdecl)] internal static extern nint FPDFText_GetTextObject(nint textPage, int index);
        [DllImport("pdfium", CallingConvention = CallingConvention.Cdecl)] internal static extern int FPDFText_IsGenerated(nint textPage, int index);
        [DllImport("pdfium", CallingConvention = CallingConvention.Cdecl)] internal static extern uint FPDFText_GetUnicode(nint textPage, int index);
        [DllImport("pdfium", CallingConvention = CallingConvention.Cdecl)] internal static extern int FPDFText_SetText(nint textObject, nint text);
        [DllImport("pdfium", CallingConvention = CallingConvention.Cdecl)] internal static extern int FPDFTextObj_GetTextRenderMode(nint textObject);
        [DllImport("pdfium", CallingConvention = CallingConvention.Cdecl)] internal static extern int FPDF_SaveAsCopy(nint document, ref FileWrite write, CULong flags);
    }
}
