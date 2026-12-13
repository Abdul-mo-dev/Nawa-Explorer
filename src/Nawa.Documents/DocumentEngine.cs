using System.Security.Cryptography;
using System.Text.Json.Nodes;

namespace Nawa.Documents;

/// <summary>Native document sessions with managed Office and Hangul import; source files are never overwritten by conversion.</summary>
public sealed partial class DocumentEngine
{
    public const long MaximumDocumentBytes = 64 * 1024 * 1024;
    private readonly Dictionary<string, IDocumentFormat> formats = new IDocumentFormat[] { new WordDocumentFormat(), new SpreadsheetDocumentFormat(), new PresentationDocumentFormat(), new PdfDocumentFormat(), new TextDocumentFormat("markdown"), new TextDocumentFormat("html"), new TextDocumentFormat("text"), new ImageDocumentFormat(), new EmailDocumentFormat() }.ToDictionary(x => x.Kind);
    public static string KindForPath(string path) => Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".docx" or ".docm" or ".dotx" or ".dotm" => "docs",
        ".xlsx" or ".xlsm" or ".xltx" or ".xltm" or ".xls" or ".xlsb" or ".xlt" or ".ods" or ".ots" or ".csv" or ".tsv" => "sheets",
        ".pptx" or ".pptm" or ".ppsx" or ".ppsm" or ".potx" or ".potm" => "slides", ".pdf" => "pdf", ".md" or ".markdown" => "markdown", ".html" or ".htm" => "html",
        ".png" or ".jpg" or ".jpeg" or ".webp" or ".gif" or ".bmp" or ".tif" or ".tiff" => "image",
        ".doc" or ".dot" or ".odt" or ".ott" or ".rtf" or ".hwp" or ".hwpx" => "docs",
        ".ppt" or ".pps" or ".pot" or ".odp" or ".otp" => "slides",
        ".eml" or ".msg" => "email",
        ".mp4" or ".mkv" or ".webm" or ".mov" or ".mp3" or ".wav" or ".flac" or ".ogg" or ".exe" or ".dll" or ".zip" or ".7z" => throw new DocumentOperationException("UNSUPPORTED_FORMAT", "This file has no document editor. Open it with an appropriate external application."),
        _ => "text"
    };
    public static string MimeForPath(string path) => Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".docx" => "application/vnd.openxmlformats-officedocument.wordprocessingml.document", ".dotx" => "application/vnd.openxmlformats-officedocument.wordprocessingml.template",
        ".docm" => "application/vnd.ms-word.document.macroEnabled.12", ".dotm" => "application/vnd.ms-word.template.macroEnabled.12",
        ".xlsx" => "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", ".xltx" => "application/vnd.openxmlformats-officedocument.spreadsheetml.template",
        ".xlsm" => "application/vnd.ms-excel.sheet.macroEnabled.12", ".xltm" => "application/vnd.ms-excel.template.macroEnabled.12", ".xlsb" => "application/vnd.ms-excel.sheet.binary.macroEnabled.12",
        ".pptx" => "application/vnd.openxmlformats-officedocument.presentationml.presentation", ".potx" => "application/vnd.openxmlformats-officedocument.presentationml.template", ".ppsx" => "application/vnd.openxmlformats-officedocument.presentationml.slideshow",
        ".pptm" => "application/vnd.ms-powerpoint.presentation.macroEnabled.12", ".potm" => "application/vnd.ms-powerpoint.template.macroEnabled.12", ".ppsm" => "application/vnd.ms-powerpoint.slideshow.macroEnabled.12",
        ".odt" => "application/vnd.oasis.opendocument.text", ".ott" => "application/vnd.oasis.opendocument.text-template", ".ods" => "application/vnd.oasis.opendocument.spreadsheet", ".ots" => "application/vnd.oasis.opendocument.spreadsheet-template", ".odp" => "application/vnd.oasis.opendocument.presentation", ".otp" => "application/vnd.oasis.opendocument.presentation-template",
        ".hwp" => "application/x-hwp", ".hwpx" => "application/hwp+zip",
        ".doc" or ".dot" => "application/msword", ".xls" or ".xlt" => "application/vnd.ms-excel", ".ppt" or ".pps" or ".pot" => "application/vnd.ms-powerpoint", ".rtf" => "application/rtf", ".csv" => "text/csv", ".tsv" => "text/tab-separated-values",
        ".pdf" => "application/pdf", ".html" or ".htm" => "text/html", ".md" or ".markdown" => "text/markdown",
        ".png" => "image/png", ".jpg" or ".jpeg" => "image/jpeg", ".webp" => "image/webp", ".gif" => "image/gif", ".bmp" => "image/bmp", ".tif" or ".tiff" => "image/tiff", ".eml" => "message/rfc822", ".msg" => "application/vnd.ms-outlook", _ => "text/plain"
    };
    public async Task<DocumentSession> OpenAsync(string path, CancellationToken ct = default)
    {
        path = Path.GetFullPath(path); var kind = KindForPath(path); var bytes = await ReadBoundedAsync(path, ct); var format = formats[kind];
        if (SpreadsheetImportService.IsImportPath(path))
        {
            var imported = await Task.Run(() => SpreadsheetImportService.Convert(bytes, Path.GetExtension(path), ct), ct);
            var parsed = await Task.Run(() => format.Read(imported.Bytes), ct);
            return new DocumentSession(path, format, imported.Bytes, parsed with { Warnings = parsed.Warnings.Concat(imported.Warnings).ToArray() }, requiresSaveAs: true, sourceFileRevision: Fingerprint(bytes));
        }
        if (!OfficePackageVariants.IsPackagePath(path) && LegacyOfficeImporter.Supports(path))
        {
            var imported = await LegacyOfficeImporter.ConvertAsync(bytes, System.IO.Path.GetFileName(path), ct);
            var parsed = await Task.Run(() => format.Read(imported.Bytes), ct);
            return new DocumentSession(path, format, imported.Bytes, parsed with { Warnings = parsed.Warnings.Concat(imported.Warnings).ToArray() }, requiresSaveAs: true, sourceFileRevision: Fingerprint(bytes));
        }
        var content = await Task.Run(() => format.Read(bytes), ct); return new DocumentSession(path, format, bytes, content);
    }
    public async Task<DocumentSession> CreateAsync(string path, string kind, string title = "Untitled", string content = "", CancellationToken ct = default)
    {
        path = Path.GetFullPath(path); kind = DocumentCapabilities.NormalizeKind(kind);
        if (KindForPath(path) != kind) throw new ArgumentException("The file extension must match the chosen document type.");
        if (File.Exists(path)) throw new IOException("A file already exists at this location. Choose a new name.");
        var format = formats[kind]; var bytes = await Task.Run(() => OfficePackageVariants.PrepareSave(format.Create(title, content), kind, path), ct); var parsed = await Task.Run(() => format.Read(bytes), ct);
        await AtomicWriteAsync(path, bytes, false, null, ct); return new DocumentSession(path, format, bytes, parsed);
    }
    public async Task<JsonObject> ExtractAsync(string path, CancellationToken ct = default, string language = "auto")
    {
        var session = await OpenAsync(path, ct); await using (session)
        {
            if (session.Kind == "email") return await EmailReader.ExtractAsync(await session.BytesAsync(ct), language, ct);
            var read = await session.ReadAsync(ct); var blocks = new JsonArray();
            var warnings = (JsonArray)read["warnings"]!.DeepClone(); var texts = new List<string>(); var partial = false;
            if (session.Kind == "image")
            {
                var result = await NativeOcr.RecognizeImageAsync(await session.BytesAsync(ct), language, ct); texts.Add(result.Text);
                blocks.Add(new JsonObject { ["text"] = result.Text, ["type"] = "ocr", ["confidence"] = result.Confidence, ["language"] = result.Language, ["provider"] = result.Provider });
                foreach (var warning in result.Warnings ?? []) warnings.Add(warning);
                warnings.Add("OCR is an estimate; review important text and numbers against the image.");
            }
            else if (session.Kind == "pdf")
            {
                var pdf = await session.BytesAsync(ct); using var ocrDocument = MiPdf.PdfDocument.Open(pdf); var recognizedPages = 0;
                foreach (var page in (JsonArray)read["structure"]!["pages"]!)
                {
                    ct.ThrowIfCancellationRequested(); var text = page!["text"]!.GetValue<string>(); var number = page["number"]!.GetValue<int>(); var block = new JsonObject { ["page"] = number, ["type"] = "text", ["extractionMode"] = "embedded", ["text"] = text }; blocks.Add(block); texts.Add(text);
                    try
                    {
                        var analysis = PdfOcrExtraction.Analyze(ocrDocument.GetPage(number), number);
                        if (analysis.NeedsOcr)
                        {
                            if (++recognizedPages > 100) throw new DocumentOperationException("OCR_PAGE_LIMIT", "OCR extraction is limited to 100 scanned or mixed pages per document.");
                            var recognized = await PdfRendering.RecognizePageAsync(pdf, number, language, ct); var supplement = PdfOcrExtraction.AdditionalWords(analysis, recognized); var result = supplement.Result;
                            JsonObject ocrBlock;
                            if (string.IsNullOrWhiteSpace(text)) { ocrBlock = block; texts[^1] = result.Text; }
                            else
                            {
                                block["ocrChecked"] = true; block["imageCount"] = analysis.Images.Count; block["duplicateOcrWordsRemoved"] = supplement.DuplicateWordsRemoved;
                                if (string.IsNullOrWhiteSpace(result.Text)) continue;
                                ocrBlock = new JsonObject { ["page"] = number }; blocks.Add(ocrBlock); texts.Add(result.Text);
                            }
                            ocrBlock["text"] = result.Text; ocrBlock["type"] = "ocr"; ocrBlock["extractionMode"] = supplement.Mode; ocrBlock["confidence"] = result.Confidence; ocrBlock["language"] = result.Language; ocrBlock["provider"] = result.Provider; ocrBlock["duplicateOcrWordsRemoved"] = supplement.DuplicateWordsRemoved;
                            foreach (var warning in result.Warnings ?? []) warnings.Add($"Page {number}: {warning}");
                        }
                    }
                    catch (Exception error) when (error is DocumentOperationException or InvalidDataException or MiPdf.PdfException or DllNotFoundException or EntryPointNotFoundException)
                    {
                        partial = true; if (string.IsNullOrWhiteSpace(text)) block["type"] = "unavailable";
                        block["ocrUnavailable"] = true; if (error is DocumentOperationException documentError) block["errorCode"] = documentError.Code; warnings.Add($"Page {number}: {error.Message}");
                    }
                }
                if (recognizedPages > 0) warnings.Add("Scanned and mixed text/image pages were checked for OCR. Embedded text was kept once; additional OCR words were matched against native text bounds before inclusion. Review recognized text against the original pages.");
            }
            else AppendStructuredExtraction(session.Kind, read, blocks, texts, warnings, ref partial, ct);
            return new JsonObject { ["text"] = string.Join("\n\n", texts), ["blocks"] = blocks, ["metadata"] = new JsonObject { ["title"] = read["title"]!.DeepClone(), ["format"] = session.Kind, ["partial"] = partial, ["warnings"] = warnings } };
        }
    }
    internal static string Fingerprint(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));
    internal static async Task<byte[]> ReadBoundedAsync(string path, CancellationToken ct)
    {
        await using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 65536, FileOptions.Asynchronous | FileOptions.SequentialScan);
        if (input.Length > MaximumDocumentBytes) throw new InvalidDataException("The native document engine accepts files up to 64 MB.");
        using var output = new MemoryStream((int)input.Length); var buffer = new byte[65536]; int count;
        while ((count = await input.ReadAsync(buffer, ct)) > 0) { if (output.Length + count > MaximumDocumentBytes) throw new InvalidDataException("The document grew beyond the 64 MB limit while reading."); await output.WriteAsync(buffer.AsMemory(0, count), ct); }
        return output.ToArray();
    }
    internal static async Task AtomicWriteAsync(string path, byte[] bytes, bool overwrite, string? expectedRevision, CancellationToken ct)
    {
        if (bytes.LongLength > MaximumDocumentBytes) throw new InvalidDataException("The resulting document exceeds the 64 MB limit.");
        var folder = Path.GetDirectoryName(path)!; Directory.CreateDirectory(folder);
        var temporary = Path.Combine(folder, ".nawa-save-" + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            await using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, FileOptions.Asynchronous | FileOptions.WriteThrough))
            {
                await output.WriteAsync(bytes, ct); await output.FlushAsync(ct); output.Flush(true);
            }
            if (expectedRevision is not null)
            {
                if (!File.Exists(path) || Fingerprint(await ReadBoundedAsync(path, ct)) != expectedRevision) throw new DocumentOperationException("FILE_CHANGED", "The file changed outside Nawa. Your unsaved changes remain open; use Save As or reopen the external version.");
            }
            if (File.Exists(path))
            {
                if ((File.GetAttributes(path) & FileAttributes.ReadOnly) != 0) throw new UnauthorizedAccessException("The destination file is read-only.");
                if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(temporary, File.GetUnixFileMode(path));
            }
            ct.ThrowIfCancellationRequested(); File.Move(temporary, path, overwrite);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }
}

/// <summary>A native editor session; mutations never write disk until SaveAsync succeeds.</summary>
public sealed partial class DocumentSession : IAsyncDisposable
{
    private sealed record State(byte[] Bytes, DocumentContent Content, string ContentHash);
    private readonly IDocumentFormat format;
    private readonly SemaphoreSlim gate = new(1, 1);
    private readonly LinkedList<State> undo = new(); private readonly Stack<State> redo = new();
    private State state; private string diskRevision; private long revision; private string path; private bool closed, requiresSaveAs;
    private readonly string draftName;
    private readonly string? importedFrom;
    internal DocumentSession(string path, IDocumentFormat format, byte[] bytes, DocumentContent content, bool requiresSaveAs = false, string? importedSourcePath = null, string? sourceFileRevision = null, string? suggestedName = null)
    {
        this.path = path; sourcePhysicalPath = path.Length == 0 ? "" : DocumentRecoveryStore.ResolvePhysicalPath(path); this.format = format; this.requiresSaveAs = requiresSaveAs || path.Length == 0;
        draftName = path.Length == 0 ? DocumentEngine.DraftName(suggestedName, format.Kind) : "";
        importedFrom = importedSourcePath ?? (requiresSaveAs && path.Length > 0 ? path : null); diskRevision = DocumentEngine.Fingerprint(bytes); sourceOriginalRevision = path.Length == 0 ? "" : sourceFileRevision ?? diskRevision; state = new(bytes, content, diskRevision);
    }
    public string Id { get; } = Guid.NewGuid().ToString("N");
    public string Path => path;
    public string Kind => format.Kind;
    public bool Dirty => path.Length == 0 || recoveredDirty || state.ContentHash != diskRevision;
    private void RequireOpen() { if (closed) throw new DocumentOperationException("DOCUMENT_CLOSED", "This document session is closed."); }
    public JsonObject Descriptor() => new() { ["id"] = Id, ["path"] = path, ["title"] = path.Length == 0 ? draftName : System.IO.Path.GetFileName(path), ["kind"] = Kind, ["dirty"] = Dirty, ["revision"] = revision, ["fileRevision"] = sourceOriginalRevision, ["canSave"] = !state.Content.ReadOnly, ["canUndo"] = undo.Count > 0, ["canRedo"] = redo.Count > 0, ["requiresSaveAs"] = requiresSaveAs, ["importedFrom"] = importedFrom, ["suggestedName"] = path.Length == 0 ? draftName : requiresSaveAs ? System.IO.Path.GetFileNameWithoutExtension(path) + DocumentCapabilities.Extension(Kind) : System.IO.Path.GetFileName(path) };
    public async Task<JsonObject> ReadAsync(CancellationToken ct = default)
    {
        await gate.WaitAsync(ct);
        try { RequireOpen(); var result = Descriptor(); result["text"] = state.Content.Text; result["structure"] = state.Content.Structure.DeepClone(); result["warnings"] = Input.Strings(state.Content.Warnings); result["capabilities"] = DocumentCapabilities.Get(Kind); return result; }
        finally { gate.Release(); }
    }
    public async Task<byte[]> BytesAsync(CancellationToken ct = default, long? expectedRevision = null)
    {
        await gate.WaitAsync(ct);
        try
        {
            RequireOpen();
            if (expectedRevision is not null && expectedRevision != revision) throw new DocumentOperationException("STALE_REVISION", "The document changed before the snapshot was captured.");
            return (byte[])state.Bytes.Clone();
        }
        finally { gate.Release(); }
    }
    public async Task<JsonObject> ExecuteAsync(string operation, JsonObject arguments, long? expectedRevision = null, CancellationToken ct = default)
    {
        await gate.WaitAsync(ct);
        try
        {
            RequireOpen(); if (state.Content.ReadOnly) throw new DocumentOperationException("READ_ONLY", "This document is read-only.");
            if (expectedRevision is not null && expectedRevision.Value != revision) throw new DocumentOperationException("STALE_REVISION", "The document changed since this operation was prepared. Read it again before applying the edit.");
            if (Kind == "pdf" && PdfNativeObjects.Supports(operation) && expectedRevision is null) throw new DocumentOperationException("REVISION_REQUIRED", "PDF object edits require the revision returned by documents.pdfObjects.");
            DocumentEdit edit;
            if (operation == "replace_document")
            {
                if (expectedRevision is null) throw new DocumentOperationException("REVISION_REQUIRED", "A native editor snapshot must identify the document revision it replaces.");
                var encoded = Input.Required(arguments, "base64", checked((int)(DocumentEngine.MaximumDocumentBytes * 4 / 3 + 8)));
                byte[] replacement;
                try { replacement = Convert.FromBase64String(encoded); }
                catch (FormatException error) { throw new ArgumentException("The native document snapshot is not valid base64.", error); }
                if (replacement.LongLength > DocumentEngine.MaximumDocumentBytes) throw new InvalidDataException("The resulting document exceeds the 64 MB limit.");
                edit = new(replacement, "Applied native editor changes.");
            }
            else edit = await Task.Run(() => format.Apply(state.Bytes, operation, (JsonObject)arguments.DeepClone()), ct);
            var hash = DocumentEngine.Fingerprint(edit.Bytes);
            if (hash != state.ContentHash)
            {
                if (edit.Bytes.LongLength > DocumentEngine.MaximumDocumentBytes) throw new InvalidDataException("The resulting document exceeds the 64 MB limit.");
                var content = await Task.Run(() => format.Read(edit.Bytes), ct); PushUndo(state); redo.Clear(); state = new(edit.Bytes, content, hash); revision++;
            }
            return new JsonObject { ["ok"] = true, ["changes"] = edit.Changes, ["summary"] = edit.Summary, ["document"] = Descriptor() };
        }
        finally { gate.Release(); }
    }
    private void PushUndo(State previous)
    {
        undo.AddLast(previous);
        while (undo.Count > 30 || undo.Sum(x => (long)x.Bytes.Length) > 128 * 1024 * 1024) undo.RemoveFirst();
    }
    public async Task<JsonObject> UndoAsync(bool redoChange = false, CancellationToken ct = default)
    {
        await gate.WaitAsync(ct);
        try
        {
            RequireOpen();
            if (redoChange) { if (redo.Count == 0) return new JsonObject { ["changed"] = false, ["document"] = Descriptor() }; PushUndo(state); state = redo.Pop(); }
            else { if (undo.Last is null) return new JsonObject { ["changed"] = false, ["document"] = Descriptor() }; redo.Push(state); state = undo.Last.Value; undo.RemoveLast(); }
            revision++; return new JsonObject { ["changed"] = true, ["document"] = Descriptor() };
        }
        finally { gate.Release(); }
    }
    public async Task<JsonObject> SaveAsync(string? destination = null, bool overwrite = false, CancellationToken ct = default)
    {
        await gate.WaitAsync(ct);
        try
        {
            RequireOpen(); if (state.Content.ReadOnly) throw new DocumentOperationException("READ_ONLY", "This document is read-only and cannot be saved by the editor.");
            if (path.Length == 0 && string.IsNullOrWhiteSpace(destination)) throw new DocumentOperationException("SAVE_AS_REQUIRED", "Choose a Save As destination for this unsaved document.");
            var target = System.IO.Path.GetFullPath(destination ?? path); if (DocumentEngine.KindForPath(target) != Kind) throw new ArgumentException("Save As must keep the same document format; changing an extension does not convert a document.");
            var same = string.Equals(target, path, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
            if (requiresSaveAs && same || importedFrom is not null && string.Equals(target, importedFrom, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal)) throw new DocumentOperationException("IMPORT_SOURCE_READ_ONLY", "Save the imported document as a new native-format copy. The original import source is never overwritten.");
            var savedBytes = OfficePackageVariants.PrepareSave(state.Bytes, Kind, target);
            if (!same && File.Exists(target) && !overwrite) throw new IOException("The Save As destination exists. Confirm overwrite explicitly or choose a different name.");
            if (same && !Dirty)
            {
                if (!File.Exists(path) || DocumentEngine.Fingerprint(await DocumentEngine.ReadBoundedAsync(path, ct)) != diskRevision) throw new DocumentOperationException("FILE_CHANGED", "The file changed outside Nawa. Reopen it to see the external changes.");
                return new JsonObject { ["saved"] = true, ["unchanged"] = true, ["path"] = path, ["document"] = Descriptor() };
            }
            var expectedTarget = same ? diskRevision : overwrite && File.Exists(target) ? DocumentEngine.Fingerprint(await DocumentEngine.ReadBoundedAsync(target, ct)) : null;
            await DocumentEngine.AtomicWriteAsync(target, savedBytes, same || overwrite, expectedTarget, ct);
            if (!ReferenceEquals(savedBytes, state.Bytes)) state = new(savedBytes, format.Read(savedBytes), DocumentEngine.Fingerprint(savedBytes));
            recoveredDirty = false; path = target; sourcePhysicalPath = DocumentRecoveryStore.ResolvePhysicalPath(target); requiresSaveAs = false; diskRevision = state.ContentHash; sourceOriginalRevision = diskRevision; revision++; return new JsonObject { ["saved"] = true, ["path"] = path, ["document"] = Descriptor() };
        }
        finally { gate.Release(); }
    }
    public async Task<bool> TryCloseAsync(bool discard = false, long? expectedRevision = null, CancellationToken ct = default)
    {
        await gate.WaitAsync(ct);
        try
        {
            if (closed) return true;
            if (expectedRevision is not null && expectedRevision.Value != revision)
                throw new DocumentOperationException("STALE_REVISION", "The document changed while the close decision was being made. Review its current contents before closing it.");
            if (Dirty && !discard) return false;
            closed = true; undo.Clear(); redo.Clear(); return true;
        }
        finally { gate.Release(); }
    }
    public async ValueTask DisposeAsync() { await TryCloseAsync(true); }
}
