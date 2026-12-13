using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using ProEdit.Controls.Skia;
using ProEdit.Documents;
using ProEdit.Editing;
using ProEdit.Primitives;

namespace Nawa.Documents;

/// <summary>Stages all Zotero callbacks privately, then commits one revision-checked, undoable native edit.</summary>
public sealed class NativeWordZotero : IDisposable
{
    private readonly ProEditDocumentHost target;
    private readonly Document original;
    private readonly long version;
    private readonly Func<bool> isCurrent;
    private readonly ProEditDocumentHost staged;
    private readonly CancellationToken operationToken;
    private readonly Dictionary<FieldStartInline, int> ids = new(ReferenceEqualityComparer.Instance);
    private bool changed, completed, committed, disposed;
    private static readonly Regex ZoteroInstruction = new(@"^\s*(?:ADDIN\s+)?(?:ZOTERO_|CSL_)(?:ITEM|BIBL|TEMP)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));
    private static readonly Regex PreferenceName = new(@"^ZOTERO_PREF(?:_(\d+))?$", RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));
    private sealed record Paragraph(ParagraphBlock Block, List<Block> Container, int Index);
    private sealed record Field(FieldStartInline Start, FieldSeparatorInline Separator, FieldEndInline End, Paragraph First, Paragraph Last, int StartInline, int EndInline, int StartOffset, int EndOffset);

    public NativeWordZotero(ProEditDocumentHost target, Func<bool>? isCurrent = null, CancellationToken operationToken = default)
    {
        ArgumentNullException.ThrowIfNull(target);
        if (target.IsReadOnly) throw new DocumentOperationException("READ_ONLY", "This document is read-only.");
        if (target.Document.TrackChangesEnabled) throw new InvalidOperationException("Turn off Track changes before running Zotero. Existing revisions are retained.");
        operationToken.ThrowIfCancellationRequested(); this.operationToken = operationToken;
        this.target = target; original = target.Document; version = target.EditorSession.DirtyVersion; this.isCurrent = isCurrent ?? (() => true);
        staged = new() { IsReadOnly = false };
        try
        {
            staged.LoadDocument(DocumentClone.Clone(original)); staged.Document.Macros.IsTrusted = false;
            foreach (var macro in staged.Document.Macros.Items) macro.IsTrusted = false;
            NativeDocumentFonts.Apply(staged); staged.SetViewport(1100, 1400); staged.EditorSession.SetSelection(target.EditorSession.Selection);
            var body = Paragraphs().Select(item => item.Block).ToHashSet(ReferenceEqualityComparer.Instance);
            if (NativeWordEditingActions.Paragraphs(staged.Document).Where(paragraph => !body.Contains(paragraph)).SelectMany(paragraph => paragraph.Inlines).OfType<FieldStartInline>().Any(field => ZoteroInstruction.IsMatch(field.Instruction)))
                throw new NotSupportedException("Zotero citations in notes, headers or text boxes are not supported by this integration. No document change was applied.");
            _ = Fields();
        }
        catch { staged.Dispose(); throw; }
    }

    public async Task<JsonNode?> HandleAsync(ZoteroRequest request, Func<string, int, CancellationToken, Task<int>> displayAlert, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(disposed, this); operationToken.ThrowIfCancellationRequested(); cancellationToken.ThrowIfCancellationRequested();
        if (completed) throw new InvalidOperationException("The Zotero transaction has already completed.");
        var args = request.Arguments;
        switch (request.Command)
        {
            case "Application_getActiveDocument": return new JsonArray(3, 1);
            case "Document_activate": return null;
            case "Document_displayAlert": return JsonValue.Create(await displayAlert(Text(args, 1), Number(args, 3), cancellationToken));
            case "Document_canInsertField": return JsonValue.Create(true);
            case "Document_cursorInField":
                var selection = staged.EditorSession.Selection.Normalize();
                var active = Fields().FirstOrDefault(field => Compare(selection.Start, new(field.First.Index, field.StartOffset)) >= 0 && Compare(selection.End, new(field.Last.Index, field.EndOffset)) <= 0);
                return active is null ? null : Descriptor(active);
            case "Document_getDocumentData": return JsonValue.Create(GetDocumentData(staged.Document));
            case "Document_setDocumentData": SetDocumentData(staged.Document, Text(args, 1)); changed = true; return null;
            case "Document_insertField":
                RequireBodyNote(Number(args, 2));
                var start = new FieldStartInline("ADDIN ZOTERO_TEMP") { IsDirty = false };
                staged.EditorSession.InsertInlines([start, new FieldSeparatorInline(), new RunInline("{Citation}"), new FieldEndInline()]); changed = true;
                return Descriptor(Fields().Single(field => field.Start.NodeId == start.NodeId));
            case "Document_getFields":
                var fields = Fields();
                return new JsonArray(new JsonArray(fields.Select(field => (JsonNode?)JsonValue.Create(Id(field))).ToArray()),
                    new JsonArray(fields.Select(field => (JsonNode?)JsonValue.Create(Code(field.Start.Instruction))).ToArray()),
                    new JsonArray(fields.Select(_ => (JsonNode?)JsonValue.Create(0)).ToArray()),
                    new JsonArray(fields.Select((field, index) => (JsonNode?)JsonValue.Create(index + 1 < fields.Count && field.Last.Index == fields[index + 1].First.Index && field.EndOffset == fields[index + 1].StartOffset ? 0 : -1)).ToArray()));
            case "Document_setBibliographyStyle": SetBibliographyStyle(args); return null;
            case "Document_cleanup": return null;
            case "Document_complete": completed = true; return null;
            case "Document_insertText": throw new NotSupportedException("Zotero note HTML insertion is not supported by this integration.");
            case "Document_convertPlaceholdersToFields":
                if (args.ElementAtOrDefault(1) is JsonArray { Count: > 0 }) throw new NotSupportedException("Zotero citation placeholder conversion is not supported.");
                return new JsonArray(new JsonArray(), new JsonArray(), new JsonArray(), new JsonArray());
            case "Document_exportDocument": case "Document_importDocument": throw new NotSupportedException("Zotero document transfer is not supported.");
            case "Field_getText": return JsonValue.Create(FieldText(RequireField(Number(args, 1))));
            case "Field_getCode": return JsonValue.Create(Code(RequireField(Number(args, 1)).Start.Instruction));
            case "Field_setCode":
                var fieldCode = RequireField(Number(args, 1)).Start; var code = Code(Text(args, 2));
                if (code.Length > 0 && !Regex.IsMatch(code, @"^(?:ITEM|BIBL|TEMP)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100))) throw new InvalidDataException("Unsupported Zotero field code.");
                fieldCode.Instruction = "ADDIN ZOTERO_" + (code.Length == 0 ? "TEMP" : code); fieldCode.Definition = FieldInstructionParser.Parse(fieldCode.Instruction); fieldCode.IsDirty = false; changed = true; return null;
            case "Field_setText": ReplaceField(RequireField(Number(args, 1)), RichParagraphs(Text(args, 2), args.ElementAtOrDefault(3)?.GetValue<bool>() == true), retainField: true); return null;
            case "Field_select":
                var selected = RequireField(Number(args, 1)); staged.EditorSession.SetSelection(new(new(selected.First.Index, selected.StartOffset), new(selected.Last.Index, selected.EndOffset))); return null;
            case "Field_delete": ReplaceField(RequireField(Number(args, 1)), [new ParagraphBlock()], retainField: false); return null;
            case "Field_removeCode":
                var removed = RequireField(Number(args, 1)); removed.First.Block.Inlines.Remove(removed.Start);
                foreach (var paragraph in Paragraphs()) paragraph.Block.Inlines.Remove(removed.Separator);
                removed.Last.Block.Inlines.Remove(removed.End); changed = true; return null;
            case "Field_convert": RequireBodyNote(Number(args, 3)); _ = RequireField(Number(args, 1)); return null;
            case "Document_convert":
                if (args.ElementAtOrDefault(1) is not JsonArray convertIds || args.ElementAtOrDefault(3) is not JsonArray noteTypes || convertIds.Count != noteTypes.Count) throw new InvalidDataException("Invalid Zotero field conversion request.");
                for (var i = 0; i < convertIds.Count; i++) { _ = RequireField(convertIds[i]!.GetValue<int>()); RequireBodyNote(noteTypes[i]!.GetValue<int>()); }
                return null;
            default: throw new NotSupportedException("Unsupported Zotero callback: " + request.Command);
        }
    }

    public bool Commit()
    {
        ObjectDisposedException.ThrowIf(disposed, this); operationToken.ThrowIfCancellationRequested();
        if (!completed || committed) throw new InvalidOperationException("Only one successfully completed Zotero transaction can be applied.");
        if (!ReferenceEquals(original, target.Document) || target.EditorSession.DirtyVersion != version || !isCurrent())
            throw new DocumentOperationException("REVISION_CHANGED", "The document changed while Zotero was running. No Zotero changes were applied; run the operation again.");
        if (target.IsReadOnly) throw new DocumentOperationException("READ_ONLY", "The document became read-only while Zotero was running.");
        committed = true;
        if (!changed) return false;
        var before = DocumentClone.Clone(target.Document); var selection = target.EditorSession.Selection;
        try
        {
            NativeWordEditingActions.Run(target, session => { DocumentClone.Copy(staged.Document, session.Document); session.SetSelection(staged.EditorSession.Selection); });
            return true;
        }
        catch
        {
            DocumentClone.Copy(before, target.Document); target.EditorSession.RefreshLayout(); target.EditorSession.SetSelection(selection); throw;
        }
    }

    public static string GetDocumentData(Document document)
    {
        var chunks = document.Properties.CustomProperties.Select(pair => (Match: PreferenceName.Match(pair.Key), Value: pair.Value))
            .Where(item => item.Match.Success && item.Match.Groups[1].Success).OrderBy(item => int.Parse(item.Match.Groups[1].Value, CultureInfo.InvariantCulture)).Select(item => item.Value).ToArray();
        return chunks.Length > 0 ? string.Concat(chunks) : document.Properties.CustomProperties.GetValueOrDefault("ZOTERO_PREF") ?? "";
    }

    public static void SetDocumentData(Document document, string data)
    {
        if (data.Length > 2_000_000 || data.Contains('\0')) throw new ArgumentException("Zotero document data is too large or invalid.");
        System.Xml.XmlConvert.VerifyXmlChars(data);
        foreach (var key in document.Properties.CustomProperties.Keys.Where(key => PreferenceName.IsMatch(key)).ToArray()) document.Properties.CustomProperties.Remove(key);
        for (int offset = 0, index = 1; offset < data.Length; index++)
        {
            var end = Math.Min(offset + 255, data.Length); if (end < data.Length && char.IsHighSurrogate(data[end - 1])) end--;
            document.Properties.SetCustomProperty("ZOTERO_PREF_" + index.ToString(CultureInfo.InvariantCulture), data[offset..end]); offset = end;
        }
    }

    private List<Paragraph> Paragraphs()
    {
        var paragraphs = new List<Paragraph>();
        void Add(List<Block> blocks)
        {
            foreach (var block in blocks)
                if (block is ParagraphBlock paragraph) paragraphs.Add(new(paragraph, blocks, paragraphs.Count));
                else if (block is TableBlock table) foreach (var row in table.Rows) foreach (var cell in row.Cells) Add(cell.Blocks);
        }
        Add(staged.Document.Blocks); return paragraphs;
    }

    private List<Field> Fields()
    {
        var result = new List<Field>(); var stack = new Stack<(FieldStartInline Start, Paragraph First, int Index, int Offset, FieldSeparatorInline? Separator)>();
        foreach (var paragraph in Paragraphs())
        {
            var offset = 0;
            for (var i = 0; i < paragraph.Block.Inlines.Count; i++)
            {
                var inline = paragraph.Block.Inlines[i];
                if (inline is FieldStartInline start)
                {
                    if (stack.Any(item => ZoteroInstruction.IsMatch(item.Start.Instruction))) throw new NotSupportedException("Nested fields inside Zotero citations cannot be edited safely.");
                    stack.Push((start, paragraph, i, offset, null));
                }
                else if (inline is FieldSeparatorInline separator && stack.TryPop(out var separated)) stack.Push((separated.Start, separated.First, separated.Index, separated.Offset, separator));
                else if (inline is FieldEndInline end && stack.TryPop(out var closed) && ZoteroInstruction.IsMatch(closed.Start.Instruction))
                {
                    if (closed.Separator is null || !ReferenceEquals(closed.First.Container, paragraph.Container)) throw new NotSupportedException("A Zotero field has an unsupported boundary or crosses table cells.");
                    var field = new Field(closed.Start, closed.Separator, end, closed.First, paragraph, closed.Index, i, closed.Offset, offset);
                    _ = Id(field); result.Add(field);
                }
                offset += DocumentEditHelpers.GetInlineLength(inline);
            }
        }
        if (stack.Any(item => ZoteroInstruction.IsMatch(item.Start.Instruction))) throw new InvalidDataException("A Zotero field is missing its closing marker.");
        return result;
    }

    private int Id(Field field) { if (!ids.TryGetValue(field.Start, out var id)) ids.Add(field.Start, id = ids.Count + 1); return id; }
    private Field RequireField(int id) => Fields().SingleOrDefault(field => Id(field) == id) ?? throw new InvalidOperationException("The Zotero field no longer exists.");
    private JsonArray Descriptor(Field field) => new(Id(field), Code(field.Start.Instruction), 0);
    private static int Compare(TextPosition a, TextPosition b) => a.ParagraphIndex != b.ParagraphIndex ? a.ParagraphIndex.CompareTo(b.ParagraphIndex) : a.Offset.CompareTo(b.Offset);
    private static void RequireBodyNote(int noteType) { if (noteType != 0) throw new NotSupportedException("Zotero footnote and endnote citations are not supported by this integration."); }
    private static int Number(JsonArray args, int index) => args.ElementAtOrDefault(index)?.GetValue<int>() ?? 0;
    private static string Text(JsonArray args, int index)
    { var value = args.ElementAtOrDefault(index)?.GetValue<string>() ?? ""; if (value.Length > 4_000_000 || value.Contains('\0')) throw new InvalidDataException("Zotero text exceeds its supported limit."); return value; }
    private static string Code(string instruction) => Regex.Replace(instruction.Trim(), @"^(?:ADDIN\s+)?(?:ZOTERO_|CSL_)", "", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100)).Trim();

    private string FieldText(Field field)
    {
        var parts = new List<string>(); var active = false;
        foreach (var paragraph in Paragraphs().Where(paragraph => paragraph.Index >= field.First.Index && paragraph.Index <= field.Last.Index))
        {
            var text = new StringBuilder();
            foreach (var inline in paragraph.Block.Inlines)
            {
                if (ReferenceEquals(inline, field.Separator)) { active = true; continue; }
                if (ReferenceEquals(inline, field.End)) { active = false; break; }
                if (active && inline is RunInline run) text.Append(run.GetText());
            }
            parts.Add(text.ToString());
        }
        return string.Join('\n', parts);
    }

    private static List<ParagraphBlock> RichParagraphs(string text, bool rich)
    {
        if (!rich || !text.TrimStart().StartsWith("{\\rtf", StringComparison.OrdinalIgnoreCase))
            return text.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n').Select(value => { var paragraph = new ParagraphBlock(value); paragraph.Inlines.Add(new RunInline(value)); return paragraph; }).ToList();
        if (Regex.IsMatch(text, @"\\(?:object|objdata|pict|shp|bin)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100))) throw new NotSupportedException("Zotero RTF embedded objects and binary data are not supported.");
        // Keep raw Unicode intact when passing the byte-oriented RTF importer. RTF controls already in the stream remain unchanged.
        var normalized = new StringBuilder();
        foreach (var c in text) if (c <= 0x7f) normalized.Append(c); else normalized.Append("{\\uc1\\u").Append(unchecked((short)c).ToString(CultureInfo.InvariantCulture)).Append("?}");
        var imported = NativeRtfImporter.Convert(Encoding.ASCII.GetBytes(normalized.ToString().Trim()), "zotero.rtf");
        var document = NativeWordDocumentCodec.Load(imported.Bytes);
        if (document.Blocks.Any(block => block is not ParagraphBlock)) throw new NotSupportedException("Zotero RTF may contain formatted paragraphs, but not tables or embedded objects.");
        var paragraphs = document.Blocks.OfType<ParagraphBlock>().ToList();
        if (paragraphs.Any(paragraph => paragraph.FloatingObjects.Count != 0 || paragraph.Inlines.Any(inline => inline is not RunInline))) throw new NotSupportedException("Zotero RTF contains unsupported non-text content.");
        return paragraphs.Count == 0 ? [new ParagraphBlock()] : paragraphs;
    }

    private void ReplaceField(Field field, IReadOnlyList<ParagraphBlock> replacement, bool retainField)
    {
        var blocks = field.First.Container; var firstIndex = blocks.IndexOf(field.First.Block); var lastIndex = blocks.IndexOf(field.Last.Block);
        if (firstIndex < 0 || lastIndex < firstIndex || blocks.Skip(firstIndex).Take(lastIndex - firstIndex + 1).Any(block => block is not ParagraphBlock)) throw new NotSupportedException("This Zotero field crosses unsupported document structures.");
        foreach (var paragraph in blocks.Skip(firstIndex).Take(lastIndex - firstIndex + 1).OfType<ParagraphBlock>())
        {
            if (paragraph.FloatingObjects.Count > 0) throw new NotSupportedException("This Zotero field shares a paragraph with a floating object and cannot be rewritten safely.");
            var first = ReferenceEquals(paragraph, field.First.Block) ? field.StartInline : 0;
            var last = ReferenceEquals(paragraph, field.Last.Block) ? field.EndInline : paragraph.Inlines.Count - 1;
            if (paragraph.Inlines.Skip(first).Take(last - first + 1).Any(inline => inline is not RunInline && !ReferenceEquals(inline, field.Start) && !ReferenceEquals(inline, field.Separator) && !ReferenceEquals(inline, field.End)))
                throw new NotSupportedException("This Zotero field contains a revision, control, bookmark or embedded object that cannot be replaced safely.");
        }
        var prefix = field.First.Block.Inlines.Take(field.StartInline).ToArray(); var suffix = field.Last.Block.Inlines.Skip(field.EndInline + 1).ToArray();
        var output = new List<Block>();
        for (var index = 0; index < replacement.Count; index++)
        {
            var template = index == replacement.Count - 1 && index > 0 ? field.Last.Block : field.First.Block;
            var paragraph = (ParagraphBlock)DocumentClone.CloneBlock(template); paragraph.Inlines.Clear(); paragraph.Text = "";
            if (index > 0) paragraph.FloatingObjects.Clear();
            if (index == 0) { paragraph.Inlines.AddRange(prefix); if (retainField) { paragraph.Inlines.Add(field.Start); paragraph.Inlines.Add(field.Separator); } }
            paragraph.Inlines.AddRange(replacement[index].Inlines.Select(DocumentClone.CloneInline));
            if (index == replacement.Count - 1) { if (retainField) paragraph.Inlines.Add(field.End); paragraph.Inlines.AddRange(suffix); }
            if ((index != 0 || prefix.Length == 0) && (index != replacement.Count - 1 || suffix.Length == 0)) ApplyParagraphFormat(paragraph.Properties, replacement[index].Properties);
            if (retainField && Code(field.Start.Instruction).StartsWith("BIBL", StringComparison.OrdinalIgnoreCase) && staged.Document.Styles.ParagraphStyles.ContainsKey("Bibliography")) paragraph.StyleId = "Bibliography";
            paragraph.Text = DocumentEditHelpers.GetParagraphText(paragraph); output.Add(paragraph);
        }
        blocks.RemoveRange(firstIndex, lastIndex - firstIndex + 1); blocks.InsertRange(firstIndex, output); changed = true;
        staged.EditorSession.RefreshLayout();
    }

    private static void ApplyParagraphFormat(ParagraphProperties target, ParagraphProperties source)
    {
        target.Alignment = source.Alignment ?? target.Alignment; target.IndentLeft = source.IndentLeft ?? target.IndentLeft;
        target.IndentRight = source.IndentRight ?? target.IndentRight; target.FirstLineIndent = source.FirstLineIndent ?? target.FirstLineIndent;
        target.SpacingBefore = source.SpacingBefore ?? target.SpacingBefore; target.SpacingAfter = source.SpacingAfter ?? target.SpacingAfter;
        target.LineSpacing = source.LineSpacing ?? target.LineSpacing; target.LineSpacingRule = source.LineSpacingRule ?? target.LineSpacingRule;
        if (source.TabStops.Count > 0) { target.TabStops.Clear(); target.TabStops.AddRange(source.TabStops); }
    }

    private void SetBibliographyStyle(JsonArray args)
    {
        // Zotero reports twips for indent/spacing values. Apply them to bibliography result paragraphs only.
        var firstLine = Number(args, 1) / 15f; var body = Number(args, 2) / 15f; var line = Number(args, 3); var after = Number(args, 4) / 15f;
        if (Math.Abs(firstLine) > 10_000 || Math.Abs(body) > 10_000 || line is < 0 or > 150_000 || after is < 0 or > 10_000) throw new InvalidDataException("Zotero bibliography spacing is outside the supported range.");
        if (args.ElementAtOrDefault(5) is not JsonArray tabs || tabs.Count > 100 || Number(args, 6) != tabs.Count) throw new InvalidDataException("Invalid Zotero bibliography tab stops.");
        var style = new ParagraphStyleDefinition("Bibliography") { Name = "Bibliography", BasedOnId = "Normal" };
        style.ParagraphProperties.IndentLeft = body; style.ParagraphProperties.FirstLineIndent = firstLine;
        style.ParagraphProperties.SpacingAfter = after;
        if (line > 0) { style.ParagraphProperties.LineSpacing = line; style.ParagraphProperties.LineSpacingRule = DocLineSpacingRule.Exactly; }
        foreach (var tab in tabs)
        {
            var indent = tab!.GetValue<int>(); if (indent is < 0 or > 150_000) throw new InvalidDataException("Invalid Zotero bibliography tab position.");
            style.ParagraphProperties.TabStops.Add(new TabStopDefinition(indent / 15f));
        }
        staged.Document.Styles.ParagraphStyles["Bibliography"] = style; changed = true;
        foreach (var field in Fields().Where(field => Code(field.Start.Instruction).StartsWith("BIBL", StringComparison.OrdinalIgnoreCase)))
            foreach (var paragraph in Paragraphs().Where(paragraph => paragraph.Index >= field.First.Index && paragraph.Index <= field.Last.Index))
            { paragraph.Block.StyleId = "Bibliography"; paragraph.Block.Properties.IndentLeft = body; paragraph.Block.Properties.FirstLineIndent = firstLine; paragraph.Block.Properties.SpacingAfter = after; if (line > 0) { paragraph.Block.Properties.LineSpacing = line; paragraph.Block.Properties.LineSpacingRule = DocLineSpacingRule.Exactly; } }
    }

    public void Dispose() { if (disposed) return; disposed = true; staged.Dispose(); }
}
