using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using Nawa.Desktop.Views;
using Nawa.Presentation.ViewModels;
using ProEdit.Controls.Skia.Avalonia;
using ProEdit.Editing;

namespace Nawa.Desktop.Smoke;

/// <summary>Exercises the real native Home controls, selection feedback, color flyout and undo.</summary>
public static class WordRibbonInteractionSmoke
{
    public static async Task RunAsync(DocumentTabViewModel vm, Window window, Action<bool, string> check, Func<Task> flush)
    {
        WordEditorView? readyView = null; ProEditDocumentEditor? readyEditor = null;
        for (var attempt = 0; attempt < 200; attempt++)
        {
            await flush();
            // An applied document operation can finish before the persistent
            // native editor has imported and laid out that revision. Reacquire
            // the currently attached view after every dispatcher flush.
            var currentView = window.GetVisualDescendants().OfType<WordEditorView>().FirstOrDefault();
            var currentEditor = currentView?.GetVisualDescendants().OfType<ProEditDocumentEditor>().FirstOrDefault();
            if (currentView is not null && currentEditor is { IsEnabled: true } && currentEditor.DocumentHost.Layout.Lines.Any(line => !string.IsNullOrWhiteSpace(line.Text)))
            { readyView = currentView; readyEditor = currentEditor; break; }
        }
        if (readyView is null)
        {
            var pending = window.GetVisualDescendants().OfType<ProEditDocumentEditor>().FirstOrDefault();
            throw new TimeoutException($"The current Word document did not produce a nonempty native layout before ribbon interaction. revision={vm.Revision}, localDraft={vm.HasLocalDraft}, generation={vm.DraftGeneration}, modelText={vm.Content.Length}, enabled={pending?.IsEnabled}, blocks={pending?.DocumentHost.Document.Blocks.Count}, pages={pending?.DocumentHost.Layout.Pages.Count}, lines={pending?.DocumentHost.Layout.Lines.Count}.");
        }
        var view = readyView;
        var editor = readyEditor!; var host = editor.DocumentHost;
        Console.WriteLine($"WORD RIBBON READY revision={vm.Revision} localDraft={vm.HasLocalDraft} generation={vm.DraftGeneration} modelText={vm.Content.Length} blocks={host.Document.Blocks.Count} pages={host.Layout.Pages.Count} lines={host.Layout.Lines.Count}");
        var ribbon = view.GetVisualDescendants().OfType<TabControl>().Single(control => control.Name == "NawaWordRibbon");
        ribbon.SelectedItem = ribbon.Items.OfType<TabItem>().Single(tab => tab.Header?.ToString() == "Home"); await flush();
        var openingGeneration = vm.DraftGeneration; var viewportVersion = host.EditorSession.DirtyVersion; var originalWidth = window.Width;
        window.Width = originalWidth - 42; await flush(); await flush();
        window.Width = originalWidth; await flush(); await flush();
        check(vm.DraftGeneration == openingGeneration && host.EditorSession.DirtyVersion == viewportVersion, "Resizing the actual Word viewport preserves both the native edit version and managed draft generation");
        var line = host.Layout.Lines.First(line => !string.IsNullOrWhiteSpace(line.Text));
        var selection = new ProEdit.Documents.TextRange(new(line.ParagraphIndex, 0), new(line.ParagraphIndex, Math.Min(6, line.Text.Length)));
        host.EditorSession.SetSelection(selection); await flush();
        var snapshots = host.Services.GetRequired<IRibbonContextSnapshotProvider>();
        RibbonContextSnapshot Snapshot() => snapshots.GetSnapshot();
        bool SameSelection() => host.EditorSession.Selection.Equals(selection);

        var originalBold = Snapshot().Formatting.Bold.Value;
        await ClickCommand("Bold", "Font");
        check(Snapshot().Formatting.Bold.HasValue && Snapshot().Formatting.Bold.Value != originalBold && SameSelection(), "Word Home Bold pointer click formats the actual selection without losing it");
        check(Command("Bold").Classes.Contains("ribbon-checked") == !originalBold, "Word Home Bold pressed state follows the native formatting snapshot");
        await Undo(); check(Snapshot().Formatting.Bold.Value == originalBold, "Home formatting remains one native keyboard undo operation");

        await Reveal("Font");
        var family = Controls().OfType<ComboBox>().Single(control => control.Name == "NawaWordFontFamily");
        var targetFamily = Snapshot().Formatting.FontFamily.Value == "Arial" ? "Times New Roman" : "Arial";
        family.SelectedItem = targetFamily; await flush();
        check(Snapshot().Formatting.FontFamily.HasValue && Snapshot().Formatting.FontFamily.Value == targetFamily && SameSelection(), "The compact Word font picker applies a real font to the retained selection");
        await Undo();
        await Reveal("Font");
        var size = Controls().OfType<NumericUpDown>().Single(control => control.Name == "NawaWordFontSize");
        var originalSize = Snapshot().Formatting.FontSize.Value; size.Value = originalSize == 18 ? 20 : 18; await flush();
        check(Snapshot().Formatting.FontSize.HasValue && Snapshot().Formatting.FontSize.Value == (originalSize == 18 ? 20 : 18) && SameSelection(), "The compact Word size field changes the native selected text, not a detached form value");
        await Undo(); check(Math.Abs(Snapshot().Formatting.FontSize.Value - originalSize) < .01, "Font size changes preserve native undo");

        var originalStyle = Snapshot().CurrentParagraphStyleId.Value;
        var styleLabel = originalStyle == "Heading1" ? "Heading 2" : "Heading 1"; var styleId = originalStyle == "Heading1" ? "Heading2" : "Heading1";
        await ClickCommand(styleLabel, "Styles");
        check(Snapshot().CurrentParagraphStyleId.Value == styleId && Command(styleLabel).Classes.Contains("ribbon-checked"), "The Word style gallery applies a real heading and shows its selected state");
        await Undo(); check(Snapshot().CurrentParagraphStyleId.Value == originalStyle, "Applying a gallery style is one native undo operation");

        var originalAlignment = Snapshot().Paragraph.Alignment.Value;
        var alignment = originalAlignment == ProEdit.Documents.ParagraphAlignment.Center ? ProEdit.Documents.ParagraphAlignment.Left : ProEdit.Documents.ParagraphAlignment.Center;
        var alignmentLabel = alignment == ProEdit.Documents.ParagraphAlignment.Center ? "Center" : "Left";
        await ClickCommand(alignmentLabel, "Paragraph");
        check(Snapshot().Paragraph.Alignment.Value == alignment && Command(alignmentLabel).Classes.Contains("ribbon-checked"), "Word paragraph icons execute native alignment and reflect the paragraph state");
        await Undo(); check(Snapshot().Paragraph.Alignment.Value == originalAlignment, "Paragraph alignment uses the shared document undo history");

        await ClickCommand("Highlight", "Font");
        var highlight = Command("Highlight"); var palette = (Control)((Flyout)highlight.Flyout!).Content!;
        var yellow = palette.GetVisualDescendants().OfType<Button>().First(button => AutomationProperties.GetName(button) == "#FFFF00");
        PointerClick(yellow); await flush();
        var color = Snapshot().Formatting.HighlightColor;
        check(color.HasValue && color.Value.R == 255 && color.Value.G == 255 && color.Value.B == 0 && SameSelection(), "The Word highlight palette accepts an actual swatch pointer click and changes the selected text");
        await Undo();

        var generation = vm.DraftGeneration;
        host.EditorSession.SetSelection(new(selection.End, selection.End)); await flush();
        host.EditorSession.SetSelection(selection); await flush();
        check(vm.DraftGeneration == generation, "Refreshing Word ribbon state for a caret or selection change does not dirty the document");
        check(ribbon.SelectedItem is TabItem { Header: "Home" }, "Native edits and undo retain the selected Word Home ribbon tab");

        IEnumerable<Control> Controls()
        {
            var roots = new List<Control> { view };
            foreach (var button in view.GetVisualDescendants().OfType<Button>())
                if (button.Flyout is Flyout { Content: Control content }) roots.Add(content);
            return roots.SelectMany(root => root.GetVisualDescendants().OfType<Control>().Prepend(root)).Distinct();
        }
        Button Command(string label) => Controls().OfType<Button>().First(button => AutomationProperties.GetName(button) == label || button.Content?.ToString() == label);
        async Task Reveal(string group)
        {
            var collapsed = view.GetVisualDescendants().OfType<Button>().FirstOrDefault(button => button.Name == "RibbonGroup" + group && button.IsVisible);
            if (collapsed is not null && collapsed.Flyout?.IsOpen != true) { PointerClick(collapsed); await flush(); }
        }
        async Task ClickCommand(string label, string group) { await Reveal(group); PointerClick(Command(label)); await flush(); }
        async Task Undo()
        {
            foreach (var button in Controls().OfType<Button>().ToArray()) button.Flyout?.Hide();
            editor.Focus(); window.KeyPress(Key.Z, RawInputModifiers.Control, PhysicalKey.Z, null); window.KeyRelease(Key.Z, RawInputModifiers.Control, PhysicalKey.Z, null); await flush();
        }
        static void PointerClick(Control control)
        {
            var top = TopLevel.GetTopLevel(control) ?? throw new InvalidOperationException("Word ribbon control is detached: " + control.Name);
            if (!control.IsVisible || !control.IsEnabled || control.Bounds.Width <= 0 || control.Bounds.Height <= 0) throw new InvalidOperationException("Word ribbon control is not available: " + AutomationProperties.GetName(control));
            var point = control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), top) ?? throw new InvalidOperationException("Word ribbon control is not arranged.");
            top.MouseMove(point); top.MouseDown(point, MouseButton.Left); top.MouseUp(point, MouseButton.Left);
        }
    }
}
