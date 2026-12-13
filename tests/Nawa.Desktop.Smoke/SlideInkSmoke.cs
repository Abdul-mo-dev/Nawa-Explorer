using System.Text.Json.Nodes;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Nawa.Desktop.Views;
using Nawa.Presentation.ViewModels;

namespace Nawa.Desktop.Smoke;

public static class SlideInkSmoke
{
    public static async Task RunAsync(DocumentTabViewModel vm, Window window, string output, Action<bool, string> check, Func<Task> flush)
    {
        await vm.PrepareChatSnapshotAsync();
        var view = window.GetVisualDescendants().OfType<SlideEditorView>().Single();
        var ribbon = view.GetVisualDescendants().OfType<TabControl>().Single(control => control.Name == "NawaSlidesRibbon");
        ribbon.SelectedItem = ribbon.Items.OfType<TabItem>().Single(tab => tab.Header?.ToString() == "Draw"); await flush();
        var canvas = view.GetVisualDescendants().OfType<Canvas>().Single(control => control.Name == "NawaSlideCanvas");
        var slide = ((JsonObject)view.GetVisualDescendants().OfType<ListBox>().Single().SelectedItem!)["id"]!.ToString();
        JsonObject[] Ink() => vm.Structure["slides"]!.AsArray().OfType<JsonObject>().Single(item => item["id"]!.ToString() == slide)["shapes"]!.AsArray().OfType<JsonObject>().Where(shape => shape["ink"]?.GetValue<bool>() == true).ToArray();
        Point Point(double x, double y) => canvas.TranslatePoint(new(canvas.Width * x, canvas.Height * y), window) ?? throw new InvalidOperationException("The slide canvas is not arranged.");
        void Tool(string name) { var button = view.GetVisualDescendants().OfType<Button>().Single(button => button.Name == "NawaSlideInk_" + name); button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); }
        async Task Wait(Func<bool> ready) { for (var attempt = 0; attempt < 150; attempt++) { await flush(); if (ready()) return; } throw new TimeoutException("The native slide ink gesture did not commit."); }
        var count = Ink().Length; Tool("pen"); await flush();
        var start = Point(.18, .75); var middle = Point(.3, .75); var end = Point(.42, .75);
        window.MouseMove(start); window.MouseDown(start, MouseButton.Left); window.MouseMove(middle, RawInputModifiers.LeftMouseButton); window.MouseMove(end, RawInputModifiers.LeftMouseButton); window.MouseUp(end, MouseButton.Left);
        await Wait(() => Ink().Length == count + 1); check(Ink().Last()["inkTool"]!.ToString() == "pen", "Native Slides pointer drawing commits a real editable pen path");
        Tool("highlighter"); await flush(); start = Point(.18, .85); end = Point(.42, .85);
        window.MouseMove(start); window.MouseDown(start, MouseButton.Left); window.MouseMove(end, RawInputModifiers.LeftMouseButton); window.MouseUp(end, MouseButton.Left);
        await Wait(() => Ink().Length == count + 2); check(Ink().Last()["stroke"]!.ToString().Length == 9, "Native highlighter saves an alpha-blended stroke");
        using (var frame = window.CaptureRenderedFrame() ?? throw new InvalidOperationException("No native ink frame.")) frame.Save(Path.Combine(output, "slides-native-ink.png"), Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
        Tool("eraser"); await flush(); var erase = Point(.3, .75); window.MouseMove(erase); window.MouseDown(erase, MouseButton.Left); window.MouseUp(erase, MouseButton.Left);
        await Wait(() => Ink().Length == count + 1); check(Ink().Last()["inkTool"]!.ToString() == "highlighter", "Native stroke eraser removes the touched pen and retains other ink");
        await vm.Undo.ExecuteAsync(); await Wait(() => Ink().Length == count + 2); check(vm.CanRedo, "A complete native eraser gesture is one undoable session edit");
        Tool("select"); await flush();
    }
}
