using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using Nawa.Desktop.Views;
using Nawa.Documents;
using Nawa.Presentation.ViewModels;

namespace Nawa.Desktop.Smoke;

public static class PdfObjectInteractionSmoke
{
    public static async Task CheckAsync(DocumentTabViewModel document, Window window, string output, Action<bool, string> check, Func<Task> flush)
    {
        var original = await document.ReadBytesAsync(); var originalRevision = document.Revision;
        var inventory = PdfNativeObjects.Read(original, 1); var item = inventory.Objects.First(value => value.Kind == "text" && value.Visible && value.Bounds.Width > 1 && value.Bounds.Height > 1);
        var index = item.Index;
        await SelectEditTab();
        Toggle().IsChecked = true;
        await Wait(() => View().GetVisualDescendants().OfType<TextBlock>().Any(text => text.Text?.StartsWith("Click a page object", StringComparison.Ordinal) == true));
        await Wait(() => View().GetVisualDescendants().OfType<TextBox>().Any(box => AutomationProperties.GetName(box) == "Find text on this page"));
        var query = View().GetVisualDescendants().OfType<TextBox>().First(box => AutomationProperties.GetName(box) == "Find text on this page");
        query.Text = "This is only a search query"; await flush();
        check(!document.HasLocalDraft && !document.IsDirty, "Typing a PDF Find query does not mark the document dirty or block Save"); query.Text = "";

        var image = PageImage(); var display = Display(item.Bounds, inventory, image); var start = Center(display); var end = start + new Vector(30, 22);
        await Drag(image, start, end);
        await Wait(() => document.Revision > originalRevision && Handle() is not null);
        var moved = PdfNativeObjects.Read(await document.ReadBytesAsync(), 1); var movedObject = moved.Objects.Single(value => value.Index == index);
        check(movedObject.Bounds.X > item.Bounds.X + 5 && movedObject.Bounds.Y < item.Bounds.Y - 5, "Actual PDF pointer dragging moves the underlying text object");
        check(Math.Abs(movedObject.Bounds.Width - item.Bounds.Width) < .05 && Math.Abs(movedObject.Bounds.Height - item.Bounds.Height) < .05, "Moving a PDF object preserves its font geometry and size");
        check(Handle() is not null, "The PDF object remains selected after the document refresh");
        check(EditTabSelected(), "The PDF Edit ribbon tab remains selected after an object edit refresh");

        var beforeResize = document.Revision; image = PageImage(); display = Display(movedObject.Bounds, moved, image);
        await Drag(image, new(display.Right, display.Bottom), new(display.Right + 28, display.Bottom + 9));
        await Wait(() => document.Revision > beforeResize && Handle() is not null);
        var resized = PdfNativeObjects.Read(await document.ReadBytesAsync(), 1); var resizedObject = resized.Objects.Single(value => value.Index == index);
        check(resizedObject.Bounds.Width > movedObject.Bounds.Width + 5 && resizedObject.Bounds.Height > movedObject.Bounds.Height + 2, "Actual PDF resize handle scales the real text object");

        var beforeNudge = document.Revision;
        window.KeyPress(Key.Right, RawInputModifiers.None, PhysicalKey.ArrowRight, null); window.KeyRelease(Key.Right, RawInputModifiers.None, PhysicalKey.ArrowRight, null);
        await Wait(() => document.Revision > beforeNudge && Handle() is not null);
        var nudged = PdfNativeObjects.Read(await document.ReadBytesAsync(), 1).Objects.Single(value => value.Index == index);
        check(Math.Abs(nudged.Bounds.X - resizedObject.Bounds.X - 1) < .05, "Keyboard focus survives PDF refresh and Right moves the selected object by one point");
        using (var frame = window.CaptureRenderedFrame() ?? throw new InvalidOperationException("No PDF editor frame was rendered."))
            frame.Save(Path.Combine(output, "pdf-native-object-editing.png"), Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);

        var diskBytes = await File.ReadAllBytesAsync(document.Path);
        check(original.SequenceEqual(diskBytes), "PDF object pointer edits remain unsaved until an explicit Save");
        for (var i = 0; i < 3; i++) { await document.Undo.ExecuteAsync(); await flush(); }
        var undoneBytes = await document.ReadBytesAsync();
        check(original.SequenceEqual(undoneBytes) && !document.IsDirty, "Native PDF object move, resize and keyboard edits each undo to the saved bytes");
        await Wait(() => PageImageOrNull()?.Source is not null);
        check(EditTabSelected() && !document.HasLocalDraft, "Undo preserves the PDF Edit ribbon tab without creating an editor content draft");
        Toggle().IsChecked = false; await flush();

        PdfEditorView View() => window.GetVisualDescendants().OfType<PdfEditorView>().First();
        ToggleButton Toggle() => View().GetVisualDescendants().OfType<ToggleButton>().Single(button => button.Name == "pdf-object-edit");
        Image? PageImageOrNull() => View().GetVisualDescendants().OfType<Image>().FirstOrDefault(image => image.Name == "pdf-page-image");
        Image PageImage() => PageImageOrNull() ?? throw new InvalidOperationException("The PDF page image is missing.");
        Border? Handle() => View().GetVisualDescendants().OfType<Border>().FirstOrDefault(border => border.Name == "pdf-object-resize-handle");
        bool EditTabSelected() => View().GetVisualDescendants().OfType<TabControl>().Single(control => control.Name == "NawaPdfRibbon").SelectedItem is TabItem { Header: "Edit" };
        async Task SelectEditTab()
        {
            for (var attempt = 0; attempt < 200; attempt++)
            {
                // A pending document refresh can replace the entire PDF view during
                // Flush. Resolve visual targets only after it, and never reuse them
                // across an await.
                await flush();
                if (!ClickCurrentEditTab()) continue;
                await flush();
                if (CurrentEditToolsAreAttached()) return;
            }
            throw new TimeoutException("The current PDF Edit ribbon tab did not become available.");
        }
        bool ClickCurrentEditTab()
        {
            var view = window.GetVisualDescendants().OfType<PdfEditorView>().FirstOrDefault(control => control.IsEffectivelyVisible);
            var ribbon = view?.GetVisualDescendants().OfType<TabControl>().SingleOrDefault(control => control.Name == "NawaPdfRibbon");
            var tab = ribbon?.Items.OfType<TabItem>().SingleOrDefault(item => item.Header?.ToString() == "Edit");
            if (tab is null || !tab.IsEffectivelyVisible || !tab.IsEffectivelyEnabled || tab.Bounds.Width <= 0 || tab.Bounds.Height <= 0) return false;
            tab.BringIntoView();
            if (tab.TranslatePoint(new(tab.Bounds.Width / 2, tab.Bounds.Height / 2), window) is not { } point) return false;
            window.MouseMove(point); window.MouseDown(point, MouseButton.Left); window.MouseUp(point, MouseButton.Left); return true;
        }
        bool CurrentEditToolsAreAttached()
        {
            var view = window.GetVisualDescendants().OfType<PdfEditorView>().FirstOrDefault(control => control.IsEffectivelyVisible);
            var ribbon = view?.GetVisualDescendants().OfType<TabControl>().SingleOrDefault(control => control.Name == "NawaPdfRibbon");
            return ribbon?.SelectedItem is TabItem { Header: "Edit" } && view!.GetVisualDescendants().OfType<ToggleButton>().Any(button => button.Name == "pdf-object-edit" && button.IsEffectivelyVisible);
        }
        async Task Wait(Func<bool> ready)
        {
            for (var i = 0; i < 200; i++) { await flush(); if (ready()) return; }
            throw new TimeoutException("The native PDF object interaction did not complete.");
        }
        async Task Drag(Image target, Point from, Point to)
        {
            var first = target.TranslatePoint(from, window) ?? throw new InvalidOperationException("PDF image is detached.");
            var last = target.TranslatePoint(to, window) ?? throw new InvalidOperationException("PDF image is detached.");
            window.MouseDown(first, MouseButton.Left); window.MouseMove(last, RawInputModifiers.LeftMouseButton); window.MouseUp(last, MouseButton.Left); await flush();
        }
    }

    private static Point Center(Rect rect) => new(rect.X + rect.Width / 2, rect.Y + rect.Height / 2);
    private static Rect Display(PdfOcrBounds bounds, PdfNativeObjectPage page, Image image)
    {
        var a = OcrGeometry.PdfToImagePoint(new(bounds.X, bounds.Y), image.Width, image.Height, page.CropBox, page.Rotation);
        var b = OcrGeometry.PdfToImagePoint(new(bounds.Right, bounds.Top), image.Width, image.Height, page.CropBox, page.Rotation);
        return new(Math.Min(a.X, b.X), Math.Min(a.Y, b.Y), Math.Abs(a.X - b.X), Math.Abs(a.Y - b.Y));
    }
}
