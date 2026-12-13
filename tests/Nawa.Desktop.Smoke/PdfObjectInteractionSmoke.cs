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
    internal const string EditableFixtureContent = "Native PDF preview\nABCDEFGHIJKLMNOPQRSTUVWXYZ\nabcdefghijklmnopqrstuvwxyz 0123456789.";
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
        inventory = PdfNativeObjects.Read(await document.ReadBytesAsync(), 1); item = inventory.Objects.Single(value => value.Index == index); image = PageImage(); display = Display(item.Bounds, inventory, image);
        var at = image.TranslatePoint(Center(display), window)!.Value; window.MouseMove(at); window.MouseDown(at, MouseButton.Left); window.MouseUp(at, MouseButton.Left); await flush();
        image.Focus(); window.KeyPress(Key.F2, RawInputModifiers.None, PhysicalKey.F2, null); window.KeyRelease(Key.F2, RawInputModifiers.None, PhysicalKey.F2, null); await flush();
        var inline = View().GetVisualDescendants().OfType<TextBox>().Single(box => box.Name == "NawaPdfInlineText");
        check(inline.Text == item.Text && inline.IsFocused, "F2 edits the exact selected PDF text object directly on the page");
        inline.SelectAll(); window.KeyTextInput("Edited in place"); await flush();
        check(document.HasLocalDraft && View().CaptureSelection()?["text"]?.GetValue<string>() == "Edited in place", "The live PDF text draft is captured by selection chat and normal Save");
        window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null); window.KeyRelease(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null); await flush();
        check(!document.HasLocalDraft && (await document.ReadBytesAsync()).SequenceEqual(original), "Escape cancels a PDF inline edit without changing saved content");
        await RejectedTextEdit();
        await ConsecutiveTextEdits();
        await SelectObject(index);
        image = PageImage(); image.Focus(); window.KeyPress(Key.F2, RawInputModifiers.None, PhysicalKey.F2, null); window.KeyRelease(Key.F2, RawInputModifiers.None, PhysicalKey.F2, null); await flush();
        inline = View().GetVisualDescendants().OfType<TextBox>().Single(box => box.Name == "NawaPdfInlineText"); inline.SelectAll(); window.KeyTextInput("Edited in place"); await flush();
        check(await document.SaveAsync(), "Save applies the active PDF inline text draft without a separate inspector action"); await flush();
        check(PdfNativeObjects.Read(await File.ReadAllBytesAsync(document.Path), 1).Objects.Any(value => value.Text == "Edited in place"), "Reopening saved PDF bytes retains the actual edited text object");
        await document.Undo.ExecuteAsync(); await flush(); await document.SaveAsync(); await flush();
        check((await File.ReadAllBytesAsync(document.Path)).SequenceEqual(original), "PDF inline text editing remains one undoable operation through Save");
        Toggle().IsChecked = false; await flush();

        async Task RejectedTextEdit()
        {
            var shell = window.DataContext as ShellViewModel ?? throw new InvalidOperationException("The PDF smoke window has no shell.");
            await SelectObject(index); await EditSelected("\u0378");
            var revision = document.Revision;
            window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null); window.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            await Wait(() => shell.HasError && View().GetVisualDescendants().OfType<TextBox>().Any(box => box.Name == "NawaPdfInlineText" && box.Text == "\u0378"));
            check(shell.Error.Contains("font", StringComparison.OrdinalIgnoreCase) && document.Revision == revision
                && document.HasLocalDraft && document.PendingOperation("pdf.text-object")?["text"]?.GetValue<string>() == "\u0378"
                && (await document.ReadBytesAsync()).SequenceEqual(original) && (await File.ReadAllBytesAsync(document.Path)).SequenceEqual(original),
                "Unrepresentable PDF text is rejected without changing bytes and retains its editable in-place draft");
            shell.DismissError.Execute(null);
            var input = View().GetVisualDescendants().OfType<TextBox>().Single(box => box.Name == "NawaPdfInlineText"); input.Focus();
            window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null); window.KeyRelease(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null); await flush();
            check(!document.HasLocalDraft && !shell.HasError, "Escape explicitly cancels the retained PDF text draft after a font rejection");
        }

        async Task ConsecutiveTextEdits()
        {
            var before = PdfNativeObjects.Read(await document.ReadBytesAsync(), 1);
            await SelectObject(index); await EditSelected("First retained edit");
            var currentImage = PageImage(); var liveInput = View().GetVisualDescendants().OfType<TextBox>().Single(box => box.Name == "NawaPdfInlineText");
            var inputBounds = new Rect(liveInput.TranslatePoint(default, window)!.Value, liveInput.Bounds.Size);
            // PDF content can contain one native text object per glyph. Select
            // another visible object, not an adjacent glyph underneath the
            // active text editor's hit area.
            var second = before.Objects.First(value => value.Index != index && value.Kind == "text" && value.Visible && value.Bounds.Width > 1 && value.Bounds.Height > 1
                && !inputBounds.Inflate(3).Contains(currentImage.TranslatePoint(Center(Display(value.Bounds, before, currentImage)), window)!.Value));
            var firstRevision = document.Revision;
            Console.WriteLine($"PDF TEXT TRANSITION before revision={firstRevision} target={second.Index}:{second.Text} input={inputBounds} pending={document.PendingOperation("pdf.text-object")}");
            await SelectObject(second.Index);
            Console.WriteLine($"PDF TEXT TRANSITION after revision={document.Revision} draft={document.HasLocalDraft} handle={Handle() is not null} selection={View().CaptureSelection()} shellError={(window.DataContext as ShellViewModel)?.Error}");
            await Wait(() => document.Revision > firstRevision && !document.HasLocalDraft && Handle() is not null);
            var afterFirst = PdfNativeObjects.Read(await document.ReadBytesAsync(), 1);
            check(afterFirst.Objects.Single(value => value.Index == index).Text == "First retained edit"
                && View().CaptureSelection()?["objectIds"]?[0]?.GetValue<string>() == afterFirst.Objects.Single(value => value.Index == second.Index).Id,
                "Clicking another PDF text object commits the first edit and restores the clicked selection with fresh object IDs");
            await EditSelected("Second retained edit");
            var secondRevision = document.Revision;
            // Moving a selected object is valid even if its inline text draft is
            // still active. The text commit changes every hash-bound object ID.
            PageImage().Focus(); window.KeyPress(Key.Right, RawInputModifiers.None, PhysicalKey.ArrowRight, null); window.KeyRelease(Key.Right, RawInputModifiers.None, PhysicalKey.ArrowRight, null);
            await Wait(() => document.Revision >= secondRevision + 2 && !document.HasLocalDraft && Handle() is not null);
            var afterBoth = PdfNativeObjects.Read(await document.ReadBytesAsync(), 1); var movedSecond = afterBoth.Objects.Single(value => value.Index == second.Index);
            check(afterBoth.Objects.Single(value => value.Index == index).Text == "First retained edit" && movedSecond.Text == "Second retained edit",
                "A PDF object nudge commits the second text edit, resolves current IDs and keeps both edited objects");
            var firstBytes = await document.ReadBytesAsync();
            await document.Undo.ExecuteAsync(); await flush();
            var beforeNudge = PdfNativeObjects.Read(await document.ReadBytesAsync(), 1).Objects.Single(value => value.Index == second.Index);
            check(Math.Abs(movedSecond.Bounds.X - beforeNudge.Bounds.X - 1) < .05 && Math.Abs(movedSecond.Bounds.Y - beforeNudge.Bounds.Y) < .05
                && Math.Abs(movedSecond.Bounds.Width - beforeNudge.Bounds.Width) < .05 && Math.Abs(movedSecond.Bounds.Height - beforeNudge.Bounds.Height) < .05,
                "Moving freshly edited PDF text moves by one point and preserves its new font geometry instead of restoring the old text width");
            check(!firstBytes.SequenceEqual(original) && (await File.ReadAllBytesAsync(document.Path)).SequenceEqual(original), "Consecutive PDF text edits and movement stay unsaved until Save");
            await document.Undo.ExecuteAsync(); await flush(); await document.Undo.ExecuteAsync(); await flush();
            check((await document.ReadBytesAsync()).SequenceEqual(original) && !document.HasLocalDraft, "Consecutive PDF text edits and movement undo independently back to the saved document");
            await Wait(() => PageImageOrNull()?.Source is not null);
        }
        async Task SelectObject(int objectIndex)
        {
            await Wait(() => PageImageOrNull()?.Source is not null);
            var current = PdfNativeObjects.Read(await document.ReadBytesAsync(), 1); var value = current.Objects.Single(value => value.Index == objectIndex);
            var currentImage = PageImage(); var point = currentImage.TranslatePoint(Center(Display(value.Bounds, current, currentImage)), window)!.Value;
            Console.WriteLine($"PDF CLICK index={objectIndex} text={value.Text} point={point} hit={window.InputHitTest(point)} image={currentImage.Bounds}");
            window.MouseMove(point); window.MouseDown(point, MouseButton.Left); window.MouseUp(point, MouseButton.Left); await flush();
        }
        async Task EditSelected(string text)
        {
            PageImage().Focus(); window.KeyPress(Key.F2, RawInputModifiers.None, PhysicalKey.F2, null); window.KeyRelease(Key.F2, RawInputModifiers.None, PhysicalKey.F2, null); await flush();
            var editor = View().GetVisualDescendants().OfType<TextBox>().Single(box => box.Name == "NawaPdfInlineText"); editor.SelectAll(); window.KeyTextInput(text); await flush();
        }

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
            using (var frame = window.CaptureRenderedFrame()) frame?.Save(Path.Combine(output, "pdf-object-failure.png"), Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
            throw new TimeoutException($"The native PDF object interaction did not complete. Revision={document.Revision}; draft={document.HasLocalDraft}; selection={View().CaptureSelection()}; pending={document.PendingOperation("pdf.text-object")}; shellError={(window.DataContext as ShellViewModel)?.Error}; status={string.Join(" | ", View().GetVisualDescendants().OfType<TextBlock>().Select(text => text.Text).Where(text => text?.Contains("text", StringComparison.OrdinalIgnoreCase) == true))}");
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
