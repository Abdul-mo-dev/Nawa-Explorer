using System.Text.Json.Nodes;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using Nawa.Documents;
using Nawa.Desktop.Views;
using Nawa.Presentation.ViewModels;

namespace Nawa.Desktop.Smoke;

/// <summary>Moves and resizes the real grid chart/slicer controls, then filters the native pivot.</summary>
public static class SpreadsheetDrawingInteractionSmoke
{
    public static async Task RunAsync(DocumentTabViewModel vm, Window window, string output, Action<bool, string> check, Func<Task> flush)
    {
        foreach (var expander in Controls<Expander>().Where(e => e.Header?.ToString()?.StartsWith("Charts, pivots and slicers", StringComparison.Ordinal) == true)) expander.IsExpanded = false;
        await flush();
        var address = Controls<TextBox>().Single(box => AutomationProperties.GetName(box) == "Cell or range address"); address.Focus(); address.Text = "A1"; Press(Key.Enter); await flush();
        if (Sheet()["slicers"] is not JsonArray { Count: > 0 })
        {
            await vm.ExecuteAsync("import_delimited", new() { ["sheetId"] = "1", ["address"] = "A12", ["content"] = "Region,Quarter,Sales\nNorth,Q1,10\nSouth,Q1,20\nNorth,Q2,30\nSouth,Q2,40" });
            await vm.ExecuteAsync("create_pivot", new() { ["sheetId"] = "1", ["range"] = "A12:C16", ["address"] = "E12", ["name"] = "CanvasSelectionPivot", ["rowFields"] = new JsonArray("Region"), ["columnFields"] = new JsonArray("Quarter"), ["values"] = new JsonArray(new JsonObject { ["field"] = "Sales", ["aggregate"] = "sum" }), ["grandTotals"] = false });
            await Wait(() => Sheet()["pivots"] is JsonArray { Count: > 0 });
            var pivotId = Sheet()["pivots"]!.AsArray().OfType<JsonObject>().Last()["id"]!.ToString();
            await vm.ExecuteAsync("create_slicer", new() { ["sheetId"] = "1", ["pivotId"] = pivotId, ["field"] = "Region", ["address"] = "J12" });
            await Wait(() => Sheet()["slicers"] is JsonArray { Count: > 0 });
        }
        var slicer = Sheet()["slicers"]!.AsArray().OfType<JsonObject>().First(); var slicerId = slicer["id"]!.ToString();
        await vm.ExecuteAsync("set_slicer_bounds", new() { ["sheetId"] = "1", ["slicerId"] = slicerId, ["address"] = "F3", ["width"] = 220, ["height"] = 200 }); await flush(); await flush();
        await vm.ExecuteAsync("import_delimited", new() { ["sheetId"] = "1", ["address"] = "A30", ["content"] = "Quarter,Revenue\nQ1,12\nQ2,20\nQ3,18" });
        await vm.ExecuteAsync("create_chart", new() { ["sheetId"] = "1", ["range"] = "A30:B33", ["type"] = "column", ["title"] = "Quarterly revenue", ["anchor"] = "B3" });
        await Wait(() => Sheet()["charts"]!.AsArray().OfType<JsonObject>().Any(item => item["title"]?.ToString() == "Quarterly revenue"));
        var chartId = Sheet()["charts"]!.AsArray().OfType<JsonObject>().Last(item => item["title"]?.ToString() == "Quarterly revenue")["id"]!.ToString();
        await vm.ExecuteAsync("set_chart_bounds", new() { ["sheetId"] = "1", ["chartId"] = chartId, ["address"] = "B3", ["width"] = 320, ["height"] = 190 }); await flush(); await flush();
        var frame = Frame("NawaSheetChartFrame", chartId); var original = Bounds("charts", chartId); var zoom = frame.Bounds.Width / original.Width;
        var start = frame.TranslatePoint(new Point(30, 12), window)!.Value; var end = start + new Vector(30, 20); var revision = vm.Revision;
        Drag(start, end); await Wait(() => vm.Revision > revision && Math.Abs(Bounds("charts", chartId).X - original.X - 30 / zoom) < .1);
        check(Controls<TabControl>().Single(t => t.Name == "NawaSheetsRibbon").SelectedItem is TabItem { Name: "NawaSheetChartFormat" }, "Selecting a real grid-anchored chart opens its contextual Chart Format ribbon");
        var capture = Controls<SpreadsheetEditorView>().Single().CaptureSelection();
        check(capture?["scope"]?.ToString() == "object" && capture["objectKind"]?.ToString() == "chart" && capture["objectId"]?.ToString() == chartId && capture["range"] is null && capture["text"]?.ToString().Contains("Quarterly revenue", StringComparison.Ordinal) == true,
            "Chart selection chat captures the actual chart identity, anchor, title and series rather than the previous cell selection");
        frame = Frame("NawaSheetChartFrame", chartId); original = Bounds("charts", chartId); zoom = frame.Bounds.Width / original.Width;
        start = frame.TranslatePoint(new Point(frame.Bounds.Width - 3, frame.Bounds.Height - 3), window)!.Value; end = start + new Vector(40, 30); revision = vm.Revision;
        Drag(start, end); await Wait(() => vm.Revision > revision && Math.Abs(Bounds("charts", chartId).Width - original.Width - 40 / zoom) < .1);
        check(Math.Abs(Bounds("charts", chartId).Height - original.Height - 30 / zoom) < .1, "Dragging the chart's visible resize handle persists its real DrawingML width and height");
        using (var rendered = window.CaptureRenderedFrame() ?? throw new InvalidOperationException("No native worksheet drawing frame.")) rendered.Save(Path.Combine(output, "sheets-native-chart-slicer-canvas.png"), Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
        await vm.Undo.ExecuteAsync(); await Wait(() => Math.Abs(Bounds("charts", chartId).Width - original.Width) < .1);
        check(Math.Abs(Bounds("charts", chartId).Height - original.Height) < .1, "A single undo restores the chart's entire resize transaction");
        frame = Frame("NawaSheetChartFrame", chartId); frame.Focus(); Press(Key.Delete); await Wait(() => !Sheet()["charts"]!.AsArray().OfType<JsonObject>().Any(c => c["id"]!.ToString() == chartId));

        // The full application keeps chat open, so F3 can lie beyond the
        // current worksheet viewport. Use the real address navigation before
        // translating its drawing coordinates into a pointer gesture.
        address = Controls<TextBox>().Single(box => AutomationProperties.GetName(box) == "Cell or range address");
        address.Focus(); address.Text = "F3"; Press(Key.Enter); await flush();
        frame = Frame("NawaSheetSlicerFrame", slicerId); original = Bounds("slicers", slicerId); zoom = frame.Bounds.Width / original.Width;
        start = frame.TranslatePoint(new Point(40, 12), window)!.Value; end = start + new Vector(20, 15); revision = vm.Revision;
        if (window.InputHitTest(start) is not Visual hit || !ReferenceEquals(hit, frame) && !frame.IsVisualAncestorOf(hit))
            throw new InvalidOperationException($"The slicer header is not the visible pointer target after worksheet navigation. point={start}, frame={frame.Bounds}, hit={window.InputHitTest(start)?.GetType().Name}.");
        Drag(start, end); await Wait(() => vm.Revision > revision && Math.Abs(Bounds("slicers", slicerId).Y - original.Y - 15 / zoom) < .1);
        check(Controls<TabControl>().Single(t => t.Name == "NawaSheetsRibbon").SelectedItem is TabItem { Name: "NawaSheetSlicerTools" }, "Dragging a native slicer header persists its anchor and selects the Slicer contextual ribbon");
        frame = Frame("NawaSheetSlicerFrame", slicerId);
        var south = frame.GetVisualDescendants().OfType<Button>().Single(b => (AutomationProperties.GetName(b) ?? "").EndsWith(": South", StringComparison.Ordinal));
        var member = south.TranslatePoint(new Point(south.Bounds.Width / 2, south.Bounds.Height / 2), window)!.Value; revision = vm.Revision;
        window.MouseDown(member, MouseButton.Left); window.MouseUp(member, MouseButton.Left);
        await Wait(() => vm.Revision > revision && Sheet()["slicers"]!.AsArray().OfType<JsonObject>().Single(s => s["id"]!.ToString() == slicerId)["items"]!.AsArray().OfType<JsonObject>().Single(i => i["selected"]!.GetValue<bool>())["label"]!.ToString() == "South");
        check(Sheet()["cells"]!.AsArray().OfType<JsonObject>().Single(c => c["address"]!.ToString() == "E13")["value"]!.ToString() == "South", "Clicking the actual grid slicer member immediately filters the underlying native pivot");
        await vm.SaveAsync(); await flush();

        IEnumerable<T> Controls<T>() where T : Control => window.GetVisualDescendants().OfType<T>();
        Border Frame(string name, string id) => Controls<Border>().Single(b => b.Name == name && b.Tag?.ToString() == id);
        JsonObject Sheet() => vm.Structure["sheets"]!.AsArray().OfType<JsonObject>().Single(s => s["id"]!.ToString() == "1");
        SpreadsheetImageRectangle Bounds(string collection, string id) => new SpreadsheetImageLayout(Sheet()).Bounds(Sheet()[collection]!.AsArray().OfType<JsonObject>().Single(m => m["id"]!.ToString() == id));
        void Press(Key key) { var physical = Enum.TryParse<PhysicalKey>(key.ToString(), out var parsed) ? parsed : PhysicalKey.None; window.KeyPress(key, RawInputModifiers.None, physical, null); window.KeyRelease(key, RawInputModifiers.None, physical, null); }
        void Drag(Point from, Point to) { window.MouseMove(from); window.MouseDown(from, MouseButton.Left); window.MouseMove(to); window.MouseUp(to, MouseButton.Left); }
        async Task Wait(Func<bool> ready) { for (var i = 0; i < 140; i++) { await flush(); if (ready()) return; } throw new TimeoutException("Native worksheet chart/slicer drawing interaction did not finish."); }
    }
}
