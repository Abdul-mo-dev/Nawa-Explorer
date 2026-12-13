using System.Text.Json.Nodes;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Nawa.Desktop.Views;
using Nawa.Documents;
using Nawa.Presentation.ViewModels;
using SkiaSharp;

namespace Nawa.Desktop.Smoke;

public static class SpreadsheetSlideInteractionSmoke
{
    public static async Task SheetsAsync(DocumentTabViewModel vm, Window window, string output, Action<bool, string> check, Func<Task> flush)
    {
        var formula = window.GetVisualDescendants().OfType<TextBox>().Single(box => box.Name == "NawaSpreadsheetFormula"); formula.Focus(); formula.Text = "مرحبا"; formula.CaretIndex = formula.Text.Length; formula.SelectionStart = formula.SelectionEnd = formula.CaretIndex;
        window.KeyPress(Key.Back, RawInputModifiers.None, PhysicalKey.Backspace, null); window.KeyRelease(Key.Back, RawInputModifiers.None, PhysicalKey.Backspace, null); await flush();
        check(formula.Text == "مرحب", "Native spreadsheet Backspace removes one Arabic character while editing");
        formula.Text = "=SUM(A2:A3)"; await flush(); var grid = Grid();
        check(AutomationProperties.GetName(grid)?.Contains("=SUM(A2:A3)", StringComparison.Ordinal) == true, "The native target cell exposes its in-progress formula instead of a stale calculated value");
        formula.Text = "123.5"; await vm.ApplyDraftsAsync();
        check(!vm.HasLocalDraft && vm.SelectedWorksheet!.Cells.Single(c => c.Id == "A1").Text == "123.5", "Applying immediately after editing commits the latest formula-bar text without leaving a stale draft");
        byte[] picture;
        using (var surface = SKSurface.Create(new SKImageInfo(60, 30))) { surface.Canvas.Clear(SKColors.Red); using var paint = new SKPaint { Color = SKColors.Blue }; surface.Canvas.DrawRect(30, 0, 30, 30, paint); using var image = surface.Snapshot(); using var encoded = image.Encode(SKEncodedImageFormat.Png, 100); picture = encoded.ToArray(); }
        await vm.ExecuteAsync("set_row_height", new() { ["sheetId"] = "1", ["index"] = 4, ["height"] = 90 });
        await vm.ExecuteAsync("set_column_width", new() { ["sheetId"] = "1", ["index"] = 2, ["width"] = 22 });
        await vm.ExecuteAsync("insert_image", new() { ["sheetId"] = "1", ["kind"] = "cell", ["address"] = "B4", ["base64"] = Convert.ToBase64String(picture) });
        await vm.ExecuteAsync("insert_image", new() { ["sheetId"] = "1", ["address"] = "E4", ["width"] = 140, ["height"] = 70, ["base64"] = Convert.ToBase64String(picture) });
        try { await Wait(() => ImagePixels() > 1500); }
        catch
        {
            SaveFrame("sheets-native-image-failure.png");
            Console.WriteLine("WORKSHEET IMAGE DIAGNOSTIC revision=" + vm.Revision + " grid=" + Grid().Bounds + " pixelCount=" + ImagePixels() + " images=" + vm.Structure["sheets"]![0]!["images"]?.ToJsonString());
            throw;
        }
        check(ImagePixels() > 1500, "Native worksheet canvas paints actual in-cell and anchored image pixels");
        SaveFrame("sheets-native-images.png"); var view = window.GetVisualDescendants().OfType<SpreadsheetEditorView>().First(); var pdf = await view.GetPdfAsync(CancellationToken.None);
        using (var parsed = UglyToad.PdfPig.PdfDocument.Open(pdf)) check(parsed.GetPages().Sum(p => p.NumberOfImages) >= 2, "The real worksheet editor PDF snapshot contains both native pictures");
        await vm.ExecuteAsync("import_delimited", new() { ["sheetId"] = "1", ["address"] = "A12", ["content"] = "Region,Quarter,Sales\nNorth,Q1,10\nSouth,Q1,20\nNorth,Q2,30\nSouth,Q2,40" });
        await vm.ExecuteAsync("create_pivot", new() { ["sheetId"] = "1", ["range"] = "A12:C16", ["address"] = "E12", ["name"] = "PreviewPivot", ["rowFields"] = new JsonArray("Region"), ["columnFields"] = new JsonArray("Quarter"), ["values"] = new JsonArray(new JsonObject { ["field"] = "Sales", ["aggregate"] = "sum" }), ["grandTotals"] = false });
        await Wait(() => vm.Structure["sheets"]![0]!["pivots"] is JsonArray { Count: > 0 });
        var pivot = vm.Structure["sheets"]![0]!["pivots"]![0]!["id"]!.ToString();
        await vm.ExecuteAsync("create_slicer", new() { ["sheetId"] = "1", ["pivotId"] = pivot, ["field"] = "Region", ["address"] = "J12" }); await Wait(() => vm.Structure["sheets"]![0]!["slicers"] is JsonArray { Count: > 0 }); await flush();
        var objects = window.GetVisualDescendants().OfType<Expander>().Single(e => e.Header?.ToString()?.StartsWith("Charts, pivots and slicers", StringComparison.Ordinal) == true); objects.IsExpanded = true;
        await Wait(() => objects.GetVisualDescendants().OfType<CheckBox>().Any(c => c.Content?.ToString() == "South"));
        var south = objects.GetVisualDescendants().OfType<CheckBox>().Single(c => c.Content?.ToString() == "South");
        var point = south.TranslatePoint(new Point(12, south.Bounds.Height / 2), window) ?? throw new InvalidOperationException("The slicer member is detached.");
        window.MouseDown(point, MouseButton.Left); window.MouseUp(point, MouseButton.Left); await flush();
        check(south.IsChecked == false, "The visible slicer member responds to an actual native pointer click");
        var before = vm.Revision; var apply = Button(objects, "Apply selection"); apply.BringIntoView(); await flush();
        var applyPoint = apply.TranslatePoint(new Point(apply.Bounds.Width / 2, apply.Bounds.Height / 2), window) ?? throw new InvalidOperationException("The slicer Apply button is detached.");
        window.MouseDown(applyPoint, MouseButton.Left); window.MouseUp(applyPoint, MouseButton.Left);
        try { await Wait(() => vm.Revision > before && vm.Structure["sheets"]![0]!["slicers"]![0]!["items"]!.AsArray().Count(n => n!["selected"]!.GetValue<bool>()) == 1); }
        catch { SaveFrame("sheets-native-slicer-failure.png"); Console.WriteLine("SLICER DIAGNOSTIC before=" + before + " revision=" + vm.Revision + " state=" + vm.Structure["sheets"]![0]!["slicers"]?.ToJsonString()); throw; }
        var worksheet = vm.Structure["sheets"]![0]!.AsObject(); var row = worksheet["cells"]!.AsArray().OfType<JsonObject>().Single(c => c["address"]!.ToString() == "E13");
        check(row["value"]!.ToString() == "North" && worksheet["slicers"]![0]!["items"]!.AsArray().Count(n => n!["selected"]!.GetValue<bool>()) == 1, "Visible slicer checkboxes and Apply filter the real native pivot summary");
        check(window.GetVisualDescendants().OfType<Expander>().Single(e => e.Header?.ToString()?.StartsWith("Charts, pivots and slicers", StringComparison.Ordinal) == true).IsExpanded, "Slicer controls remain expanded after their document refresh");
        var formulaBounds = window.GetVisualDescendants().OfType<TextBox>().Single(box => box.Name == "NawaSpreadsheetFormula");
        check((Grid().TranslatePoint(new Point(), window)?.Y ?? 0) >= (formulaBounds.TranslatePoint(new Point(0, formulaBounds.Bounds.Height), window)?.Y ?? 0), "Expanded worksheet objects never paint the grid over the formula bar");
        SaveFrame("sheets-native-slicer.png"); await vm.SaveAsync(); await flush();

        Control Grid() => window.GetVisualDescendants().OfType<Control>().Single(c => c.Name == "NawaSpreadsheetGrid");
        int ImagePixels()
        {
            using var frame = window.CaptureRenderedFrame(); if (frame is null) return 0; using var memory = new MemoryStream(); frame.Save(memory, Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default); using var bitmap = SKBitmap.Decode(memory.ToArray()); var grid = Grid(); var origin = grid.TranslatePoint(new Point(), window) ?? default; var sx = bitmap.Width / window.Bounds.Width; var sy = bitmap.Height / window.Bounds.Height; var matches = 0;
            for (var y = Math.Max(0, (int)(origin.Y * sy)); y < Math.Min(bitmap.Height, (int)((origin.Y + grid.Bounds.Height) * sy)); y++) for (var x = Math.Max(0, (int)(origin.X * sx)); x < Math.Min(bitmap.Width, (int)((origin.X + grid.Bounds.Width) * sx)); x++) { var color = bitmap.GetPixel(x, y); if (color.Red > 230 && color.Green < 20 && color.Blue < 20 || color.Blue > 230 && color.Red < 20 && color.Green < 20) matches++; }
            return matches;
        }
        void SaveFrame(string name) { using var frame = window.CaptureRenderedFrame() ?? throw new InvalidOperationException("No worksheet frame."); frame.Save(Path.Combine(output, name), Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default); }
        async Task Wait(Func<bool> ready) { for (var i = 0; i < 100; i++) { await flush(); if (ready()) return; } throw new TimeoutException("Native worksheet picture or slicer interaction did not complete."); }
    }
    public static async Task SlidesAsync(DocumentTabViewModel vm, Window window, string output, Action<bool, string> check, Func<Task> flush)
    {
        var view = window.GetVisualDescendants().OfType<SlideEditorView>().Single(); var ribbon = view.GetVisualDescendants().OfType<TabControl>().Single(control => control.Name == "NawaSlidesRibbon"); ribbon.SelectedItem = ribbon.Items.OfType<TabItem>().Single(tab => tab.Header?.ToString() == "Slide Show"); await flush(); var narration = Button(view, "Narration and timing"); Click(narration); await flush(); var panel = (Control)((Flyout)narration.Flyout!).Content!;
        check(new[] { "Record narration", "Import WAV narration", "Remove slide narration" }.All(text => Button(panel, text).IsVisible), "Native Slides exposes one grouped narration workflow");
        Click(Button(panel, "Record narration")); await flush(); var recording = window.OwnedWindows.Single(w => w.Title == "Record slide narration");
        check(Button(recording, "Record").IsEnabled == OperatingSystem.IsWindows() && !Button(recording, "Use recording").IsEnabled, "Opening narration does not start capture and clearly exposes platform availability");
        using (var frame = recording.CaptureRenderedFrame() ?? throw new InvalidOperationException("No narration dialog frame.")) frame.Save(Path.Combine(output, "slides-native-narration.png"), Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
        recording.Close(); await flush(); narration.Flyout.Hide();
        var slide = vm.Structure["slides"]![0]!.AsObject(); await vm.ExecuteAsync("set_transition", new() { ["slideId"] = slide["id"]!.ToString(), ["type"] = "fade", ["durationMs"] = 200 });
        await vm.ExecuteAsync("set_shape_animation", new() { ["slideId"] = slide["id"]!.ToString(), ["shapeId"] = "2", ["type"] = "fade", ["trigger"] = "click", ["durationMs"] = 100 });
        for (var attempt = 0; attempt < 100; attempt++) { await flush(); if (vm.Structure["slides"]![0]!["playback"] is JsonObject playback && PresentationPlayback.Steps(playback) == 1) break; }
        var deck = vm.Structure["slides"]!.AsArray().OfType<JsonObject>().Select(s => (JsonObject)s.DeepClone()).ToArray();
        check(PresentationPlayback.Steps(deck[0]["playback"]!.AsObject()) == 1, "The native slideshow receives the actual saved click-animation timeline");
        var show = new SlideShowWindow(await vm.ReadBytesAsync(), deck, 1280, 720, 0, "Native timed preview", "en"); show.Show(window); await flush();
        Click(Button(show, "Next")); await flush(); check(show.GetVisualDescendants().OfType<TextBlock>().Any(text => text.Text?.StartsWith("1 / 2 · 1 / 1", StringComparison.Ordinal) == true), "The native slideshow consumes a click group before advancing the slide"); Click(Button(show, "Pause")); await flush(); check(Button(show, "Resume").IsVisible, "Native slideshow switches its real pause/resume controls"); Click(Button(show, "Resume")); await flush();
        using (var frame = show.CaptureRenderedFrame() ?? throw new InvalidOperationException("No native slideshow frame.")) frame.Save(Path.Combine(output, "slides-native-timeline.png"), Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
        show.Close(); await flush(); await SlideInkSmoke.RunAsync(vm, window, output, check, flush); await vm.SaveAsync();
    }
    private static Button Button(Control root, string text) => root.GetVisualDescendants().OfType<Button>().First(b => AutomationProperties.GetName(b) == text || b.Content?.ToString() == text);
    private static void Click(Button button) { if (!button.IsEnabled || !button.IsVisible) throw new InvalidOperationException("The native action is not available: " + button.Content); button.RaiseEvent(new RoutedEventArgs(Avalonia.Controls.Button.ClickEvent)); }
}
