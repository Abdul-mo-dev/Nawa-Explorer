using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Presenters;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using Nawa.Desktop.Controls;
using Nawa.Desktop.Views;
using Nawa.Documents;
using Nawa.Presentation.ViewModels;
using ProEdit.Controls.Skia.Avalonia;
using ProEdit.Documents;

namespace Nawa.Desktop.Smoke;

/// <summary>Exercises live Word selection and the native authoring dialogs, including their real undo history.</summary>
public static class WordAdvancedInteractionSmoke
{
    public static async Task CheckAsync(DocumentTabViewModel vm, Window window, string output, Action<bool, string> check, Func<Task> flush)
    {
        var view = window.GetVisualDescendants().OfType<WordEditorView>().First();
        var editor = view.GetVisualDescendants().OfType<ProEditDocumentEditor>().First(); var host = editor.DocumentHost; var session = host.EditorSession;
        var tabs = view.GetVisualDescendants().OfType<TabControl>().First();
        var line = host.Layout.Lines.First(value => value.Text.Contains("Native paragraph", StringComparison.Ordinal));
        var paragraph = line.ParagraphIndex; var original = line.Text;
        session.SetSelection(new(new(paragraph, 0), new(paragraph, "Native".Length))); await flush();
        var capture = await vm.CaptureSelectionAsync!(CancellationToken.None);
        check(capture is not null && capture["text"]?.GetValue<string>() == "Native" && !capture.ToJsonString().Contains("Edited from C#", StringComparison.Ordinal), "Word selection capture contains only the actual chosen range and omits surrounding document text");
        var changedSelection = false;
        session.SetSelection(new(new(paragraph, 0), new(paragraph, "Native paragraph".Length)));
        try { vm.ReplaceCapturedSelection!(capture!, "WRONG"); } catch (InvalidOperationException) { changedSelection = true; }
        check(changedSelection && host.Layout.Lines.Any(value => value.Text == original), "Changing the selected range rejects an earlier Word replacement without mutation");
        session.SetSelection(new(new(paragraph, 0), new(paragraph, "Native".Length))); capture = await vm.CaptureSelectionAsync!(CancellationToken.None);
        vm.ReplaceCapturedSelection!(capture!, "Reviewed 日本語 العربية"); await flush();
        check(vm.HasLocalDraft && host.Layout.Lines.Any(value => value.Text.Contains("Reviewed 日本語 العربية paragraph", StringComparison.Ordinal)), "Reviewed selection replacement changes the actual native Word draft and keeps adjacent text");
        editor.Focus(); Press(Key.Z, RawInputModifiers.Control, PhysicalKey.Z); await flush();
        check(host.Layout.Lines.Any(value => value.Text == original), "Selection replacement is one real native Ctrl+Z operation");
        session.SetSelection(new(new(paragraph, 0), new(paragraph, "Native".Length))); var staleDraft = false;
        try { vm.ReplaceCapturedSelection!(capture!, "WRONG"); } catch (InvalidOperationException) { staleDraft = true; }
        check(staleDraft, "Undo does not revive an obsolete captured Word draft token");

        SelectTab("Review"); await flush();
        var comments = await OpenRibbonMenu("Comments");
        var commentPanel = (Control)((Flyout)comments.Flyout!).Content!;
        var commentText = commentPanel.GetVisualDescendants().OfType<TextBox>().Single(box => box.AcceptsReturn && box.MaxLength == 64_000); commentText.Text = "Native comment 日本語 العربية";
        Click(Button(commentPanel, "Add to selection")); await flush();
        Console.WriteLine("WORD COMMENT DIAGNOSTIC count=" + host.Document.Comments.Count + " dirty=" + vm.HasLocalDraft + " input=" + commentText.Text + " error=" + (window.DataContext as ShellViewModel)?.Error + " stored=" + string.Join(" | ", host.Document.Comments.Values.Select(NativeWordEditingActions.CommentText)));
        check(host.Document.Comments.Values.Any(comment => NativeWordEditingActions.CommentText(comment) == "Native comment 日本語 العربية") && vm.HasLocalDraft, "The visible Comments dialog creates the entered native comment text on the real selection");
        comments.Flyout.Hide(); editor.Focus(); Press(Key.Z, RawInputModifiers.Control, PhysicalKey.Z); await flush();
        check(host.Document.Comments.Count == 0, "A comment created through the native dialog is undoable");

        SelectTab("Insert"); await flush();
        var equations = await OpenRibbonMenu("Equation");
        Click(Button((Control)((Flyout)equations.Flyout!).Content!, "Insert equation")); await flush();
        var equationWindow = window.OwnedWindows.First(owned => owned.Title == "Equation editor");
        var builder = equationWindow.GetVisualDescendants().OfType<NativeEquationEditor>().First();
        Click(builder.GetVisualDescendants().OfType<Button>().First(button => button.Name == "AddFractionButton")); await flush();
        check(builder.IsVisible && equationWindow.GetVisualDescendants().OfType<ProEditDocumentEditor>().Any(preview => preview.DocumentHost.Layout.Lines.Count > 0), "The native structured equation editor displays a real paginated preview");
        Click(Button(equationWindow, "Apply equation")); await flush();
        check(NativeWordEditingActions.Equations(host.Document).Count == 1, "Applying the native equation dialog inserts a structured Word equation");
        editor.Focus(); Press(Key.Z, RawInputModifiers.Control, PhysicalKey.Z); await flush();
        check(NativeWordEditingActions.Equations(host.Document).Count == 0, "Applying an equation remains one native undo operation");

        var controls = await OpenRibbonMenu("Content controls");
        var panel = (Control)((Flyout)controls.Flyout!).Content!;
        var choices = panel.GetVisualDescendants().OfType<ComboBox>().ToArray(); choices[1].SelectedIndex = 1;
        panel.GetVisualDescendants().OfType<TextBox>().First(box => box.PlaceholderText == "Title").Text = "Native checkbox 日本語";
        panel.GetVisualDescendants().OfType<TextBox>().First(box => box.PlaceholderText == "Initial text / selected value").Text = "Approved";
        panel.GetVisualDescendants().OfType<CheckBox>().First(box => box.Content?.ToString() == "Checked").IsChecked = true;
        Click(Button(panel, "Apply control")); await flush();
        var control = NativeWordEditingActions.ContentControls(host.Document).Single();
        check(control.DataType == ContentControlDataType.CheckBox && control.IsChecked == true && control.Alias == "Native checkbox 日本語", "The native content-control dialog inserts a real checked SDT with its localized title");
        check(await vm.SaveAsync(), "Native Word authoring dialogs save through the document session"); await flush();
        var reopened = NativeWordDocumentCodec.Load(await vm.ReadBytesAsync());
        check(NativeWordEditingActions.ContentControls(reopened).Single().DataType == ContentControlDataType.CheckBox, "The actual DOCX file reopens with the newly authored content control");
        SelectTab("Mailings"); await flush();
        foreach (var label in new[] { "Choose recipients", "Review recipients", "Insert merge field", "Preview records", "Merge to one DOCX", "One DOCX per record" })
            check((await RevealRibbonButton(label)).IsEffectivelyVisible, "The Word Mailings ribbon exposes its actual action through the horizontal command band: " + label);
        HideFlyouts(view); await flush();
        using (var bitmap = new RenderTargetBitmap(new PixelSize((int)window.Bounds.Width, (int)window.Bounds.Height), new Vector(96, 96)))
        { bitmap.Render(window); await using var saved = File.Create(Path.Combine(output, "word-native-mailings.png")); bitmap.Save(saved, PngBitmapEncoderOptions.Default); }
        SelectTab("Home"); await flush();

        async Task<Button> RevealRibbonButton(string label)
        {
            // Dismiss the prior popup before opening another: native light-dismiss
            // consumes the first outside click instead of activating its target.
            HideFlyouts(view); await flush();
            var button = Button(view, label);
            // IsEffectivelyVisible does not account for a ScrollViewer clipping
            // its offscreen children. Reveal the real command before clicking.
            button.BringIntoView(); await flush();
            _ = PointerTarget(button);
            return button;
        }
        async Task<Button> OpenRibbonMenu(string label)
        {
            var button = await RevealRibbonButton(label); PointerClick(button); await flush();
            if (button.Flyout?.IsOpen != true) throw new InvalidOperationException("Native Word menu did not open: " + label);
            return button;
        }
        static void PointerClick(Control control)
        {
            var (top, point) = PointerTarget(control);
            if (!control.IsEffectivelyEnabled) throw new InvalidOperationException("Disabled Word pointer action: " + AutomationProperties.GetName(control));
            if (top.InputHitTest(point) is not Visual hit || !ReferenceEquals(hit, control) && !control.IsVisualAncestorOf(hit))
                throw new InvalidOperationException("Word action is covered at its native pointer target: " + AutomationProperties.GetName(control));
            top.MouseMove(point); top.MouseDown(point, MouseButton.Left); top.MouseUp(point, MouseButton.Left);
        }
        static (TopLevel Top, Point Point) PointerTarget(Control control)
        {
            var top = TopLevel.GetTopLevel(control) ?? throw new InvalidOperationException("Detached Word action.");
            if (!control.IsEffectivelyVisible || control.Bounds.Width <= 0 || control.Bounds.Height <= 0) throw new InvalidOperationException("Unavailable Word pointer action: " + AutomationProperties.GetName(control));
            var center = new Point(control.Bounds.Width / 2, control.Bounds.Height / 2);
            var point = control.TranslatePoint(center, top) ?? throw new InvalidOperationException("Unarranged Word action.");
            if (!new Rect(top.Bounds.Size).Contains(point)) throw new InvalidOperationException("Word action lies outside its native window: " + AutomationProperties.GetName(control));
            foreach (var clip in control.GetVisualAncestors().OfType<Control>().Where(parent => parent.ClipToBounds || parent is ScrollContentPresenter))
                if (control.TranslatePoint(center, clip) is not { } local || !new Rect(clip.Bounds.Size).Contains(local))
                    throw new InvalidOperationException("Word action remains outside its scroll viewport: " + AutomationProperties.GetName(control));
            return (top, point);
        }
        void SelectTab(string title) { HideFlyouts(view); tabs.SelectedItem = tabs.Items.OfType<TabItem>().First(item => item.Header?.ToString() == title); }
        void Press(Key key, RawInputModifiers modifiers, PhysicalKey physical) { window.KeyPress(key, modifiers, physical, null); window.KeyRelease(key, modifiers, physical, null); }
    }
    private static IEnumerable<Control> AllControls(Control root)
    {
        var pending = new Queue<Control>(); pending.Enqueue(root); var seen = new HashSet<Control>();
        while (pending.TryDequeue(out var current))
            foreach (var control in current.GetVisualDescendants().OfType<Control>().Prepend(current))
            {
                if (!seen.Add(control)) continue; yield return control;
                if (control is Button { Flyout: Flyout { Content: Control popup } }) pending.Enqueue(popup);
            }
    }
    private static Button Button(Control root, string label) => AllControls(root).OfType<Button>().First(button => AutomationProperties.GetName(button) == label || button.Content?.ToString() == label);
    private static void HideFlyouts(Control root) { foreach (var button in AllControls(root).OfType<Button>().ToArray()) button.Flyout?.Hide(); }
    private static void Click(Button button)
    { if (!button.IsEnabled || !button.IsVisible) throw new InvalidOperationException("Native Word action is unavailable: " + button.Content); button.RaiseEvent(new RoutedEventArgs(Avalonia.Controls.Button.ClickEvent)); }
}
