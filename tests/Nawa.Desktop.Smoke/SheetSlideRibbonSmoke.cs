using System.IO.Compression;
using System.Text.Json.Nodes;
using System.Xml.Linq;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using AvaloniaRichEditor.Controls;
using Nawa.Desktop.Views;
using Nawa.Desktop.Controls;
using Nawa.Documents;
using Nawa.Presentation.Infrastructure;
using Nawa.Presentation.ViewModels;

namespace Nawa.Desktop.Smoke;

/// <summary>Invokes actual native ribbon controls and observes persisted document/session state.</summary>
public static class SheetSlideRibbonSmoke
{
    public static async Task SheetsAsync(DocumentTabViewModel vm, Window window, Action<bool, string> check, Func<Task> flush)
    {
        var originalWidth = window.Width; var editable = vm.CanSave; window.Width = 1850; await flush(); await vm.PrepareChatSnapshotAsync();
        try
        {
            SelectTab(window, "NawaSheetsRibbon", "Home"); await flush();
            var address = Controls<TextBox>(window).Single(box => AutomationProperties.GetName(box) == "Cell or range address"); var originalRange = address.Text;
            await SelectRange("A1:B2");
            var currentUnderline = Cell("A1")?["style"].Bool("underline") == true; var revision = vm.Revision;
            PointerClick(window, Button(window, "Underline")); await Wait(() => vm.Revision > revision && Cell("A1")?["style"].Bool("underline") != currentUnderline, flush);
            check(new[] { "A1", "B1", "A2", "B2" }.All(cell => Cell(cell)?["style"].Bool("underline") == !currentUnderline), "Sheets ribbon underline applies to the actual selected range through a native pointer click");
            await Wait(() => Button(window, "Underline").Classes.Contains("ribbon-checked") == !currentUnderline, flush);
            check(Button(window, "Underline").Classes.Contains("ribbon-checked") == !currentUnderline, "Sheets ribbon checked formatting state survives document refresh");
            var sizes = Controls<ComboBox>(window).Single(control => control.Name == "NawaSheetFontSize"); revision = vm.Revision; sizes.SelectedItem = "18";
            await Wait(() => vm.Revision > revision && Cell("A1")?["style"].Number("fontSize") == 18, flush);
            check(Cell("B2")?["style"].Number("fontSize") == 18 && Controls<ComboBox>(window).Single(control => control.Name == "NawaSheetFontSize").SelectedItem?.ToString() == "18", "Sheets font size selector applies and reflects saved range formatting");
            var styles = Button(window, "Cell styles"); await Activate(styles); await flush(); var popup = (Control)((Flyout)styles.Flyout!).Content!;
            var good = Button(popup, "Good"); revision = vm.Revision; await Activate(good);
            await Wait(() => vm.Revision > revision && Cell("A1")?["style"].Text("background").EndsWith("C6EFCE", StringComparison.OrdinalIgnoreCase) == true, flush);
            check(Cell("B2")?["style"].Text("foreground").EndsWith("006100", StringComparison.OrdinalIgnoreCase) == true, "Sheets cell-style gallery applies its displayed foreground and fill to the native workbook"); styles.Flyout?.Hide();
            vm.UpdateDescriptor(new() { ["canSave"] = false }); await flush(); await flush();
            check(!Controls<ComboBox>(window).Single(control => control.Name == "NawaSheetFont").IsEnabled && !Controls<Button>(window).Single(button => button.Name == "NawaSheetPaste").IsEnabled && Button(window, "Copy").IsEnabled, "Sheets capability changes disable editing controls while retaining Copy");
            vm.UpdateDescriptor(new() { ["canSave"] = editable }); await flush(); await flush(); await SelectRange(originalRange ?? "A1");

            JsonObject? Cell(string name) => vm.Structure["sheets"].Objects().First(sheet => sheet.Text("id") == vm.SelectedWorksheet!.Id)["cells"].Objects().FirstOrDefault(cell => cell.Text("address") == name);
            async Task SelectRange(string range)
            {
                var box = Controls<TextBox>(window).Single(control => AutomationProperties.GetName(control) == "Cell or range address"); box.Focus(); box.Text = range;
                window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null); window.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null); await flush();
            }
        }
        finally { vm.UpdateDescriptor(new() { ["canSave"] = editable }); window.Width = originalWidth; await flush(); }
    }

    public static async Task SlidesAsync(DocumentTabViewModel vm, Window window, Action<bool, string> check, Func<Task> flush)
    {
        var originalWidth = window.Width; var editable = vm.CanSave; window.Width = 1850; await flush(); await vm.PrepareChatSnapshotAsync();
        try
        {
            var view = Controls<SlideEditorView>(window).Single(); SelectTab(window, "NawaSlidesRibbon", "Home"); await flush();
            var canvas = Controls<Canvas>(view).Single(control => control.Name == "NawaSlideCanvas");
            var blank = canvas.TranslatePoint(new Point(canvas.Width * .98, canvas.Height * .98), window) ?? throw new InvalidOperationException("Slide canvas is detached.");
            window.MouseDown(blank, MouseButton.Left); window.MouseUp(blank, MouseButton.Left); await flush();
            check(!Controls<Button>(view).Single(button => button.Name == "NawaSlideCopyText").IsEnabled && !Controls<ComboBox>(view).Single(control => control.Name == "NawaSlideFont").IsEnabled, "Slides disables text formatting and Copy text when no text object is selected");
            var slide = ((JsonObject)Controls<ListBox>(view).Single().SelectedItem!).Text("id");
            var clipboard = window.Clipboard ?? throw new InvalidOperationException("The native clipboard is unavailable."); const string text = "Ribbon 日本語 العربية"; await clipboard.SetTextAsync(text);
            var revision = vm.Revision; PointerClick(window, Controls<Button>(view).Single(button => button.Name == "NawaSlidePasteText"));
            await Wait(() => vm.Revision > revision && Current()["shapes"].Objects().Any(shape => shape.Text("text") == text), flush);
            var pasted = Current()["shapes"].Objects().Last(shape => shape.Text("text") == text); var pastedId = pasted.Text("id");
            check(pasted.Text("kind") == "text", "Slides Paste text inserts actual multilingual text into a native editable text box");
            await Wait(() => Controls<ListBox>(view).Single().SelectedItem is JsonObject rendered && rendered["shapes"].Objects().Any(shape => shape.Text("id") == pastedId), flush);
            var point = canvas.TranslatePoint(new Point((pasted.Number("x") + pasted.Number("width") / 2) * 96, (pasted.Number("y") + pasted.Number("height") / 2) * 96), window) ?? throw new InvalidOperationException("The pasted shape is detached.");
            window.MouseDown(point, MouseButton.Left); window.MouseUp(point, MouseButton.Left); await flush();
            await Wait(() => Controls<Button>(view).Single(button => button.Name == "NawaSlideCopyText").IsEnabled, flush);
            revision = vm.Revision; PointerClick(window, Button(view, "Bold")); await Wait(() => vm.Revision > revision && Pasted()["paragraphs"].Objects().SelectMany(paragraph => paragraph["runs"].Objects()).Where(run => run.Text("text").Length > 0).All(run => run.Bool("bold")), flush);
            await Wait(() => Button(view, "Bold").Classes.Contains("ribbon-checked"), flush); check(Button(view, "Bold").Classes.Contains("ribbon-checked"), "Slides ribbon font state follows the selected object's saved text formatting");
            await clipboard.SetTextAsync("Clipboard sentinel before Copy text");
            var copy = Controls<Button>(view).Single(button => button.Name == "NawaSlideCopyText"); var copyClicks = 0;
            void ObserveCopy(object? sender, RoutedEventArgs args) => copyClicks++;
            copy.AddHandler(Avalonia.Controls.Button.ClickEvent, ObserveCopy, RoutingStrategies.Bubble, handledEventsToo: true);
            try { PointerClick(window, copy); await flush(); }
            finally { copy.RemoveHandler(Avalonia.Controls.Button.ClickEvent, ObserveCopy); }
            var copiedText = await clipboard.TryGetTextAsync();
            if (copiedText != text) Console.WriteLine($"SLIDES COPY INPUT clicks={copyClicks}, top={TopLevel.GetTopLevel(copy)?.GetType().Name}, focused={window.FocusManager?.GetFocusedElement()?.GetType().Name}, enabled={copy.IsEffectivelyEnabled}, revision={vm.Revision}, clipboard={copiedText}, shellError={(window.DataContext as ShellViewModel)?.Error}");
            check(copyClicks == 1 && copiedText == text, "Slides Copy text uses the actual system clipboard and preserves multilingual content");
            var selectedStart = text.IndexOf("日本語", StringComparison.Ordinal); var selectedText = text[selectedStart..]; var remainingText = text[..selectedStart];
            canvas.Focus(); window.KeyPress(Key.F2, RawInputModifiers.None, PhysicalKey.F2, null); window.KeyRelease(Key.F2, RawInputModifiers.None, PhysicalKey.F2, null);
            await Wait(() => Controls<RichEditor>(view).Any(control => control.Name == "NawaSlideTextEditor"), flush);
            var objectText = Controls<RichEditor>(view).Single(control => control.Name == "NawaSlideTextEditor");
            check(objectText.FindNext(selectedText, true) && objectText.HasSelection, "Slides opens the actual in-place rich-text selection for multilingual clipboard commands");
            await clipboard.SetTextAsync("Clipboard sentinel before selected Copy text");
            PointerClick(window, Controls<Button>(view).Single(button => button.Name == "NawaSlideCopyText")); await flush();
            check(await clipboard.TryGetTextAsync() == selectedText && objectText.HasSelection,
                "Slides ribbon Copy retains the native in-place selection and copies only the selected multilingual characters");
            revision = vm.Revision; var cut = Controls<Button>(view).Single(button => button.Name == "NawaSlideCutText"); var cutClicks = 0;
            void ObserveCut(object? sender, RoutedEventArgs args) => cutClicks++;
            cut.AddHandler(Avalonia.Controls.Button.ClickEvent, ObserveCut, RoutingStrategies.Bubble, handledEventsToo: true);
            try
            {
                PointerClick(window, cut);
                await Wait(() => vm.HasLocalDraft && objectText.GetPlainText().TrimEnd('\n', '\r') == remainingText, flush);
                await vm.ApplyDraftsAsync(); await Wait(() => vm.Revision > revision && Pasted().Text("text") == remainingText, flush);
            }
            catch (TimeoutException error)
            {
                throw new TimeoutException($"Slides Cut did not complete: clicks={cutClicks}, revision={revision}->{vm.Revision}, canSave={vm.CanSave}, draft={vm.HasLocalDraft}, text={Pasted().Text("text")}, shellError={(window.DataContext as ShellViewModel)?.Error}.", error);
            }
            finally { cut.RemoveHandler(Avalonia.Controls.Button.ClickEvent, ObserveCut); }
            check(vm.CanUndo && await clipboard.TryGetTextAsync() == selectedText, "Slides Cut removes only the selected characters as a native undoable edit after the clipboard write");
            await vm.Undo.ExecuteAsync(); await Wait(() => Pasted().Text("text") == text, flush);
            check(Pasted().Text("text") == text, "Undo restores the exact text removed by the Slides ribbon");
            vm.UpdateDescriptor(new() { ["canSave"] = false }); await flush();
            check(!Controls<Button>(view).Single(button => button.Name == "NawaSlidePasteText").IsEnabled && !Controls<Button>(view).Single(button => button.Name == "NawaSlideCutText").IsEnabled && Controls<Button>(view).Single(button => button.Name == "NawaSlideCopyText").IsEnabled, "Slides capability changes disable Paste and Cut while retaining selected-text Copy");
            vm.UpdateDescriptor(new() { ["canSave"] = editable }); await flush();
            SelectTab(window, "NawaSlidesRibbon", "Insert"); await flush(); var shapes = Button(view, "Shapes"); await Activate(shapes); await flush(); var gallery = (Control)((Flyout)shapes.Flyout!).Content!;
            revision = vm.Revision; await Activate(Controls<Button>(gallery).Single(button => button.Name == "NawaSlideShape_star5")); await Wait(() => vm.Revision > revision && Current()["shapes"].Objects().Any(shape => shape.Text("geometry") == "star5"), flush);
            check(Current()["shapes"].Objects().Last(shape => shape.Text("geometry") == "star5")["paths"] is JsonArray { Count: > 0 }, "Slides shape-gallery selection inserts the same native geometry used by its thumbnail"); shapes.Flyout?.Hide();
            SelectTab(window, "NawaSlidesRibbon", "Design"); await flush(); revision = vm.Revision; await Activate(Controls<Button>(view).Single(button => button.Name == "NawaSlideTheme_ion")); await Wait(() => vm.Revision > revision, flush);
            using (var bytes = new MemoryStream(await vm.ReadBytesAsync())) using (var archive = new ZipArchive(bytes, ZipArchiveMode.Read))
            {
                XNamespace drawing = "http://schemas.openxmlformats.org/drawingml/2006/main";
                XNamespace contentTypes = "http://schemas.openxmlformats.org/package/2006/content-types";
                using var typeInput = archive.GetEntry("[Content_Types].xml")!.Open();
                // A master's theme may be under slideMasters/theme or another legal
                // package path. Inspect registered theme parts, not a guessed folder.
                var themeParts = XDocument.Load(typeInput).Root!.Elements(contentTypes + "Override")
                    .Where(part => (string?)part.Attribute("ContentType") == "application/vnd.openxmlformats-officedocument.theme+xml")
                    .Select(part => part.Attribute("PartName")!.Value.TrimStart('/')).Distinct().ToArray();
                var themeMatches = themeParts.Length > 0;
                foreach (var part in themeParts)
                {
                    using var input = archive.GetEntry(part)!.Open(); var xml = XDocument.Load(input);
                    themeMatches &= xml.Root?.Name == drawing + "theme" && xml.Descendants(drawing + "accent1").Any(accent => string.Equals((string?)accent.Element(drawing + "srgbClr")?.Attribute("val"), OfficeThemePresets.Get("ion").Colors["accent1"], StringComparison.OrdinalIgnoreCase));
                }
                check(themeMatches, "Slides visual theme gallery updates the real presentation theme package");
            }
            await vm.ExecuteAsync("set_transition", new() { ["slideId"] = slide, ["type"] = "fade", ["durationMs"] = 800, ["advanceAfterMs"] = 4321, ["advanceOnClick"] = false }); await flush();
            SelectTab(window, "NawaSlidesRibbon", "Transitions"); await flush(); revision = vm.Revision; await Activate(Controls<Button>(view).Single(button => button.Name == "NawaSlideTransition_push")); await Wait(() => vm.Revision > revision && Current().Text("transition") == "push", flush);
            check(Current()["playback"]?["transition"].Number("advanceAfterMs") == 4321 && Current()["playback"]?["transition"].Bool("advanceOnClick") == false, "Slides transition-gallery changes preserve existing automatic and click-advance settings");
            SelectTab(window, "NawaSlidesRibbon", "Home"); await flush();

            JsonObject Current() => vm.Structure["slides"].Objects().Single(item => item.Text("id") == slide);
            JsonObject Pasted() => Current()["shapes"].Objects().Single(item => item.Text("id") == pastedId);
        }
        finally { vm.UpdateDescriptor(new() { ["canSave"] = editable }); window.Width = originalWidth; await flush(); }
    }

    public static async Task SlideWorkspaceAsync(DocumentTabViewModel vm, Window window, Action<bool, string> check, Func<Task> flush)
    {
        var originalWidth = window.Width; var shell = window.DataContext as ShellViewModel; var wasCollapsed = shell?.IsNavigationCollapsed ?? true; var hadChat = shell?.IsChatSidebarOpen ?? false;
        try
        {
            if (shell is not null && !shell.IsNavigationCollapsed) await shell.ToggleNavigationAsync();
            window.Width = 1500; await vm.OpenFileChat.ExecuteAsync(); await flush();
            var view = Controls<SlideEditorView>(window).Single(); var canvas = Controls<Canvas>(view).Single(control => control.Name == "NawaSlideCanvas");
            var selectedSlide = ((JsonObject)Controls<ListBox>(view).Single().SelectedItem!).Text("id");
            var shape = vm.Structure["slides"].Objects().Single(slide => slide.Text("id") == selectedSlide)["shapes"].Objects().Last(item => item.Bool("editable") && item.Text("kind") == "text" && item.Text("text").Length > 0);
            var shapeId = shape.Text("id"); var originalText = shape.Text("text");
            var point = canvas.TranslatePoint(new Point((shape.Number("x") + shape.Number("width") / 2) * 96, (shape.Number("y") + Math.Min(.3, shape.Number("height") / 2)) * 96), window) ?? throw new InvalidOperationException("The slide canvas is detached.");
            window.MouseDown(point, MouseButton.Left); window.MouseUp(point, MouseButton.Left); await flush();
            var pane = Controls<Expander>(view).Single(control => control.Name == "NawaSlideFormatPane"); pane.IsExpanded = true; await flush();
            var scroll = (ScrollViewer)pane.Content!; var summary = Controls<TextBox>(scroll).Single(control => control.Name == "NawaSlideObjectText");
            check(summary.Text == originalText && summary.IsReadOnly, "The Slides inspector describes the pointer-selected object while text editing belongs to the slide canvas");
            canvas.Focus(); window.KeyPress(Key.F2, RawInputModifiers.None, PhysicalKey.F2, null); window.KeyRelease(Key.F2, RawInputModifiers.None, PhysicalKey.F2, null);
            await Wait(() => Controls<RichEditor>(view).Any(control => control.Name == "NawaSlideTextEditor"), flush);
            var editor = Controls<RichEditor>(view).Single(control => control.Name == "NawaSlideTextEditor"); var start = Math.Min(2, originalText.Length); var end = Math.Min(7, originalText.Length);
            check(end > start && editor.FindNext(originalText[start..end], true), "The in-place editor selects actual source characters before the responsive workspace is resized");
            window.Width = 900; await flush(); await flush();
            check(view.Bounds.Width < 820 && Grid.GetRow(pane) == 2 && !pane.IsExpanded, "Narrow Slides moves the same inspector to a collapsed bottom task pane");
            var viewport = Controls<Control>(view).Single(control => control.Name == "NawaSlideCanvasViewport");
            check(viewport.Bounds.Width > 180 && viewport.Bounds.Height > 180, "Narrow Slides retains a useful rendered canvas with live file chat open");
            await TogglePane();
            check(pane.IsExpanded && ReferenceEquals(scroll, pane.Content) && ReferenceEquals(editor, Controls<RichEditor>(view).Single(control => control.Name == "NawaSlideTextEditor")) && editor.HasSelection,
                "Opening the bottom inspector retains the selected object, in-place rich editor and text selection");
            editor.FocusDocumentEnd(); window.KeyTextInput(" — pane edit"); await flush();
            check(vm.HasLocalDraft && editor.GetPlainText().TrimEnd('\n', '\r') == originalText + " — pane edit", "Native canvas text input updates the selected rich-text draft while file chat and the responsive inspector are open");
            window.Width = 1500; await flush(); await flush();
            check(Grid.GetRow(pane) == 1 && Grid.GetColumn(pane) == 2 && ReferenceEquals(scroll, pane.Content) && ReferenceEquals(editor, Controls<RichEditor>(view).Single(control => control.Name == "NawaSlideTextEditor")) && editor.GetPlainText().TrimEnd('\n', '\r') == originalText + " — pane edit",
                "Widening Slides restores the right inspector while preserving the native on-canvas editor and its rich-text draft");
            window.Width = 900; await flush(); await flush(); check(pane.IsExpanded, "The narrow inspector remembers its open state across a wide/narrow resize");
            await TogglePane(); check(!pane.IsExpanded, "The narrow Format object header closes its native task pane");
            await TogglePane(); await vm.ApplyDraftsAsync(); await Wait(() => vm.Structure["slides"].Objects().Single(slide => slide.Text("id") == selectedSlide)["shapes"].Objects().Single(item => item.Text("id") == shapeId).Text("text") == originalText + " — pane edit", flush);
            check(!vm.HasLocalDraft && vm.CanUndo, "An in-place rich edit after pane moves commits through the existing undoable native document session");
            await vm.Undo.ExecuteAsync(); await flush();

            async Task TogglePane()
            {
                var header = Controls<ToggleButton>(pane).First(control => ReferenceEquals(control.TemplatedParent, pane)); PointerClick(window, header); await flush(); await flush();
            }
        }
        finally
        {
            window.Width = originalWidth;
            if (shell is not null) { if (!hadChat) shell.HideChatSidebar.Execute(null); if (shell.IsNavigationCollapsed != wasCollapsed) await shell.ToggleNavigationAsync(); }
            await flush();
        }
    }

    public static async Task FileIconDirectionAsync(Window owner, Action<bool, string> check, Func<Task> flush)
    {
        var icon = ExplorerFileIcon.Create("unopened-presentation.pptx", "slides", false, 32);
        var window = new Window { Width = 180, Height = 120, FlowDirection = Avalonia.Media.FlowDirection.RightToLeft, Content = icon };
        try
        {
            window.Show(owner); await flush();
            var artwork = Controls<Canvas>(icon).Cast<Control>().FirstOrDefault() ?? Controls<Image>(icon).First();
            var first = artwork.TranslatePoint(default, window); var next = artwork.TranslatePoint(new Point(10, 0), window);
            check(window.FlowDirection == Avalonia.Media.FlowDirection.RightToLeft && icon.FlowDirection == Avalonia.Media.FlowDirection.LeftToRight && first is not null && next is not null && next.Value.X > first.Value.X,
                "File-type artwork preserves its pixel and letter direction inside an actual RTL native window");
        }
        finally { window.Close(); await flush(); }
    }

    private static IEnumerable<T> Controls<T>(Control root) where T : Control => root.GetVisualDescendants().OfType<T>();
    private static Button Button(Control root, string label) => Controls<Button>(root).First(button => AutomationProperties.GetName(button) == label || button.Content?.ToString() == label);
    private static void SelectTab(Window window, string ribbon, string title)
    { var tabs = Controls<TabControl>(window).Single(control => control.Name == ribbon); tabs.SelectedItem = tabs.Items.OfType<TabItem>().Single(tab => tab.Header?.ToString() == title); }
    private static void PointerClick(Window window, Button button)
    {
        if (!button.IsEffectivelyEnabled || !button.IsEffectivelyVisible) throw new InvalidOperationException("Ribbon action unavailable: " + AutomationProperties.GetName(button));
        var top = TopLevel.GetTopLevel(button) ?? throw new InvalidOperationException("Ribbon action is detached.");
        var point = button.TranslatePoint(new Point(button.Bounds.Width / 2, button.Bounds.Height / 2), top) ?? throw new InvalidOperationException("Ribbon action is not arranged.");
        top.MouseMove(point); top.MouseDown(point, MouseButton.Left); top.MouseUp(point, MouseButton.Left);
    }
    private static async Task Activate(Button button)
    {
        if (!button.IsEnabled || !button.IsEffectivelyVisible) throw new InvalidOperationException("Ribbon action unavailable: " + AutomationProperties.GetName(button));
        if (button.Command is AsyncCommand command) await command.ExecuteAsync(button.CommandParameter);
        else button.RaiseEvent(new RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
    }
    private static async Task Wait(Func<bool> ready, Func<Task> flush)
    { for (var attempt = 0; attempt < 150; attempt++) { await flush(); if (ready()) return; } throw new TimeoutException("The native ribbon operation did not reach its expected document state."); }
}
