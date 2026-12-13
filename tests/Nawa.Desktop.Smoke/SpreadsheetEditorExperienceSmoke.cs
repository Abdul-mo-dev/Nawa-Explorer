using System.Text.Json.Nodes;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.VisualTree;
using Nawa.Desktop.Views;
using Nawa.Presentation.ViewModels;
using SkiaSharp;

namespace Nawa.Desktop.Smoke;

/// <summary>Uses real key/pointer events against the native cell editor, headers and fill handle.</summary>
public static class SpreadsheetEditorExperienceSmoke
{
    public static async Task RunAsync(DocumentTabViewModel vm, Window window, Action<bool, string> check, Func<Task> flush)
    {
        await SelectRange("A1");
        check(CellInk(1, 1) > 20, "The selected 18-point cell text remains visible inside a short row instead of disappearing from the native grid");
        await SelectRange("J20"); Press(Key.F2); await flush();
        var editor = Controls<TextBox>().Single(box => box.Name == "NawaSheetCellEditor");
        check(editor.IsVisible && editor.IsKeyboardFocusWithin && editor.Bounds.Width > 20, "F2 opens an actual focused native text editor inside the selected worksheet cell");
        window.KeyTextInput("日本語 العربية"); await flush();
        check(vm.HasLocalDraft && Controls<TextBox>().Single(box => box.Name == "NawaSpreadsheetFormula").Text == editor.Text, "The in-cell editor and formula bar share the same multilingual draft");
        var revision = vm.Revision; Press(Key.Enter); await Wait(() => vm.Revision > revision && Cell("J20")?["value"]?.ToString() == "日本語 العربية");
        check(!Controls<TextBox>().Single(box => box.Name == "NawaSheetCellEditor").IsVisible && !vm.HasLocalDraft, "Enter commits the native cell edit and closes the overlay");
        await SelectRange("J20"); Press(Key.F2); await flush(); window.KeyTextInput(" discarded"); await flush(); Press(Key.Escape); await flush();
        check(!vm.HasLocalDraft && Cell("J20")?["value"]?.ToString() == "日本語 العربية", "Escape cancels an in-cell draft without changing its saved value");
        var selection = Controls<SpreadsheetEditorView>().Single().CaptureSelection();
        check(selection?["range"]?.ToString() == "J20" && selection["text"]?.ToString().Contains("日本語 العربية", StringComparison.Ordinal) == true && selection["revision"]?.GetValue<long>() == vm.Revision, "Sheet chat capture uses the actual current cell/range, text and document revision");
        Press(Key.C, RawInputModifiers.Control); await flush(); await flush();
        check(await window.Clipboard!.TryGetTextAsync() == "日本語 العربية", "Grid Copy exposes the actual selected cell through the platform clipboard");

        await window.Clipboard!.SetTextAsync("=2+2\tliteral"); await SelectRange("M20");
        var special = Controls<Button>().Single(button => AutomationProperties.GetName(button) == "Paste special");
        special.BringIntoView(); await flush(); Click(special); await flush();
        var popup = (Control)((Flyout)special.Flyout!).Content!;
        var values = popup.GetVisualDescendants().OfType<Button>().Single(button => AutomationProperties.GetName(button) == "Values");
        revision = vm.Revision; Click(values); await Wait(() => vm.Revision > revision && Cell("M20")?["value"]?.ToString() == "=2+2");
        check(Cell("M20")?["formula"] is null && Cell("N20")?["value"]?.ToString() == "literal", "Values-only paste retains formula-looking plain text without clearing cells or evaluating it");
        special.Flyout?.Hide(); await flush();

        await vm.ExecuteAsync("set_cells", JsonNode.Parse("""{"sheetId":"1","cells":[{"address":"L1","value":3},{"address":"L2","value":6}]}""")!.AsObject()); await flush(); await flush();
        await SelectRange("L1:L2"); var grid = Grid();
        var cellBounds = grid.GetType().GetMethod("CellBounds")!.Invoke(grid, [2, 12, true]);
        if (cellBounds is not Rect bounds) throw new InvalidOperationException("The fill source cell is not visible.");
        var start = grid.TranslatePoint(new Point(bounds.Right - 1, bounds.Bottom - 1), window)!.Value;
        var end = grid.TranslatePoint(new Point(bounds.Center.X, bounds.Bottom + bounds.Height * 2.5), window)!.Value;
        revision = vm.Revision; window.MouseMove(start); window.MouseDown(start, MouseButton.Left); window.MouseMove(end); window.MouseUp(end, MouseButton.Left);
        await Wait(() => vm.Revision > revision && Cell("L5")?["value"]?.ToString() == "15");
        check(Cell("L3")?["value"]?.ToString() == "9" && Cell("L4")?["value"]?.ToString() == "12", "Dragging the actual fill handle extends the seed's arithmetic series in the workbook");
        await vm.Undo.ExecuteAsync(); await Wait(() => Cell("L5") is null);
        check(Cell("L2")?["value"]?.ToString() == "6", "A single undo removes the entire dragged fill and retains its source cells");
        await SelectRange("L1"); grid = Grid(); bounds = (Rect)grid.GetType().GetMethod("CellBounds")!.Invoke(grid, [1, 12, true])!;
        var header = grid.TranslatePoint(new Point(bounds.Center.X, 14), window)!.Value; window.MouseDown(header, MouseButton.Left); window.MouseUp(header, MouseButton.Left); await flush();
        check(Controls<TextBox>().Single(box => AutomationProperties.GetName(box) == "Cell or range address").Text == "L1:L1048576", "Clicking a real column header selects the entire column");
        await SelectRange("A1");

        IEnumerable<T> Controls<T>() where T : Control => window.GetVisualDescendants().OfType<T>();
        Control Grid() => Controls<Control>().Single(c => c.Name == "NawaSpreadsheetGrid");
        JsonObject? Cell(string address) => (vm.Structure["sheets"] as JsonArray)?.OfType<JsonObject>().Single(s => s["id"]?.ToString() == "1")["cells"]?.AsArray().OfType<JsonObject>().FirstOrDefault(c => c["address"]?.ToString() == address);
        int CellInk(int row, int column)
        {
            var currentGrid = Grid();
            var rect = ((Rect)currentGrid.GetType().GetMethod("CellBounds")!.Invoke(currentGrid, [row, column, true])!).Deflate(5);
            var origin = currentGrid.TranslatePoint(rect.TopLeft, window) ?? throw new InvalidOperationException("The rendered worksheet cell is detached.");
            using var rendered = window.CaptureRenderedFrame() ?? throw new InvalidOperationException("No worksheet text frame.");
            using var buffer = new MemoryStream(); rendered.Save(buffer, Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
            using var bitmap = SKBitmap.Decode(buffer.ToArray()); var sx = bitmap.Width / window.Bounds.Width; var sy = bitmap.Height / window.Bounds.Height; var ink = 0;
            for (var y = Math.Max(0, (int)(origin.Y * sy)); y < Math.Min(bitmap.Height, (int)((origin.Y + rect.Height) * sy)); y++)
                for (var x = Math.Max(0, (int)(origin.X * sx)); x < Math.Min(bitmap.Width, (int)((origin.X + rect.Width) * sx)); x++)
                { var color = bitmap.GetPixel(x, y); if (color.Red < 90 && color.Green < 180 && color.Blue < 150) ink++; }
            return ink;
        }
        void Press(Key key, RawInputModifiers modifiers = RawInputModifiers.None) { var physical = Enum.TryParse<PhysicalKey>(key.ToString(), out var parsed) ? parsed : PhysicalKey.None; window.KeyPress(key, modifiers, physical, null); window.KeyRelease(key, modifiers, physical, null); }
        static void Click(Control control)
        {
            var top = TopLevel.GetTopLevel(control) ?? throw new InvalidOperationException("The worksheet clipboard control is detached.");
            var point = control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), top) ?? throw new InvalidOperationException("The worksheet clipboard control is not arranged.");
            top.MouseDown(point, MouseButton.Left); top.MouseUp(point, MouseButton.Left);
        }
        async Task SelectRange(string range)
        {
            var address = Controls<TextBox>().Single(box => AutomationProperties.GetName(box) == "Cell or range address"); address.Focus(); address.Text = range; Press(Key.Enter); await flush(); await flush();
        }
        async Task Wait(Func<bool> ready) { for (var i = 0; i < 120; i++) { await flush(); if (ready()) return; } throw new TimeoutException("Native Sheets editing interaction did not complete."); }
    }
}
