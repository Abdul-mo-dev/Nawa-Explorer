using System.Text.Json.Nodes;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using AvaloniaRichEditor.Controls;
using AvaloniaRichEditor.Documents;
using Nawa.Documents;
using Nawa.Presentation.Infrastructure;
using RichRun = AvaloniaRichEditor.Documents.Run;
using RichParagraph = AvaloniaRichEditor.Documents.Paragraph;

namespace Nawa.Desktop.Views;

public sealed partial class SlideEditorView
{
    private RichEditor? slideTextEditor;
    private Border? slideTextFrame;
    private JsonArray originalTextParagraphs = [];
    private string editingSlide = "", editingShape = "", originalRichJson = "", previousRichText = "";
    private long editingRevision = -1;
    private int editingRow = -1, editingColumn = -1;
    private bool synchronizingRichText;
    private readonly List<TextOrigin> textOrigins = [];
    private readonly Dictionary<string, TextOrigin[]> originHistory = new(StringComparer.Ordinal);
    private sealed record TextOrigin(int Paragraph, int Run, JsonObject Style);
    private string RichDraftKey => "slides.rich." + editingSlide + "." + editingShape + (editingRow < 0 ? "" : "." + editingRow + "." + editingColumn);

    private Task BeginShapeTextAsync() => BeginTextAtAsync(Shape?.Text("kind") == "table" ? selectedTableRow : -1, Shape?.Text("kind") == "table" ? selectedTableColumn : -1);
    private async Task BeginTextAtAsync(int row, int column)
    {
        if (!HasTextShape || !vm.CanSave) return;
        if (slideTextEditor is not null && editingSlide == selectedSlide && editingShape == selectedShape && editingRow == row && editingColumn == column) { slideTextEditor.FocusEditor(); return; }
        var slide = selectedSlide; var shapeId = selectedShape;
        EndShapeText();
        if (vm.HasLocalDraft) { await vm.ApplyDraftsAsync(); await Reload(); }
        if (!attached || selectedSlide != slide || selectedShape != shapeId) return;
        var revision = vm.Revision;
        var bytes = await vm.ReadBytesAsync(); var paragraphs = row >= 0 ? PresentationRichText.ReadTableCell(bytes, slide, shapeId, row, column) : PresentationRichText.Read(bytes, slide, shapeId);
        if (!attached || selectedSlide != slide || selectedShape != shapeId || revision != vm.Revision || Shape is not { } shape) return;
        originalTextParagraphs = paragraphs; editingSlide = slide; editingShape = shapeId; editingRevision = revision; editingRow = row; editingColumn = column;
        var rich = new RichEditor { Name = "NawaSlideTextEditor", AllowImages = false, AllowTables = false, AllowLocalFileImages = false,
            AllowRemoteImagesOnPaste = false, AllowRichPaste = true, ShowFormattingMenu = true, PageMargin = new(0),
            CanvasBackground = Brushes.Transparent, DefaultForeground = Brushes.Black, DefaultFontFamily = "Arial", DefaultFontSize = 24,
            FlowDirection = paragraphs.Objects().Any(p => p.Bool("rtl")) ? FlowDirection.RightToLeft : FlowDirection.LeftToRight };
        var document = new FlowDocument(); textOrigins.Clear(); originHistory.Clear();
        foreach (var value in paragraphs.Objects())
        {
            var paragraph = new RichParagraph
            {
                TextAlignment = Alignment(value.Text("alignment", "l")),
                ListType = value.Text("list") switch { "number" => ListKind.Ordered, "bullet" => ListKind.Bullet, _ => ListKind.None },
                ListMarker = Enum.TryParse<ListMarkerStyle>(value.Text("marker"), out var marker) ? marker : ListMarkerStyle.Default,
                ListLevel = (int)value.Number("listLevel"), MarginTop = value.Number("spaceBefore") * 96 / 72,
                MarginBottom = value.Number("spaceAfter") * 96 / 72, LineSpacing = value.Number("linePercent", 1.15),
                Indent = value.Number("marginLeft"), MarginRight = value.Number("marginRight")
            };
            foreach (var part in value["runs"].Objects())
            {
                var run = new RichRun { Text = part.Text("text"), FontFamily = part.Text("fontFamily", "Arial"), FontSize = part.Number("fontSize", 24),
                    FontWeight = part.Bool("bold") ? FontWeight.Bold : FontWeight.Normal, FontStyle = part.Bool("italic") ? FontStyle.Italic : FontStyle.Normal,
                    Foreground = Brush.Parse(part.Text("color", "#000000")), Background = Brush.Parse(part.Text("highlight", "transparent")), NavigateUri = part.Text("hyperlink") };
                if (part.Bool("underline") || part.Bool("strike"))
                {
                    var decorations = new TextDecorationCollection();
                    if (part.Bool("underline")) decorations.Add(new TextDecoration { Location = TextDecorationLocation.Underline });
                    if (part.Bool("strike")) decorations.Add(new TextDecoration { Location = TextDecorationLocation.Strikethrough });
                    run.TextDecorations = decorations;
                }
                paragraph.Inlines.Add(run);
                var origin = new TextOrigin((int)part.Number("sourceParagraph", -1), (int)part.Number("sourceRun", -1), part.Copy());
                foreach (var unused in run.Text) textOrigins.Add(origin);
            }
            if (document.Blocks.Count > 0) textOrigins.Insert(textOrigins.Count - paragraph.Inlines.OfType<RichRun>().Sum(r => r.Text?.Length ?? 0), new TextOrigin((int)value.Number("sourceParagraph"), -1, new JsonObject()));
            document.Blocks.Add(paragraph);
        }
        synchronizingRichText = true; rich.Document = document; slideTextEditor = rich; rich.MarkSaved();
        previousRichText = RichPlainText(); originalRichJson = rich.ToJson(); originHistory[originalRichJson] = textOrigins.ToArray(); synchronizingRichText = false;
        var target = row >= 0 ? TableCellBounds(shape, row, column) : ObjectBounds(shape);
        var textStyle = row >= 0 ? shape["tableCells"]?[row]?[column]?.AsObject() ?? shape : shape;
        var left = target.X + textStyle.Number("insetLeft", 9.6); var top = target.Y + textStyle.Number("insetTop", 4.8);
        var width = Math.Max(24, target.Width - textStyle.Number("insetLeft", 9.6) - textStyle.Number("insetRight", 9.6));
        var height = Math.Max(24, target.Height - textStyle.Number("insetTop", 4.8) - textStyle.Number("insetBottom", 4.8));
        if (row >= 0 && Math.Abs(shape.Number("rotation")) > .001)
        {
            var center = ObjectBounds(shape).Center; var point = new Point(left + width / 2, top + height / 2); var radians = shape.Number("rotation") * Math.PI / 180;
            left = center.X + (point.X - center.X) * Math.Cos(radians) - (point.Y - center.Y) * Math.Sin(radians) - width / 2;
            top = center.Y + (point.X - center.X) * Math.Sin(radians) + (point.Y - center.Y) * Math.Cos(radians) - height / 2;
        }
        slideTextFrame = new Border { Name = "NawaSlideTextFrame", Child = rich, Width = width, Height = height, BorderThickness = new(1), BorderBrush = Brush.Parse("#E06446"), Background = Brushes.Transparent,
            RenderTransform = new RotateTransform(shape.Number("rotation") + textStyle.Number("textRotation")), RenderTransformOrigin = new RelativePoint(.5, .5, RelativeUnit.Relative) };
        Canvas.SetLeft(slideTextFrame, left); Canvas.SetTop(slideTextFrame, top); surface.Children.Add(slideTextFrame);
        AutomationProperties.SetName(rich, L("Edit text on slide", "スライド上のテキストを編集", "تحرير النص على الشريحة"));
        rich.TextChanged += (_, _) => RichTextChanged();
        rich.SelectionChanged += (_, _) => RefreshRibbonSelection();
        rich.AddHandler(KeyDownEvent, async (_, args) =>
        {
            if (args.Key == Key.Escape) { args.Handled = true; EndShapeText(); surface.Focus(); }
            else if (args.Key == Key.Enter && args.KeyModifiers.HasFlag(KeyModifiers.Control)) { args.Handled = true; EndShapeText(); if (vm.HasLocalDraft) await Guard(vm.ApplyDraftsAsync); surface.Focus(); }
            else if (args.Key == Key.Tab && editingRow >= 0) { args.Handled = true; await Guard(() => MoveTableCaret(args.KeyModifiers.HasFlag(KeyModifiers.Shift) ? -1 : 1)); }
        }, RoutingStrategies.Tunnel);
        vm.NativeHistoryAsync = RichHistoryAsync; vm.RefreshNativeHistory(rich.CanUndo, rich.CanRedo);
        Render(); rich.FocusDocumentEnd(); RefreshRibbonSelection();
    }
    private string RichPlainText() => slideTextEditor?.Document is { } document ? string.Join('\n', document.Blocks.OfType<RichParagraph>().Select(p => string.Concat(p.Inlines.OfType<RichRun>().Select(r => r.Text)))) : "";
    private void RichTextChanged()
    {
        if (synchronizingRichText || slideTextEditor is not { } rich) return;
        try
        {
            var text = RichPlainText(); var json = rich.ToJson();
            if (originHistory.TryGetValue(json, out var restored)) { textOrigins.Clear(); textOrigins.AddRange(restored); }
            else
            {
                var prefix = 0; while (prefix < previousRichText.Length && prefix < text.Length && previousRichText[prefix] == text[prefix]) prefix++;
                var suffix = 0; while (suffix < previousRichText.Length - prefix && suffix < text.Length - prefix && previousRichText[^(suffix + 1)] == text[^(suffix + 1)]) suffix++;
                var before = textOrigins.Take(prefix).ToArray(); var after = suffix == 0 ? [] : textOrigins.TakeLast(suffix).ToArray();
                var inherited = prefix > 0 && prefix - 1 < textOrigins.Count ? textOrigins[prefix - 1] : textOrigins.FirstOrDefault() ?? new TextOrigin(0, -1, new JsonObject());
                // Newly typed characters next to a live field are ordinary text.
                // Preserve the original field's lineage only for its own unchanged
                // characters; otherwise typing after a slide number would be
                // misidentified as replacing that protected field when saving.
                if (inherited.Style.Bool("field")) inherited = new TextOrigin(inherited.Paragraph, -1, new JsonObject());
                textOrigins.Clear(); textOrigins.AddRange(before); textOrigins.AddRange(Enumerable.Repeat(inherited, Math.Max(0, text.Length - prefix - suffix))); textOrigins.AddRange(after);
                if (originHistory.Count >= 128) originHistory.Remove(originHistory.Keys.First(key => key != originalRichJson));
                originHistory[json] = textOrigins.ToArray();
            }
            previousRichText = text;
            if (json == originalRichJson) vm.RemovePendingOperation(RichDraftKey);
            else vm.StageOperation(RichDraftKey, editingRow >= 0 ? "set_table_rich_text" : "set_rich_text", new() { ["slideId"] = editingSlide, ["shapeId"] = editingShape, ["row"] = editingRow, ["column"] = editingColumn, ["paragraphs"] = ExportRichParagraphs() });
            vm.RefreshNativeHistory(rich.CanUndo, rich.CanRedo); RefreshRibbonSelection();
        }
        catch (Exception error) { vm.ReportError(error); }
    }
    private JsonArray ExportRichParagraphs()
    {
        var result = new JsonArray(); var offset = 0;
        foreach (var paragraph in slideTextEditor?.Document?.Blocks.OfType<RichParagraph>() ?? [])
        {
            var sourceIndex = offset < textOrigins.Count ? textOrigins[offset].Paragraph : Math.Min(result.Count, originalTextParagraphs.Count - 1);
            var baseline = sourceIndex >= 0 && sourceIndex < originalTextParagraphs.Count ? originalTextParagraphs[sourceIndex]?.AsObject() : null;
            var value = new JsonObject { ["sourceParagraph"] = sourceIndex, ["base"] = baseline?.Copy(), ["alignment"] = Alignment(paragraph.TextAlignment),
                ["list"] = paragraph.ListType == ListKind.Ordered ? "number" : paragraph.ListType == ListKind.Bullet ? "bullet" : "none", ["listLevel"] = paragraph.ListLevel, ["marker"] = paragraph.ListMarker.ToString(),
                ["spaceBefore"] = paragraph.MarginTop * 72 / 96, ["spaceAfter"] = paragraph.MarginBottom * 72 / 96, ["marginLeft"] = paragraph.Indent, ["marginRight"] = paragraph.MarginRight, ["linePercent"] = paragraph.LineSpacing };
            var runs = new JsonArray();
            foreach (var run in paragraph.Inlines.OfType<RichRun>())
            {
                var start = 0; var runText = run.Text ?? "";
                do
                {
                    var origin = offset < textOrigins.Count ? textOrigins[offset] : new TextOrigin(sourceIndex, -1, new JsonObject());
                    var length = 0;
                    while (start + length < runText.Length && (offset + length >= textOrigins.Count || textOrigins[offset + length] == origin)) length++;
                    if (length == 0 && start < runText.Length) length = 1;
                    runs.Add(new JsonObject { ["text"] = runText.Substring(start, length), ["sourceParagraph"] = origin.Paragraph, ["sourceRun"] = origin.Run, ["base"] = origin.Style.Copy(),
                        ["fontFamily"] = run.FontFamily ?? slideTextEditor!.DefaultFontFamily.ToString(), ["fontSize"] = run.FontSize,
                        ["bold"] = run.FontWeight == FontWeight.Bold, ["italic"] = run.FontStyle == FontStyle.Italic,
                        ["underline"] = run.TextDecorations?.Any(d => d.Location == TextDecorationLocation.Underline) == true,
                        ["strike"] = run.TextDecorations?.Any(d => d.Location == TextDecorationLocation.Strikethrough) == true,
                        ["color"] = run.Foreground is ISolidColorBrush color ? $"#{color.Color.R:X2}{color.Color.G:X2}{color.Color.B:X2}" : "#000000",
                        ["highlight"] = run.Background is ISolidColorBrush background && background.Color.A > 0 ? $"#{background.Color.R:X2}{background.Color.G:X2}{background.Color.B:X2}" : "transparent", ["hyperlink"] = run.NavigateUri ?? "" });
                    start += length; offset += length;
                } while (start < runText.Length);
            }
            value["runs"] = runs; result.Add(value); offset++;
        }
        return result;
    }
    private static void ApplyRichPreview(JsonObject target, JsonObject pending)
    {
        var paragraphs = new JsonArray(); var ordinal = 1;
        foreach (var draft in pending["paragraphs"].Objects())
        {
            var paragraph = (draft["base"] as JsonObject)?.Copy() ?? new JsonObject();
            foreach (var (key, value) in draft) if (key is not ("base" or "runs" or "sourceParagraph")) paragraph[key] = value?.DeepClone();
            var runs = draft["runs"]?.DeepClone() as JsonArray ?? [];
            if (draft.Text("list") is "number" or "bullet")
            {
                var marker = draft.Text("list") == "number" ? (ordinal++).ToString(System.Globalization.CultureInfo.InvariantCulture) + ". " : draft.Text("marker") switch { "Circle" => "◦ ", "Square" => "▪ ", "Dash" => "– ", _ => "• " };
                var first = runs.FirstOrDefault() as JsonObject; var prefix = first?.Copy() ?? new JsonObject(); prefix["text"] = marker; runs.Insert(0, prefix);
            }
            else ordinal = 1;
            paragraph["runs"] = runs; paragraph["text"] = string.Concat(runs.Objects().Select(r => r.Text("text"))); paragraphs.Add(paragraph);
        }
        target["paragraphs"] = paragraphs; target["text"] = string.Join('\n', paragraphs.Objects().Select(p => p.Text("text")));
    }
    private Task<bool> RichHistoryAsync(bool redo)
    {
        if (slideTextEditor is not { } rich) return Task.FromResult(false);
        if (redo ? rich.CanRedo : rich.CanUndo) { if (redo) rich.Redo(); else rich.Undo(); RichTextChanged(); return Task.FromResult(true); }
        return Task.FromResult(false);
    }
    private void EndShapeText(bool cancel = false, bool stage = true)
    {
        if (slideTextEditor is null) return;
        if (cancel) vm.RemovePendingOperation(RichDraftKey); else if (stage) RichTextChanged();
        if (slideTextFrame is not null) surface.Children.Remove(slideTextFrame);
        slideTextEditor = null; slideTextFrame = null; editingSlide = editingShape = ""; editingRevision = -1; editingRow = editingColumn = -1; textOrigins.Clear(); originHistory.Clear();
        vm.NativeHistoryAsync = null; vm.RefreshNativeHistory(false, false); Render(); RefreshRibbonSelection();
    }
    private static TextAlignment Alignment(string value) => value switch { "ctr" => TextAlignment.Center, "r" => TextAlignment.Right, "just" or "dist" => TextAlignment.Justify, _ => TextAlignment.Left };
    private static string Alignment(TextAlignment value) => value switch { TextAlignment.Center => "ctr", TextAlignment.Right => "r", TextAlignment.Justify => "just", _ => "l" };
    private async Task FormatText(string property, object value)
    {
        if (slideTextEditor is null && property == "formatPainter") await BeginShapeTextAsync();
        if (slideTextEditor is not { } rich)
        {
            var key = property switch { "bullet" or "number" => "list", "indent" => "indentDelta", "lineSpacing" => "linePercent", _ => property };
            if (property is "bullet" or "number") { var list = property == "bullet" ? "bullet" : "number"; value = TextParagraphs.Length > 0 && TextParagraphs.All(p => p.Text("list", "none") == list) ? "none" : list; }
            var arguments = new JsonObject { [key] = JsonValue.Create(value) };
            if (Shape?.Text("kind") == "table") await TableCommand("format_cell", arguments); else await SelectedShapeCommand("format_shape", arguments); return;
        }
        switch (property)
        {
            case "bold": rich.ToggleBold(); break;
            case "italic": rich.ToggleItalic(); break;
            case "underline": rich.ToggleUnderline(); break;
            case "strike": rich.ToggleStrikethrough(); break;
            case "fontFamily": rich.SetFontFamily((string)value); break;
            case "fontSize": rich.SetFontSize(Convert.ToDouble(value, System.Globalization.CultureInfo.InvariantCulture)); break;
            case "color": rich.SetForeground(Brush.Parse((string)value)); break;
            case "alignment": rich.SetTextAlignment(Alignment((string)value)); break;
            case "bullet": rich.ToggleBullet(); break;
            case "number": rich.ToggleNumbering(); break;
            case "clear": rich.ClearFormatting(); break;
            case "indent": rich.Indent(Convert.ToDouble(value, System.Globalization.CultureInfo.InvariantCulture)); break;
            case "lineSpacing": rich.SetLineSpacing(Convert.ToDouble(value, System.Globalization.CultureInfo.InvariantCulture)); break;
            case "formatPainter": if (rich.IsFormatPainterActive) rich.CancelFormatPainter(); else rich.StartFormatPainter(); break;
        }
        RichTextChanged(); rich.FocusEditor();
    }
    /// <summary>Captures only the explicitly selected slide objects and their current rich text draft.</summary>
    public JsonObject? CaptureSelection()
    {
        if (Current is null || SelectedObjects().Length == 0) return null;
        // Leaving the caret keeps an unapplied draft. Capture that same visible
        // content, including selected group descendants and table cells, rather
        // than reading the previous document snapshot after Escape or a click.
        var selected = SelectedObjects().Select(s => s.Text("id")).ToHashSet(StringComparer.Ordinal);
        var visible = slideTextEditor is null ? ForRendering(Current) : null;
        var text = slideTextEditor is not null ? RichPlainText() : string.Join('\n', visible!["shapes"].Objects()
            .Where(shape => selected.Contains(shape.Text("id")) || (shape["ancestorIds"] as JsonArray)?.Any(id => selected.Contains(id?.ToString() ?? "")) == true)
            .Select(shape => shape["tableCells"] is JsonArray rows
                ? string.Join('\n', rows.OfType<JsonArray>().Select(row => string.Join('\t', row.Objects().Where(cell => !cell.Bool("horizontalMerge") && !cell.Bool("verticalMerge")).Select(cell => cell.Text("text")))))
                : shape.Text("text")));
        return new JsonObject { ["documentId"] = vm.Id, ["kind"] = "slides", ["revision"] = vm.Revision, ["draftGeneration"] = vm.DraftGeneration,
            ["slideId"] = selectedSlide, ["shapeIds"] = SelectedIds(), ["text"] = text,
            ["scope"] = editingRow >= 0 ? "tableCell" : "objects", ["row"] = editingRow >= 0 ? (int?)editingRow : null, ["column"] = editingColumn >= 0 ? (int?)editingColumn : null, ["richText"] = slideTextEditor is null ? null : ExportRichParagraphs() };
    }
}
