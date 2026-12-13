using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Nawa.Core;
using Nawa.Core.Contracts;
using Nawa.Desktop.Hosting;
using Nawa.Desktop.Views;
using Nawa.Documents;
using Nawa.Presentation.ViewModels;
using ProEdit.Controls.Skia.Avalonia;
using ProEdit.Primitives;

namespace Nawa.Desktop.Smoke;

/// <summary>Real pointer events against the native Word viewport, plus persistence and native keyboard undo.</summary>
public static class WordInkSmoke
{
    public static async Task RunFocusedAsync(string output, Action<bool, string> check, Func<Task> flush)
    {
        var directory = Path.Combine(Path.GetTempPath(), "nawa-word-ink-smoke-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(directory);
        try
        {
            var native = new SmokeInteraction();
            var environment = new NawaEnvironment(Path.Combine(directory, "profile"), AppContext.BaseDirectory, Path.Combine(AppContext.BaseDirectory, "Content"));
            await using var runtime = await NawaApplication.CreateAsync(environment, native, new MemorySecrets(), context => new DocumentModule(context.NativeHost, context.Events, context.Workspace.RecordRecentAsync));
            await using var shell = new ShellViewModel(runtime, native, new AvaloniaDispatcher()); await shell.InitializeAsync();
            var window = new MainWindow(shell); window.Show(); await flush();
            try
            {
                var word = await shell.CreateDocumentAsync("docs", Path.Combine(directory, "ink.docx")) ?? throw new InvalidOperationException("No native Word session.");
                await word.ExecuteAsync("append_paragraph", new() { ["text"] = "Native pen and highlighter 日本語 العربية" });
                for (var i = 0; i < 100; i++) { await flush(); if (window.GetVisualDescendants().OfType<ProEditDocumentEditor>().Any(editor => editor.IsEnabled)) break; }
                await CheckAsync(word, window, output, check, flush);
            }
            finally { window.Close(); }
        }
        finally { try { Directory.Delete(directory, true); } catch (IOException) { } }
    }
    public static async Task CheckAsync(DocumentTabViewModel vm, Window window, string output, Action<bool, string> check, Func<Task> flush)
    {
        var view = window.GetVisualDescendants().OfType<WordEditorView>().Single();
        var editor = view.GetVisualDescendants().OfType<ProEditDocumentEditor>().Single(); var host = editor.DocumentHost;
        var ribbon = view.GetVisualDescendants().OfType<TabControl>().Single(control => control.Name == "NawaWordRibbon");
        ribbon.SelectedItem = ribbon.Items.OfType<TabItem>().Single(item => item.Header?.ToString() == "Draw"); await flush();
        var surface = view.GetVisualDescendants().OfType<Canvas>().Single(control => control.Name == "NawaWordInkSurface");
        var page = host.Layout.Pages[0].Bounds; var x = page.X + 170; var y = page.Y + 205;
        var original = NativeWordInk.Strokes(host.Document).Count;
        void Tool(string name) { var button = view.GetVisualDescendants().OfType<Button>().Single(button => button.Name == "NawaWordInk_" + name); if (!button.IsVisible || !button.IsEnabled) throw new InvalidOperationException("Word Draw control is unavailable: " + name); button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); }
        Point Screen(float documentX, float documentY)
        {
            var point = host.DocumentToScreen(documentX, documentY);
            return editor.TranslatePoint(new Point(point.X, point.Y), window) ?? throw new InvalidOperationException("Word pointer viewport is not arranged.");
        }
        void Gesture(float fromX, float fromY, float toX, float toY)
        {
            var start = Screen(fromX, fromY); var end = Screen(toX, toY); window.MouseMove(start); window.MouseDown(start, MouseButton.Left);
            window.MouseMove(Screen((fromX + toX) / 2, (fromY + toY) / 2), RawInputModifiers.LeftMouseButton); window.MouseMove(end, RawInputModifiers.LeftMouseButton); window.MouseUp(end, MouseButton.Left);
        }
        void Key(Key key, RawInputModifiers modifiers, PhysicalKey physical) { window.KeyPress(key, modifiers, physical, null); window.KeyRelease(key, modifiers, physical, null); }
        async Task Wait(Func<bool> predicate) { for (var i = 0; i < 100; i++) { await flush(); if (predicate()) return; } throw new TimeoutException("A native Word ink gesture did not finish. " + (window.DataContext as ShellViewModel)?.Error); }
        Tool("pen"); await flush(); check(surface.IsHitTestVisible && surface.Bounds.Width > 400, "Word Draw enables a real pointer surface over the native page viewport");
        Gesture(x, y, x + 140, y + 25); await Wait(() => NativeWordInk.Strokes(host.Document).Count == original + 1);
        var pen = NativeWordInk.Strokes(host.Document).Last();
        check(vm.HasLocalDraft && pen.Stroke.Tool == NativeWordInkTool.Pen && pen.Stroke.Points.Count >= 3, "Real Word pointer input commits a bounded native vector pen into the document draft");
        var bounds = host.Layout.FloatingObjects.Single(item => ReferenceEquals(item.Object, pen.Object)).Bounds;
        check(Math.Abs(bounds.X + pen.Stroke.Points[0].X - x) < .5 && Math.Abs(bounds.Y + pen.Stroke.Points[0].Y - y) < .5, "Word pointer coordinates preserve the native page position at page-width zoom");
        Tool("highlighter"); await flush(); Gesture(x, y + 60, x + 140, y + 60); await Wait(() => NativeWordInk.Strokes(host.Document).Count == original + 2);
        check(NativeWordInk.Strokes(host.Document).Last().Stroke.Tool == NativeWordInkTool.Highlighter, "The Word Highlighter control commits a translucent saved stroke");
        Tool("pen"); await flush(); var beforeCancel = host.EditorSession.DirtyVersion;
        var start = Screen(x, y + 110); var end = Screen(x + 140, y + 110); window.MouseDown(start, MouseButton.Left); window.MouseMove(end, RawInputModifiers.LeftMouseButton);
        Key(Avalonia.Input.Key.Escape, RawInputModifiers.None, PhysicalKey.Escape); window.MouseUp(end, MouseButton.Left); await flush();
        check(NativeWordInk.Strokes(host.Document).Count == original + 2 && beforeCancel == host.EditorSession.DirtyVersion, "Escape discards the unfinished Word ink gesture without dirtying the document or undo history");
        start = Screen(x, y + 115); end = Screen(x + 120, y + 115); window.MouseDown(start, MouseButton.Left); window.MouseMove(end, RawInputModifiers.LeftMouseButton);
        var oldZoom = host.Zoom; host.ZoomToPercent(oldZoom < 1.25f ? 125 : 80); await flush();
        check(Math.Abs(host.Zoom - oldZoom) > .01f, "The native Word fixed zoom changes the effective viewport transform");
        window.MouseUp(end, MouseButton.Left); await flush();
        check(NativeWordInk.Strokes(host.Document).Count == original + 2, "Changing Word zoom cancels an in-flight stroke instead of moving it to the wrong coordinates");
        var scroller = view.GetVisualDescendants().OfType<ScrollViewer>().Single(value => ReferenceEquals(value.Content, editor));
        scroller.Offset = new Vector(0, 100); await flush();
        var scrollBeforeStroke = host.ScrollY; check(scrollBeforeStroke > 1, "The pointer regression uses an actually scrolled Word viewport");
        Gesture(x, y + 150, x + 140, y + 155); await Wait(() => NativeWordInk.Strokes(host.Document).Count == original + 3);
        check(Math.Abs(host.ScrollY - scrollBeforeStroke) < .1f, "Finishing Word ink preserves the viewport instead of jumping to the old text caret");
        var zoomed = NativeWordInk.Strokes(host.Document).Last(); var zoomBounds = host.Layout.FloatingObjects.Single(item => ReferenceEquals(item.Object, zoomed.Object)).Bounds;
        check(Math.Abs(zoomBounds.X + zoomed.Stroke.Points[0].X - x) < .5 && Math.Abs(zoomBounds.Y + zoomed.Stroke.Points[0].Y - y - 150) < .5, "Real pointer ink maps to stable document coordinates after zooming and scrolling");
        check(await vm.SaveAsync(), "Word Draw saves through the real document session"); await flush();
        var bytes = await vm.ReadBytesAsync(); var reopened = NativeWordDocumentCodec.Load(bytes);
        check(NativeWordInk.Strokes(reopened).Count == original + 3, "The saved DOCX reopens with all pointer-created editable ink strokes");
        await File.WriteAllBytesAsync(Path.Combine(output, "word-native-ink.docx"), bytes);
        await File.WriteAllBytesAsync(Path.Combine(output, "word-native-ink.pdf"), await view.GetPdfAsync());
        using (var frame = window.CaptureRenderedFrame() ?? throw new InvalidOperationException("No Word Draw frame.")) frame.Save(Path.Combine(output, "word-native-ink.png"), Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
        Tool("eraser"); await flush(); Gesture(x + 70, y + 12.5f, x + 70, y + 12.5f); await Wait(() => NativeWordInk.Strokes(host.Document).Count == original + 2);
        check(NativeWordInk.Strokes(host.Document).Any(item => item.Stroke.Tool == NativeWordInkTool.Highlighter), "The Word stroke eraser removes only the touched pen and leaves other ink");
        editor.Focus(); Key(Avalonia.Input.Key.Z, RawInputModifiers.Control, PhysicalKey.Z); await Wait(() => NativeWordInk.Strokes(host.Document).Count == original + 3);
        check(true, "One native Ctrl+Z restores the complete Word eraser gesture");
        Tool("clear"); await Wait(() => NativeWordInk.Strokes(host.Document).Count == 0);
        editor.Focus(); Key(Avalonia.Input.Key.Z, RawInputModifiers.Control, PhysicalKey.Z); await Wait(() => NativeWordInk.Strokes(host.Document).Count == original + 3);
        check(true, "Clear document ink is one reversible native undo operation");
        Tool("select"); await flush(); check(!surface.IsHitTestVisible, "Select returns normal pointer selection and text editing to the native Word editor");
        check(await vm.SaveAsync(), "The final Word ink draft saves after erase/clear undo");
    }
}
