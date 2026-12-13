using System.Text.Json.Nodes;
using Avalonia.Controls;
using AvaloniaRichEditor.Controls;
using Nawa.Presentation.ViewModels;

namespace Nawa.Desktop.Views;

public sealed partial class SourceDocumentView
{
    private TextBox? ActiveSourceBox => tabs.SelectedIndex == 2 ? sourceEditors.LastOrDefault() : tabs.SelectedIndex == 0 ? sourceEditors.FirstOrDefault() : null;
    private void RefreshSourceHistory()
    {
        if (disposed) return;
        if (tabs.SelectedIndex == 3 && markdownComposer is not null) vm.RefreshNativeHistory(markdownComposer.CanUndo, markdownComposer.CanRedo);
        else if (tabs.SelectedIndex == 3 && richEditing && rich is not null) vm.RefreshNativeHistory(rich.CanUndo, rich.CanRedo);
        else vm.RefreshNativeHistory(CanUndoHtml || ActiveSourceBox?.CanUndo == true, CanRedoHtml || ActiveSourceBox?.CanRedo == true);
    }
    private Task<bool> SourceHistoryAsync(bool forward)
    {
        var applied = false;
        if (tabs.SelectedIndex == 3 && markdownComposer is not null) applied = markdownComposer.History(forward);
        else if (tabs.SelectedIndex == 3 && richEditing && rich is not null && (forward ? rich.CanRedo : rich.CanUndo)) { if (forward) rich.Redo(); else rich.Undo(); applied = true; }
        else if (HtmlHistory(forward)) applied = true;
        else if (ActiveSourceBox is { } box && (forward ? box.CanRedo : box.CanUndo)) { if (forward) box.Redo(); else box.Undo(); applied = true; }
        RefreshSourceHistory(); return Task.FromResult(applied);
    }
    private Task FormatSource(Action<RichEditor> action, string before, string after = "", string fallback = "")
    {
        if (tabs.SelectedIndex == 3 && markdownComposer is not null && markdownComposer.Format(action)) return Task.CompletedTask;
        if (tabs.SelectedIndex == 3 && richEditing && rich is { IsReadOnly: false }) { action(rich); rich.FocusEditor(); RefreshSourceHistory(); return Task.CompletedTask; }
        return InsertSource(before, after, fallback);
    }
    public JsonObject? CaptureSelection()
    {
        if (vm.Kind == "html" && tabs.SelectedIndex is 1 or 2 && CaptureHtmlElement() is { } element) return element;
        if (tabs.SelectedIndex == 3 && markdownComposer is not null) return markdownComposer.CaptureSelection();
        if (ActiveSourceBox is not { } box || box.SelectionStart == box.SelectionEnd) return null;
        var text = box.Text ?? ""; var start = Math.Clamp(Math.Min(box.SelectionStart, box.SelectionEnd), 0, text.Length); var end = Math.Clamp(Math.Max(box.SelectionStart, box.SelectionEnd), start, text.Length);
        if (end - start > 64000) throw new InvalidOperationException("Select at most 64,000 characters for a focused request.");
        return new JsonObject { ["documentId"] = vm.Id, ["kind"] = vm.Kind, ["revision"] = vm.Revision, ["draftGeneration"] = vm.DraftGeneration,
            ["scope"] = "text", ["start"] = start, ["length"] = end - start, ["text"] = text[start..end] };
    }
    public void ReplaceCapturedSelection(JsonObject selection, string replacement)
    {
        if (!vm.CanSave || !JsonNode.DeepEquals(CaptureSelection(), selection)) throw new InvalidOperationException("The source or selection changed. Select the intended content again.");
        if (tabs.SelectedIndex == 3 && markdownComposer is not null) { markdownComposer.ReplaceSelection(selection, replacement); return; }
        if (selection["scope"]?.GetValue<string>() == "element" && selectedHtmlElement is { } element)
        {
            CommitHtmlEdit(vm.Content[..element.Start] + replacement + vm.Content[(element.Start + element.Length)..]);
            foreach (var inspector in htmlInspectors) inspector.Refresh(element.Start); return;
        }
        var box = ActiveSourceBox ?? throw new InvalidOperationException("Select source text before applying a replacement.");
        box.SelectedText = replacement; box.Focus(); RefreshSourceHistory();
    }
}
