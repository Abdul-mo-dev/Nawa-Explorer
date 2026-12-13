using ProEdit.Controls.Skia;
using ProEdit.Documents;
using ProEdit.Editing;
using ProEdit.Primitives;

namespace Nawa.Documents;

/// <summary>Native Word commands grouped in the same undo history as typing.</summary>
public static class NativeWordEditingActions
{
    private sealed class Mutation(Action<IEditorMutableSession> action) : IEditorUndoableCommand
    { public bool IsUndoable => true; public void Execute(IEditorMutableSession session) { action(session); session.RefreshLayout(); } }
    public static void Run(ProEditDocumentHost host, Action<IEditorMutableSession> action)
    {
        ArgumentNullException.ThrowIfNull(host); ArgumentNullException.ThrowIfNull(action);
        if (host.IsReadOnly) throw new DocumentOperationException("READ_ONLY", "This document is read-only.");
        host.Commands.Dispatch(new Mutation(action), host.EditorSession);
    }
    public static void ApplyParagraphStyle(ProEditDocumentHost host, string styleId)
    {
        if (!NativeWordStyles.Names.Contains(styleId, StringComparer.Ordinal) && !host.Document.Styles.ParagraphStyles.ContainsKey(styleId)) throw new ArgumentException("Choose an available paragraph style.");
        Run(host, session =>
        {
            if (!session.Document.Styles.ParagraphStyles.ContainsKey(styleId))
            {
                var template = new ArchivePackage(new WordDocumentFormat().Create("Styles", "")); NativeWordStyles.AddTo(template);
                var builtIn = NativeWordDocumentCodec.Load(template.Build()).Styles;
                foreach (var id in new[] { "Normal", styleId }) if (!session.Document.Styles.ParagraphStyles.ContainsKey(id)) session.Document.Styles.ParagraphStyles[id] = builtIn.ParagraphStyles[id];
            }
            if (!host.CommandRouter.ExecuteAsync(EditorHomeCommandIds.Styles.Apply, styleId, recordHistory: false).GetAwaiter().GetResult()) throw new InvalidOperationException("Select a document paragraph to apply this style.");
        });
    }
    public static void AddComment(ProEditDocumentHost host, string text, int? replyTo = null)
    {
        ValidateText(text, 64_000, false);
        if (replyTo is { } id && !host.Document.Comments.ContainsKey(id)) throw new ArgumentException("The selected comment no longer exists.");
        Run(host, session =>
        {
            var before = session.Document.Comments.Keys.ToHashSet();
            var command = replyTo is null ? EditorReviewCommandIds.Comments.NewComment : EditorReviewCommandIds.Comments.ReplyComment;
            if (!host.CommandRouter.ExecuteAsync(command, replyTo, recordHistory: false).GetAwaiter().GetResult()) throw new InvalidOperationException("Select document text or an existing comment first.");
            var comment = session.Document.Comments.Values.Single(item => !before.Contains(item.Id));
            SetCommentText(comment, text);
        });
    }
    public static void EditComment(ProEditDocumentHost host, int id, string text)
    {
        ValidateText(text, 64_000, false);
        if (!host.Document.Comments.ContainsKey(id)) throw new ArgumentException("The selected comment no longer exists.");
        Run(host, session => SetCommentText(session.Document.Comments[id], text));
    }
    public static void ResolveComment(ProEditDocumentHost host, int id) => CommentAction(host, id, EditorReviewCommandIds.Comments.ResolveComment);
    public static void DeleteComment(ProEditDocumentHost host, int id) => CommentAction(host, id, EditorReviewCommandIds.Comments.DeleteComment);
    private static void CommentAction(ProEditDocumentHost host, int id, string command)
    {
        if (!host.Document.Comments.ContainsKey(id)) throw new ArgumentException("The selected comment no longer exists.");
        Run(host, _ => { if (!host.CommandRouter.ExecuteAsync(command, id, recordHistory: false).GetAwaiter().GetResult()) throw new InvalidOperationException("The comment action could not be applied."); });
    }
    private static void SetCommentText(CommentDefinition comment, string text)
    { comment.Blocks.Clear(); foreach (var line in text.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n')) { var paragraph = new ParagraphBlock(line); paragraph.Inlines.Add(new RunInline(line)); comment.Blocks.Add(paragraph); } }
    public static string CommentText(CommentDefinition comment) => string.Join("\n", comment.Blocks.OfType<ParagraphBlock>().Select(paragraph => paragraph.Text));

    public static void SetTableCells(ProEditDocumentHost host, DocColor? shading, bool applyShading, BorderLine? border, bool applyBorders)
    {
        var ranges = host.EditorSession.TableSelections.Select(range => range.Normalize()).ToArray();
        if (ranges.Length == 0) throw new ArgumentException("Place the caret in a table cell or select a table region first.");
        if (border is not null && (!float.IsFinite(border.Thickness) || border.Thickness < 0 || border.Thickness > 20)) throw new ArgumentException("Choose a border width between 0 and 20 points.");
        Run(host, _ =>
        {
            foreach (var range in ranges) for (var rowIndex = range.RowStart; rowIndex <= range.RowEnd && rowIndex < range.Table.Rows.Count; rowIndex++)
            {
                var row = range.Table.Rows[rowIndex]; var column = row.Properties.GridBefore ?? 0;
                foreach (var cell in row.Cells)
                {
                    var end = column + Math.Max(1, cell.ColumnSpan) - 1;
                    if (end >= range.ColumnStart && column <= range.ColumnEnd)
                    {
                        if (applyShading) cell.Properties.ShadingColor = shading;
                        if (applyBorders) { cell.Properties.Borders.Top = border?.Clone(); cell.Properties.Borders.Bottom = border?.Clone(); cell.Properties.Borders.Left = border?.Clone(); cell.Properties.Borders.Right = border?.Clone(); }
                    }
                    column = end + 1;
                }
            }
        });
    }
    public static IEnumerable<ParagraphBlock> Paragraphs(Document document)
    {
        foreach (var paragraph in Paragraphs(document.Blocks)) yield return paragraph;
        foreach (var section in document.Sections) foreach (var story in new[] { section.Header, section.Footer, section.FirstHeader, section.FirstFooter, section.EvenHeader, section.EvenFooter }) foreach (var paragraph in Paragraphs(story.Blocks)) yield return paragraph;
        foreach (var note in document.Footnotes.Values) foreach (var paragraph in Paragraphs(note.Blocks)) yield return paragraph;
        foreach (var note in document.Endnotes.Values) foreach (var paragraph in Paragraphs(note.Blocks)) yield return paragraph;
    }
    private static IEnumerable<ParagraphBlock> Paragraphs(IEnumerable<Block> blocks)
    {
        foreach (var block in blocks)
        {
            if (block is ParagraphBlock paragraph)
            {
                yield return paragraph;
                foreach (var shape in paragraph.Inlines.OfType<ShapeInline>().Concat(paragraph.FloatingObjects.Select(value => value.Content).OfType<ShapeInline>()))
                    if (shape.TextBox is { } textBox) foreach (var nested in Paragraphs(textBox.Blocks)) yield return nested;
            }
            else if (block is TableBlock table) foreach (var row in table.Rows) foreach (var cell in row.Cells) foreach (var nested in Paragraphs(cell.Blocks)) yield return nested;
        }
    }
    public static IReadOnlyList<ImageInline> Images(Document document) => Paragraphs(document).SelectMany(paragraph => paragraph.Inlines.OfType<ImageInline>().Concat(paragraph.FloatingObjects.Select(value => value.Content).OfType<ImageInline>())).ToArray();
    public static void SetImage(ProEditDocumentHost host, Guid id, float width, float height, float rotation, ImageCrop crop)
    {
        if (!float.IsFinite(width) || !float.IsFinite(height) || width is <= 0 or > 10_000 || height is <= 0 or > 10_000 || !float.IsFinite(rotation)) throw new ArgumentException("Choose finite positive picture dimensions up to 10,000 document pixels.");
        if (new[] { crop.Left, crop.Top, crop.Right, crop.Bottom }.Any(value => !float.IsFinite(value) || value < 0 || value >= 1) || crop.Left + crop.Right >= 1 || crop.Top + crop.Bottom >= 1) throw new ArgumentException("Cropping must leave part of the picture visible on both axes.");
        var image = Images(host.Document).SingleOrDefault(value => value.Id == id) ?? throw new ArgumentException("The picture no longer exists.");
        Run(host, _ => { image.Width = width; image.Height = height; image.Rotation = rotation % 360; image.Crop = crop.Clone(); });
    }
    public static IReadOnlyList<EquationInline> Equations(Document document) => Paragraphs(document).SelectMany(paragraph => paragraph.Inlines.OfType<EquationInline>()).ToArray();
    public static void SetEquation(ProEditDocumentHost host, MathElement root, EquationInline? existing = null)
    {
        ArgumentNullException.ThrowIfNull(root);
        if (existing is not null && !Equations(host.Document).Any(value => ReferenceEquals(value, existing))) throw new ArgumentException("The equation changed while its editor was open.");
        ValidateEquation(root);
        // Clone the edited model, so the dialog cannot mutate the saved equation afterward.
        var clone = (EquationInline)DocumentClone.CloneInline(new EquationInline(root));
        foreach (var element in EquationElements(clone.Root)) if (element is MathNary nary) nary.OperatorChar = OperatorCharacter(nary.OperatorChar);
        Run(host, session => { if (existing is null) session.InsertEquation(clone.Root); else existing.Root = clone.Root; });
    }
    private static string OperatorCharacter(string value) => value.Trim().ToUpperInvariant() switch { "" or "SUM" or "\\SUM" => "∑", "PROD" or "\\PROD" => "∏", "INT" or "\\INT" => "∫", _ => value };
    private static IEnumerable<MathElement> EquationElements(MathElement root)
    {
        var pending = new Stack<(MathElement Element, int Depth)>(); pending.Push((root, 0)); var seen = new HashSet<MathElement>(ReferenceEqualityComparer.Instance);
        while (pending.TryPop(out var current))
        {
            if (current.Depth > 64 || !seen.Add(current.Element) || seen.Count > 500) throw new ArgumentException("Use at most 500 distinct equation elements and 64 nesting levels.");
            yield return current.Element;
            IEnumerable<MathElement> children = current.Element switch
            {
                MathRow row => row.Elements, MathFunction function => [function.Name, function.Argument], MathFraction fraction => [fraction.Numerator, fraction.Denominator],
                MathAccent accent => [accent.Base], MathDelimiter delimiter => [delimiter.Body], MathBar bar => [bar.Base], MathBoxElement box => [box.Base], MathBorderBox border => [border.Base],
                MathNary nary => new MathElement?[] {nary.Base, nary.Subscript, nary.Superscript }.OfType<MathElement>(), MathMatrix matrix => matrix.Rows.SelectMany(row => row), MathLimit limit => [limit.Base, limit.Limit],
                MathScript script => new MathElement?[] {script.Base, script.Subscript, script.Superscript }.OfType<MathElement>(), MathPreScript prescript => new MathElement?[] {prescript.Base, prescript.Subscript, prescript.Superscript }.OfType<MathElement>(),
                MathRadical radical => new MathElement?[] {radical.Radicand, radical.Degree }.OfType<MathElement>(), MathGroupCharacter group => [group.Base], MathPhantom phantom => [phantom.Base], _ => []
            };
            foreach (var child in children) if (child is not null) pending.Push((child, current.Depth + 1));
        }
    }
    private static void ValidateEquation(MathElement root)
    {
        if (root is MathRow { Elements.Count: 0 } || root is MathRun { Text.Length: 0 }) throw new ArgumentException("Add equation content before applying an empty equation.");
        void Character(string? value) { if (value is { Length: > 0 } && value.EnumerateRunes().Count() != 1) throw new ArgumentException("Equation operator, accent and delimiter fields each accept one Unicode symbol."); }
        foreach (var element in EquationElements(root)) switch (element)
        {
            case MathRun run: ValidateText(run.Text, 4096, true); break;
            case MathNary nary: Character(OperatorCharacter(nary.OperatorChar)); break;
            case MathAccent accent: Character(accent.AccentChar); break;
            case MathDelimiter delimiter: Character(delimiter.BeginChar); Character(delimiter.EndChar); Character(delimiter.SeparatorChar); break;
            case MathGroupCharacter group: Character(group.Character); break;
            case MathMatrix matrix when matrix.Rows.Count > 20 || matrix.Rows.Any(row => row.Count > 20): throw new ArgumentException("Equation matrices support up to 20 rows and columns.");
        }
    }
    public static IReadOnlyList<ContentControlProperties> ContentControls(Document document)
    {
        var controls = new List<ContentControlProperties>();
        void Blocks(IEnumerable<Block> blocks)
        {
            foreach (var block in blocks)
            {
                if (block is ContentControlStartBlock start) controls.Add(start.Properties);
                if (block is ParagraphBlock paragraph) controls.AddRange(paragraph.Inlines.OfType<ContentControlStartInline>().Select(inline => inline.Properties));
                if (block is TableBlock table) foreach (var row in table.Rows)
                { if (row.ContentControl is { } rowControl) controls.Add(rowControl); foreach (var cell in row.Cells) { if (cell.ContentControl is { } cellControl) controls.Add(cellControl); Blocks(cell.Blocks); } }
            }
        }
        Blocks(document.Blocks); foreach (var section in document.Sections) foreach (var story in new[] { section.Header, section.Footer, section.FirstHeader, section.FirstFooter, section.EvenHeader, section.EvenFooter }) Blocks(story.Blocks);
        return controls.Distinct().ToArray();
    }
    public static void InsertContentControl(ProEditDocumentHost host, ContentControlProperties properties, string text)
    {
        ValidateText(text, 32767, true); ValidateControl(properties);
        var copy = properties.Clone(); copy.Id = checked(Math.Max(0, ContentControls(host.Document).Select(control => control.Id ?? 0).DefaultIfEmpty().Max()) + 1); copy.Kind = ContentControlKind.Run;
        Run(host, session => session.InsertInlines([new ContentControlStartInline(copy), new RunInline(text), new ContentControlEndInline(copy.Id)]));
    }
    public static void UpdateContentControl(ProEditDocumentHost host, int id, ContentControlProperties properties)
    {
        ValidateControl(properties); var target = ContentControls(host.Document).SingleOrDefault(control => control.Id == id) ?? throw new ArgumentException("The content control no longer exists.");
        Run(host, _ =>
        {
            target.Alias = properties.Alias; target.Tag = properties.Tag; target.Lock = properties.Lock; target.DataType = properties.DataType;
            target.IsChecked = properties.IsChecked; target.DateFormat = properties.DateFormat; target.FullDate = properties.FullDate; target.SelectedValue = properties.SelectedValue;
            target.Items.Clear(); target.Items.AddRange(properties.Items.Select(item => item.Clone()));
        });
    }
    private static void ValidateControl(ContentControlProperties properties)
    {
        ValidateText(properties.Alias ?? "", 256, true); ValidateText(properties.Tag ?? "", 256, true);
        if (properties.Items.Count > 100 || properties.Items.Any(item => (item.Value?.Length ?? 0) > 256 || (item.DisplayText?.Length ?? 0) > 256)) throw new ArgumentException("Use at most 100 content-control choices of 256 characters.");
        if (properties.FullDate is { Length: > 0 } date && !DateTimeOffset.TryParse(date, out _)) throw new ArgumentException("Choose a valid content-control date.");
    }
    private static void ValidateText(string text, int limit, bool emptyAllowed)
    { if (text.Length > limit || text.Contains('\0') || !emptyAllowed && string.IsNullOrWhiteSpace(text)) throw new ArgumentException($"Enter {(emptyAllowed ? "at most" : "between 1 and")} {limit:N0} text characters."); }
}
