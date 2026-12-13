using System.Text.Json.Nodes;
using Avalonia.Controls;
using Avalonia.Threading;
using Nawa.Documents;

namespace Nawa.Desktop.Views;

public sealed partial class SourceDocumentView
{
    private readonly List<HtmlElementInspector> htmlInspectors = [];
    private readonly DispatcherTimer htmlSelectionTimer = new() { Interval = TimeSpan.FromMilliseconds(350) };
    private bool selectingHtml, readingHtmlSelection;
    private HtmlSourceElement? selectedHtmlElement;
    private int lastHtmlPick = -1;
    private readonly List<(string Before, string After)> htmlUndo = [], htmlRedo = [];
    private bool publishingHtmlEdit;
    private bool CanUndoHtml => htmlUndo.Count > 0 && htmlUndo[^1].After == vm.Content;
    private bool CanRedoHtml => htmlRedo.Count > 0 && htmlRedo[^1].Before == vm.Content;

    private void CommitHtmlEdit(string content)
    {
        if (content == vm.Content) return;
        htmlUndo.Add((vm.Content, content)); htmlRedo.Clear();
        while (htmlUndo.Count > 100 || htmlUndo.Count > 1 && htmlUndo.Sum(edit => (long)edit.Before.Length + edit.After.Length) > 10_000_000) htmlUndo.RemoveAt(0);
        publishingHtmlEdit = true;
        try { vm.Content = content; } finally { publishingHtmlEdit = false; }
        RefreshSourceHistory();
    }
    private bool HtmlHistory(bool redo)
    {
        if (!(redo ? CanRedoHtml : CanUndoHtml)) return false;
        var from = redo ? htmlRedo : htmlUndo; var to = redo ? htmlUndo : htmlRedo;
        var edit = from[^1]; from.RemoveAt(from.Count - 1); to.Add(edit);
        publishingHtmlEdit = true;
        try { vm.Content = redo ? edit.After : edit.Before; } finally { publishingHtmlEdit = false; }
        return true;
    }
    private Control WithHtmlInspector(Control previewControl)
    {
        var inspector = new HtmlElementInspector(vm, CommitHtmlEdit) { IsVisible = selectingHtml };
        inspector.SelectedElement += async element =>
        {
            selectedHtmlElement = element;
            foreach (var state in webViews.Where(item => item.Web.IsEffectivelyVisible))
                try { await state.Web.InvokeScript("(()=>{if(window.__nawaOutlined){window.__nawaOutlined.style.outline=window.__nawaOldOutline||'';}const e=document.querySelector('[data-nawa-source-start=\"" + element.Start + "\"]');if(e){window.__nawaOutlined=e;window.__nawaOldOutline=e.style.outline;e.scrollIntoView({block:'nearest'});e.style.outline='2px solid #3b82f6';}})()"); }
                catch (Exception error) when (error is InvalidOperationException or NotSupportedException) { }
        };
        htmlInspectors.Add(inspector);
        var root = new Grid { ColumnDefinitions = new("*,Auto") }; root.Children.Add(previewControl); Grid.SetColumn(inspector, 1); root.Children.Add(inspector); return root;
    }
    private async Task ToggleHtmlSelectionAsync()
    {
        selectingHtml = !selectingHtml;
        if (selectingHtml && tabs.SelectedIndex is not (1 or 2)) { tabs.SelectedIndex = 1; ActivateTab(); }
        foreach (var inspector in htmlInspectors) inspector.IsVisible = selectingHtml;
        foreach (var state in webViews.Where(item => item.Web.IsEffectivelyVisible)) await ConfigureHtmlSelectionAsync(state);
        if (selectingHtml) htmlSelectionTimer.Start(); else { htmlSelectionTimer.Stop(); selectedHtmlElement = null; }
    }
    private async Task ConfigureHtmlSelectionAsync(WebPreview state)
    {
        if (disposed || lifetime.IsCancellationRequested) return;
        try
        {
            // This host-injected listener reports a source offset only. It grants no native APIs,
            // filesystem access or network permission to document scripts.
            await state.Web.InvokeScript("(()=>{window.__nawaPick=" + (selectingHtml ? "true" : "false") + ";if(!window.__nawaPickerInstalled){window.__nawaPickerInstalled=true;document.addEventListener('click',e=>{if(!window.__nawaPick)return;const n=e.target.closest('[data-nawa-source-start]');if(!n)return;e.preventDefault();e.stopImmediatePropagation();window.__nawaPicked=Number(n.getAttribute('data-nawa-source-start'));},true);}return 'ready';})()");
        }
        catch (Exception error) when (error is InvalidOperationException or NotSupportedException) { }
    }
    private async Task ReadHtmlSelectionAsync()
    {
        if (readingHtmlSelection || !selectingHtml || disposed || lifetime.IsCancellationRequested || tabs.SelectedIndex is not (1 or 2)) return;
        readingHtmlSelection = true;
        try
        {
            foreach (var state in webViews.Where(item => item.Web.IsEffectivelyVisible))
            {
                var value = await state.Web.InvokeScript("String(Number.isInteger(window.__nawaPicked)?window.__nawaPicked:-1)");
                if (!int.TryParse(ScriptValue(value), out var start) || start < 0 || start == lastHtmlPick) continue;
                // Ignore stale or fabricated offsets. All mutations are native, span-checked
                // against the original source and require an explicit Apply from the user.
                var element = HtmlElementEditing.Read(vm.Content).FirstOrDefault(item => item.Start == start);
                if (element is null) continue;
                lastHtmlPick = start; selectedHtmlElement = element;
                foreach (var inspector in htmlInspectors) inspector.Select(start);
            }
        }
        catch (Exception error) when (error is InvalidOperationException or NotSupportedException or OperationCanceledException) { }
        finally { readingHtmlSelection = false; }
    }
    private JsonObject? CaptureHtmlElement()
    {
        if (!selectingHtml || selectedHtmlElement is not { } element || !HtmlElementEditing.Read(vm.Content).Any(current => current.Start == element.Start && current.Source == element.Source)) return null;
        if (element.Source.Length > 64000) throw new InvalidOperationException("Choose an HTML element of at most 64,000 characters for focused chat.");
        return new JsonObject { ["documentId"] = vm.Id, ["kind"] = "html", ["revision"] = vm.Revision, ["draftGeneration"] = vm.DraftGeneration,
            ["scope"] = "element", ["start"] = element.Start, ["length"] = element.Length, ["tag"] = element.Tag, ["text"] = element.Source };
    }
    private Control HtmlToolsGroup()
    {
        var group = NativeRibbon.Section(L("Page", "ページ", "الصفحة"), "html",
            NativeRibbon.Large(Button(L("Select element", "要素を選択", "تحديد عنصر"), ToggleHtmlSelectionAsync), "select"),
            NativeRibbon.Column(NativeRibbon.Small(HtmlThemeMenu(), "design"), NativeRibbon.Small(Button(L("Present", "プレゼンテーション", "عرض تقديمي"), PresentHtmlAsync), "play")));
        group.IsVisible = vm.Kind == "html"; return group;
    }
    private Button HtmlThemeMenu()
    {
        var choices = new[] { ("Minimal", "ミニマル", "بسيط"), ("Editorial", "編集記事風", "تحريري"), ("Technology", "テクノロジー", "تقني"), ("Playful", "遊び心", "مرح"), ("Dark", "ダーク", "داكن") };
        return new Button { Content = L("AI theme", "AI テーマ", "نسق بالذكاء الاصطناعي"), Flyout = new Flyout { Content = NativeUi.Stack(choices.Select(choice => (Control)Button(L(choice.Item1, choice.Item2, choice.Item3), () => vm.StartEditorTaskAsync(
            L("Redesign this HTML page with a ", "この HTML ページを次のテーマで再デザインしてください: ", "أعد تصميم صفحة HTML هذه بنسق ") + choice.Item1 + L(" theme. Preserve its content and working links; propose the edits for review.", "。内容とリンクを保ち、変更案を確認できるように提示してください。", ". حافظ على المحتوى والروابط واعرض التعديلات للمراجعة."), wholeDocument: true))).ToArray()) } };
    }
    private Task PresentHtmlAsync()
    {
        if (TopLevel.GetTopLevel(this) is not Window owner) return Task.CompletedTask;
        var window = new Window { Title = vm.Title, Width = 1100, Height = 800, Content = Preview() };
        window.KeyDown += (_, e) => { if (e.Key == Avalonia.Input.Key.Escape) window.Close(); if (e.Key == Avalonia.Input.Key.F11) window.WindowState = window.WindowState == WindowState.FullScreen ? WindowState.Normal : WindowState.FullScreen; };
        window.Show(owner); return Task.CompletedTask;
    }
}
