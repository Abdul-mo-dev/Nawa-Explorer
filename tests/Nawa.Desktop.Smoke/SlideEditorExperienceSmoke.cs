using System.Text.Json.Nodes;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.VisualTree;
using AvaloniaRichEditor.Controls;
using AvaloniaRichEditor.Documents;
using Nawa.Desktop.Views;
using Nawa.Documents;
using Nawa.Presentation.Infrastructure;
using Nawa.Presentation.ViewModels;

namespace Nawa.Desktop.Smoke;

/// <summary>Exercises native canvas/rich text/table/selection behavior through actual public controls.</summary>
public static class SlideEditorExperienceSmoke
{
    public static async Task RunAsync(DocumentTabViewModel vm, Window window, string output, Action<bool, string> check, Func<Task> flush)
    {
        var view = window.GetVisualDescendants().OfType<SlideEditorView>().Single(); var canvas = view.GetVisualDescendants().OfType<Canvas>().Single(c => c.Name == "NawaSlideCanvas");
        var list = view.GetVisualDescendants().OfType<ListBox>().Single(c => c.Name == "NawaSlideThumbnails"); var slide = ((JsonObject)list.SelectedItem!).Text("id");
        var ribbon = view.GetVisualDescendants().OfType<TabControl>().Single(c => c.Name == "NawaSlidesRibbon"); ribbon.SelectedIndex = 0; await flush();
        await vm.PrepareChatSnapshotAsync();
        await vm.ExecuteAsync("insert_text_box", new() { ["slideId"] = slide, ["text"] = "One target three", ["x"] = 1, ["y"] = 1.4, ["width"] = 5, ["height"] = 1, ["fontSize"] = 24 });
        await Wait(() => Current()["shapes"].Objects().Any(s => s.Text("text") == "One target three"));
        var textId = Current()["shapes"].Objects().Last(s => s.Text("text") == "One target three").Text("id");
        await Select(textId); Press(Key.F2); await Wait(() => Editor() is not null); var rich = Editor()!;
        check(rich.Parent is Border { Name: "NawaSlideTextFrame" } frame && ReferenceEquals(frame.Parent, canvas), "Slides edits text directly inside the native slide canvas with a caret and IME-capable RichEditor");
        check(rich.FindNext("target", true) && rich.HasSelection, "The native slide editor selects an exact substring for character formatting");
        await flush(); Click(Button("Bold")); await Wait(() => vm.HasLocalDraft && Runs(rich).Any(r => r.Text == "target" && r.FontWeight == FontWeight.Bold));
        check(Runs(rich).Where(r => r.Text?.Contains("One", StringComparison.Ordinal) == true || r.Text?.Contains("three", StringComparison.Ordinal) == true).All(r => r.FontWeight != FontWeight.Bold), "Home Bold changes only selected characters and keeps neighboring runs unchanged");
        await vm.Undo.ExecuteAsync(); await flush(); check(Runs(rich).All(r => r.FontWeight != FontWeight.Bold), "Quick Undo routes to the active rich-text history before document history");
        await vm.Redo.ExecuteAsync(); await flush(); check(Runs(rich).Any(r => r.Text == "target" && r.FontWeight == FontWeight.Bold), "Quick Redo restores the same character-range formatting while the draft is active");
        check(view.CaptureSelection() is { } captured && captured["shapeIds"] is JsonArray { Count: 1 } && captured["richText"] is JsonArray { Count: > 0 }, "Selection chat captures the selected slide object with its exact current rich-text draft");
        await vm.ApplyDraftsAsync(); await Wait(() => Editor() is null);
        var persisted = PresentationRichText.Read(await vm.ReadBytesAsync(), slide, textId);
        check(persisted.Objects().SelectMany(p => p["runs"].Objects()).Any(r => r.Text("text") == "target" && r.Bool("bold")), "Native character formatting is serialized as DrawingML runs when drafts are applied");
        check(list.GetVisualDescendants().OfType<Image>().Any(i => i.Source is not null && i.Bounds.Width > 30), "The slide navigation strip shows real rendered slide thumbnails");

        await Select(textId); if (Editor() is not null) { Press(Key.Escape); await flush(); }
        var beforeDrag = Current()["shapes"].Objects().Single(s => s.Text("id") == textId); var originalX = beforeDrag.Number("x"); var originalY = beforeDrag.Number("y");
        // Start away from the preceding selection click. Two rapid presses at
        // the same center are a native double-click and correctly enter text.
        var origin = new Point((originalX + .25) * 96, (originalY + beforeDrag.Number("height") / 2) * 96);
        var dragStart = canvas.TranslatePoint(origin, window)!.Value; var dragEnd = canvas.TranslatePoint(origin + new Vector(32, 19), window)!.Value;
        window.MouseDown(dragStart, MouseButton.Left); window.MouseMove(dragEnd, RawInputModifiers.LeftMouseButton); window.MouseUp(dragEnd, MouseButton.Left);
        await Wait(() => Math.Abs(Current()["shapes"].Objects().Single(s => s.Text("id") == textId).Number("x") - originalX) > .1);
        check(vm.CanUndo, "Dragging a native object moves the actual document geometry and creates an undoable edit");
        await vm.Undo.ExecuteAsync(); await Wait(() => Math.Abs(Current()["shapes"].Objects().Single(s => s.Text("id") == textId).Number("x") - originalX) < .0001);

        await vm.ExecuteAsync("insert_shape", new() { ["slideId"] = slide, ["geometry"] = "rect", ["name"] = "Selection test", ["x"] = 8, ["y"] = 4, ["width"] = 1.5, ["height"] = 1, ["fill"] = "#3B82F6" });
        await Wait(() => Current()["shapes"].Objects().Any(s => s.Text("name") == "Selection test")); var rectangleId = Current()["shapes"].Objects().Last(s => s.Text("name") == "Selection test").Text("id");
        await Select(textId); await Select(rectangleId, RawInputModifiers.Control);
        check(view.CaptureSelection()?["shapeIds"] is JsonArray { Count: 2 }, "Ctrl-click selects multiple native objects without losing the first selection");
        Press(Key.G, RawInputModifiers.Control); await Wait(() => Current()["groups"] is JsonArray { Count: > 0 } && view.CaptureSelection()?["shapeIds"] is JsonArray { Count: 1 });
        check(view.CaptureSelection()?["shapeIds"] is JsonArray { Count: 1 }, "Ctrl+G creates and selects a real grouped object");
        Press(Key.G, RawInputModifiers.Control | RawInputModifiers.Shift); await Wait(() => Current()["groups"] is JsonArray { Count: 0 } && view.CaptureSelection()?["shapeIds"] is JsonArray { Count: 2 });
        check(view.CaptureSelection()?["shapeIds"] is JsonArray { Count: 2 }, "Ctrl+Shift+G restores the selected children and their editable identities");
        var count = Current()["shapes"].Objects().Count(); Press(Key.C, RawInputModifiers.Control); await flush(); Press(Key.V, RawInputModifiers.Control);
        await Wait(() => Current()["shapes"].Objects().Count() == count + 2 && view.CaptureSelection()?["shapeIds"] is JsonArray selected && selected.All(id => id?.ToString() != textId && id?.ToString() != rectangleId));
        check(view.CaptureSelection()?["shapeIds"] is JsonArray { Count: 2 }, "Native object clipboard pastes both selected objects and selects their new identities");

        await vm.ExecuteAsync("insert_table", new() { ["slideId"] = slide, ["x"] = 1, ["y"] = 3, ["width"] = 6, ["height"] = 2, ["rows"] = new JsonArray(new JsonArray("Alpha", "Bravo"), new JsonArray("Charlie", "Delta")) });
        await Wait(() => Current()["shapes"].Objects().Any(s => s.Text("kind") == "table")); var tableId = Current()["shapes"].Objects().Last(s => s.Text("kind") == "table").Text("id");
        await Wait(() => (list.SelectedItem as JsonObject)?["shapes"].Objects().Any(s => s.Text("id") == tableId) == true);
        var firstCell = canvas.TranslatePoint(new Point(2 * 96, 3.5 * 96), window) ?? throw new InvalidOperationException("Table canvas is detached."); window.MouseDown(firstCell, MouseButton.Left); window.MouseUp(firstCell, MouseButton.Left); Press(Key.F2);
        await Wait(() => Editor() is not null); rich = Editor()!;
        check(rich.FindNext("Alpha", true), "A table cell opens in-place with its own native rich text instead of an inspector textarea"); rich.InsertText("Cell 日本語");
        Press(Key.Tab); await Wait(() => Editor() is { } e && e.GetPlainText().Contains("Bravo", StringComparison.Ordinal));
        check(PresentationRichText.ReadTableCell(await vm.ReadBytesAsync(), slide, tableId, 0, 0)[0]!["text"]!.ToString() == "Cell 日本語", "Tab commits the edited cell and moves the caret to the next native table cell");
        rich = Editor()!; check(rich.FindNext("Bravo", true), "The next table cell retains a native editable text selection"); rich.InsertText("Second cell draft");
        Press(Key.Escape); await flush();
        check(view.CaptureSelection().Text("text").Contains("Second cell draft", StringComparison.Ordinal), "Selection chat captures unsaved table text after leaving the native caret instead of stale saved content");
        check(view.GetVisualDescendants().OfType<TabItem>().Any(t => t.Name == "NawaSlideTableDesignTab" && t.IsVisible), "Selecting a table reveals its contextual table ribbon");
        using (var capturedFrame = window.CaptureRenderedFrame() ?? throw new InvalidOperationException("No native Slides frame.")) capturedFrame.Save(Path.Combine(output, "slides-native-editor-experience.png"), Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
        await vm.SaveAsync();

        JsonObject Current() => vm.Structure["slides"].Objects().Single(s => s.Text("id") == slide);
        RichEditor? Editor() => view.GetVisualDescendants().OfType<RichEditor>().FirstOrDefault(e => e.Name == "NawaSlideTextEditor");
        static AvaloniaRichEditor.Documents.Run[] Runs(RichEditor editor) => editor.Document?.Blocks.OfType<Paragraph>().SelectMany(p => p.Inlines.OfType<AvaloniaRichEditor.Documents.Run>()).ToArray() ?? [];
        Button Button(string name) => view.GetVisualDescendants().OfType<Button>().First(b => AutomationProperties.GetName(b) == name && b.IsVisible);
        static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
        void Press(Key key, RawInputModifiers modifiers = RawInputModifiers.None) { var physical = Enum.TryParse<PhysicalKey>(key.ToString(), out var parsed) ? parsed : PhysicalKey.None; window.KeyPress(key, modifiers, physical, null); window.KeyRelease(key, modifiers, physical, null); }
        async Task Select(string id, RawInputModifiers modifiers = RawInputModifiers.None)
        {
            await Wait(() => (list.SelectedItem as JsonObject)?["shapes"].Objects().Any(s => s.Text("id") == id) == true); var shape = Current()["shapes"].Objects().Single(s => s.Text("id") == id); var point = canvas.TranslatePoint(new Point((shape.Number("x") + shape.Number("width") / 2) * 96, (shape.Number("y") + shape.Number("height") / 2) * 96), window) ?? throw new InvalidOperationException("Slide object is detached.");
            window.MouseDown(point, MouseButton.Left, modifiers); window.MouseUp(point, MouseButton.Left, modifiers); await flush();
        }
        async Task Wait(Func<bool> condition) { for (var i = 0; i < 100; i++) { await flush(); if (condition()) return; } throw new TimeoutException("The native Slides editor interaction did not complete."); }
    }
}
