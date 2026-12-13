using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.VisualTree;
using Nawa.Desktop.Views;
using Nawa.Documents;
using Nawa.Presentation.ViewModels;
using ProEdit.Controls.Skia.Avalonia;
using ProEdit.Documents;
using ProEdit.Editing;
using ProEdit.Primitives;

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
        var family = Controls().OfType<AutoCompleteBox>().Single(control => control.Name == "NawaWordFontFamily");
        var targetFamily = Snapshot().Formatting.FontFamily.Value == "Arial" ? "Times New Roman" : "Arial";
        family.SelectedItem = targetFamily; await flush();
        check(Snapshot().Formatting.FontFamily.HasValue && Snapshot().Formatting.FontFamily.Value == targetFamily && SameSelection(), "The compact Word font picker applies a real font to the retained selection");
        await Undo();
        await Reveal("Font");
        var size = Controls().OfType<NumericUpDown>().Single(control => control.Name == "NawaWordFontSize");
        var originalSize = Snapshot().Formatting.FontSize.Value; var targetPoints = Math.Abs(Nawa.Documents.NativeWordExperience.DipsToPoints(originalSize) - 18) < .01 ? 20 : 18; size.Value = targetPoints; await flush();
        check(Snapshot().Formatting.FontSize.HasValue && Math.Abs(Snapshot().Formatting.FontSize.Value - Nawa.Documents.NativeWordExperience.PointsToDips(targetPoints)) < .01 && SameSelection(), "The compact Word size field changes the native selected text, not a detached form value");
        await Undo(); check(Math.Abs(Snapshot().Formatting.FontSize.Value - originalSize) < .01, "Font size changes preserve native undo");
        await FontEntryWorkflow();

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
        await ClipboardWorkflow();
        await ContextualTableWorkflow();
        await RichHeaderWorkflow();
        ribbon.SelectedItem = ribbon.Items.OfType<TabItem>().Single(tab => tab.Header?.ToString() == "Home");
        host.EditorSession.SetSelection(selection); await flush();

        async Task ClipboardWorkflow()
        {
            var original = DocumentText(host.Document);
            var clipboard = window.Clipboard ?? throw new InvalidOperationException("No native clipboard for Word smoke.");
            const string html = "<p><strong>External HTML 日本語</strong> and <em>italic</em></p>";
            var item = new DataTransferItem(); item.SetText("External HTML 日本語 and italic");
            var format = DataFormat.CreateStringPlatformFormat(OperatingSystem.IsWindows() ? "HTML Format" : OperatingSystem.IsMacOS() ? "public.html" : "text/html");
            item.Set(format, OperatingSystem.IsWindows() ? NativeWordExperience.WindowsClipboardHtml(html) : html);
            var data = new DataTransfer(); data.Add(item); await clipboard.SetDataAsync(data);
            await ClickCommand("Paste", "Clipboard");
            check(DocumentText(host.Document).Contains("External HTML 日本語", StringComparison.Ordinal)
                && NativeWordEditingActions.Paragraphs(host.Document).SelectMany(p => p.Inlines).OfType<RunInline>().Any(run => run.GetText().Contains("External HTML", StringComparison.Ordinal) && run.Style?.FontWeight == DocFontWeight.Bold),
                "Word Paste imports external HTML formatting and Unicode through the actual platform clipboard");
            await Undo(); check(DocumentText(host.Document) == original, "Rich HTML paste is undone as one native document operation");
            host.EditorSession.SetSelection(selection); await flush();
        }

        async Task ContextualTableWorkflow()
        {
            ribbon.SelectedItem = ribbon.Items.OfType<TabItem>().Single(tab => tab.Header?.ToString() == "Insert"); await flush();
            host.EditorSession.SetSelection(new(selection.End, selection.End));
            await ClickCommand("Table", "Tables"); await ClickCommand("2 × 2", "Tables");
            var design = ribbon.Items.OfType<TabItem>().Single(tab => tab.Name == "NawaWordTableDesignTab");
            var layout = ribbon.Items.OfType<TabItem>().Single(tab => tab.Name == "NawaWordTableLayoutTab");
            check(design.IsVisible && layout.IsVisible && Snapshot().Selection.IsInTable && ReferenceEquals(ribbon.SelectedItem, design), "Inserting a table enters its first cell and activates Table Design; both contextual tabs are available");
            var table = host.Document.Blocks.OfType<TableBlock>().Last(); var rowCount = table.Rows.Count;
            var firstRow = table.Properties.Look?.FirstRow ?? new TableLook().FirstRow;
            ribbon.SelectedItem = design; await flush(); await ClickCommand("Header Row", "Table Style Options");
            check(host.Document.Blocks.OfType<TableBlock>().Last().Properties.Look?.FirstRow == !firstRow && Command("Header Row").Classes.Contains("ribbon-checked") == !firstRow,
                "Table Design style options toggle the real table look and reflect its checked state"); await Undo();
            ribbon.SelectedItem = layout; await flush(); await ClickCommand("Row below", "Rows & columns");
            check(host.Document.Blocks.OfType<TableBlock>().Last().Rows.Count == rowCount + 1, "Table Layout inserts a real row into the selected table");
            await Undo(); await Undo();
            check(!design.IsVisible && !layout.IsVisible && ribbon.SelectedItem is TabItem { Header: "Insert" }, "Leaving a removed table closes contextual tabs and restores the previous regular tab");
        }

        async Task RichHeaderWorkflow()
        {
            var sectionIndex = NativeWordPageLayout.ActiveSection(host);
            var body = DocumentText(host.Document); var headerBefore = StoryText(host.Document.GetSection(sectionIndex).Header.Blocks);
            ribbon.SelectedItem = ribbon.Items.OfType<TabItem>().Single(tab => tab.Header?.ToString() == "Insert"); await flush();
            await ClickCommand("Header", "Header & footer"); await ClickCommand("Edit Header", "Header & footer");
            var story = view.GetVisualDescendants().OfType<ProEditDocumentEditor>().Single(control => control.Name == "NawaWordRichStoryEditor");
            check(ribbon.Items.OfType<TabItem>().Single(tab => tab.Name == "NawaWordHeaderFooterTab").IsVisible, "Editing a header opens its on-page rich editor and Header & Footer contextual tab");
            story.DocumentHost.SelectAll(); story.DocumentHost.InsertText("Rich header 日本語"); story.DocumentHost.SelectAll(); await flush();
            check(view.CaptureSelection()?["story"]?.GetValue<string>()?.StartsWith("header:", StringComparison.Ordinal) == true, "Selection chat captures the active header story rather than the body selection");
            ribbon.SelectedItem = ribbon.Items.OfType<TabItem>().Single(tab => tab.Header?.ToString() == "Home"); await flush();
            await ClickCommand("Bold", "Font");
            check(StoryText(host.Document.GetSection(sectionIndex).Header.Blocks).Contains("Rich header 日本語", StringComparison.Ordinal)
                && host.Document.GetSection(sectionIndex).Header.Blocks.OfType<ParagraphBlock>().SelectMany(p => p.Inlines).OfType<RunInline>().Any(run => run.Style?.FontWeight == DocFontWeight.Bold)
                && DocumentText(host.Document) == body, "Home formatting targets the active rich header and preserves the body");
            await vm.NativeHistoryAsync!(false); await flush();
            check(story.DocumentHost.Services.GetRequired<IRibbonContextSnapshotProvider>().GetSnapshot().Formatting.Bold.Value == false,
                "The main quick Undo refreshes the active header from the shared document history");
            await vm.NativeHistoryAsync!(true); await flush();
            var saved = NativeWordDocumentCodec.Load(await vm.ReadEditingBytesAsync());
            check(saved.GetSection(sectionIndex).Header.Blocks.OfType<ParagraphBlock>().SelectMany(p => p.Inlines).OfType<RunInline>().Any(run => run.GetText() == "Rich header 日本語" && run.Style?.FontWeight == DocFontWeight.Bold),
                "Saving while a header is open persists its rich formatting in the DOCX");
            ribbon.SelectedItem = ribbon.Items.OfType<TabItem>().Single(tab => tab.Name == "NawaWordHeaderFooterTab"); await flush();
            await ClickCommand("Close Header and Footer", "Close");
            check(!view.GetVisualDescendants().OfType<ProEditDocumentEditor>().Any(control => control.Name == "NawaWordRichStoryEditor"), "Close Header and Footer restores the body editor");
            await Undo(); await Undo();
            check(StoryText(host.Document.GetSection(sectionIndex).Header.Blocks) == headerBefore && DocumentText(host.Document) == body, "Undo after closing a header traverses the same history and restores its original contents");
        }
        static string DocumentText(Document document) => StoryText(document.Blocks);
        static string StoryText(IEnumerable<Block> blocks) => string.Join("\n", blocks.OfType<ParagraphBlock>().Select(p => string.Concat(p.Inlines.OfType<RunInline>().Select(run => run.GetText()))));

        async Task FontEntryWorkflow()
        {
            await Reveal("Font"); family.BringIntoView(); await flush();
            var input = family.GetVisualDescendants().OfType<TextBox>().First();
            var sizeInput = size.GetVisualDescendants().OfType<TextBox>().First();
            var before = Snapshot().Formatting.FontFamily.Value; var beforeSize = Snapshot().Formatting.FontSize.Value;
            await TypeEntry(input, "Georgia");
            check(Snapshot().Formatting.FontFamily.Value == before, "Typing in Word's font box keeps a draft until Enter or an explicit list choice");
            await PressEntry(input, Key.Escape, PhysicalKey.Escape);
            check(Snapshot().Formatting.FontFamily.Value == before && family.Text == before && input.Text == before && !family.IsDropDownOpen && editor.IsFocused, "Escape restores the effective font and visible entry, closes suggestions, and returns to the editor without applying a typed draft");
            await TypeEntry(input, "Georgia"); PointerClick(sizeInput); await flush();
            check(sizeInput.IsFocused && !input.IsFocused && family.Text == before && input.Text == before && Snapshot().Formatting.FontFamily.Value == before,
                "Clicking another ribbon field cancels the font draft without restoring focus to the font box");
            await TypeEntry(input, "Georgia"); var draftGeneration = vm.DraftGeneration;
            host.EditorSession.SetSelection(new(selection.End, selection.End)); await flush();
            check(family.Text == Snapshot().Formatting.FontFamily.Value && input.Text == family.Text && family.Text != "Georgia" && !family.IsDropDownOpen && vm.DraftGeneration == draftGeneration,
                "A genuine document selection change discards the old font draft without applying it to the new selection");
            host.EditorSession.SetSelection(selection); editor.Focus(); await flush();
            await TypeEntry(input, "Georgia"); await PressEntry(input, Key.Enter, PhysicalKey.Enter);
            check(Snapshot().Formatting.FontFamily.Value == "Georgia", "Enter commits a typed native font name to the retained selection");
            await Undo();
            await TypeEntry(sizeInput, "18");
            check(Math.Abs(Snapshot().Formatting.FontSize.Value - beforeSize) < .01, "Typing a point size does not create partial formatting edits");
            await PressEntry(sizeInput, Key.Escape, PhysicalKey.Escape);
            check(Math.Abs(Snapshot().Formatting.FontSize.Value - beforeSize) < .01, "Escape cancels an uncommitted font-size draft");
            await TypeEntry(sizeInput, "18"); await PressEntry(sizeInput, Key.Enter, PhysicalKey.Enter);
            check(Math.Abs(Snapshot().Formatting.FontSize.Value - NativeWordExperience.PointsToDips(18)) < .01, "Enter commits 18 points as 24 native display units"); await Undo();
        }
        async Task TypeEntry(TextBox input, string text)
        {
            input.BringIntoView(); await flush(); PointerClick(input); await flush();
            var top = EntryTop(input);
            if (!input.IsFocused || !ReferenceEquals(top.FocusManager?.GetFocusedElement(), input))
                throw new InvalidOperationException($"The native Word entry did not receive pointer focus. input={input.Name}, top={top.GetType().Name}, focused={top.FocusManager?.GetFocusedElement()?.GetType().Name}, dropdown={family.IsDropDownOpen}.");
            input.SelectAll(); top.KeyTextInput(text); await flush();
            if (input.Text != text || !input.IsFocused)
                throw new InvalidOperationException($"The native Word entry did not retain typed text and focus. expected={text}, input={input.Text}, family={family.Text}, top={top.GetType().Name}, active={(top as WindowBase)?.IsActive}, focused={top.FocusManager?.GetFocusedElement()?.GetType().Name}, dropdown={family.IsDropDownOpen}.");
        }
        async Task PressEntry(TextBox input, Key key, PhysicalKey physical)
        {
            // Native popup windows have their own focus manager. KeyDown must
            // follow the current focus; Enter/Escape may close that root, so
            // resolve the surviving root again for KeyUp.
            EntryTop(input).KeyPress(key, RawInputModifiers.None, physical, null);
            EntryTop(input).KeyRelease(key, RawInputModifiers.None, physical, null);
            await flush();
        }
        TopLevel EntryTop(TextBox input)
        {
            var owner = TopLevel.GetTopLevel(input) ?? throw new InvalidOperationException("The native Word input is detached.");
            if (ReferenceEquals(owner.FocusManager?.GetFocusedElement(), input) && input.IsFocused) return owner;
            foreach (var popup in family.GetVisualDescendants().OfType<Popup>().Where(popup => popup.IsOpen && popup.Child is not null))
                if (TopLevel.GetTopLevel(popup.Child!) is { } top && top.FocusManager?.GetFocusedElement() is Visual focused
                    && (ReferenceEquals(focused, popup.Child) || popup.Child!.IsVisualAncestorOf(focused))) return top;
            return owner;
        }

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
        async Task ClickCommand(string label, string group) { await Reveal(group); var command = Command(label); command.BringIntoView(); await flush(); PointerClick(command); await flush(); }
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
