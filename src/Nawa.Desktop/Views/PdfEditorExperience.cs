using System.Text.Json.Nodes;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Nawa.Documents;
using Nawa.Presentation.Infrastructure;

namespace Nawa.Desktop.Views;

public sealed partial class PdfEditorView
{
    private const string TextObjectDraft = "pdf.text-object";
    private Canvas? textOverlay;
    private TextBox? textObjectEditor;
    private PdfNativeObject? editedTextObject;
    private readonly List<Bitmap> thumbnailImages = [];
    private readonly Dictionary<int, byte[]> thumbnailCache = [];
    private readonly SemaphoreSlim thumbnailLoading = new(1, 1);
    private ListBox? thumbnails;
    private bool choosingPage;

    private async Task BeginTextObjectEditAsync(PdfNativeObject item)
    {
        if (state.CommittingText) return;
        var pending = vm.PendingOperation(TextObjectDraft);
        if (pending is not null && (pending["page"]?.GetValue<int>() != state.Page || pending["objectIds"] is not JsonArray ids || ids.Count != 1 || ids[0]?.GetValue<string>() != item.Id))
        {
            await CommitTextObjectEditAsync([item.Index], item.Index);
            return;
        }
        BeginTextObjectEdit(item);
    }
    private void BeginTextObjectEdit(PdfNativeObject item)
    {
        if (!vm.CanSave || textOverlay is null || item.Kind != "text") return;
        CloseTextObjectEditor(false);
        var display = DisplayBounds(item.Bounds); editedTextObject = item;
        var page = state.Page;
        state.ResumeTextObjectIndex = item.Index; state.TextObjectPage = page;
        var pending = vm.PendingOperation(TextObjectDraft);
        var sameDraft = pending?["page"]?.GetValue<int>() == state.Page && pending?["objectIds"] is JsonArray ids && ids.Count == 1 && ids[0]?.GetValue<string>() == item.Id;
        textObjectEditor = new TextBox { Name = "NawaPdfInlineText", Text = sameDraft ? pending!["text"]?.GetValue<string>() : item.Text,
            AcceptsReturn = false, ClearSelectionOnLostFocus = false, MinWidth = 80, Width = Math.Max(100, display.Width + 32), Height = Math.Max(30, display.Height + 10),
            FontSize = Math.Clamp(display.Height * .9, 10, 96), Padding = new(3), Background = Brushes.White, Foreground = Brushes.Black, BorderBrush = Brushes.DodgerBlue, BorderThickness = new(1) };
        AutomationProperties.SetName(textObjectEditor, L("Edit PDF text object", "PDF の文字オブジェクトを編集", "تحرير عنصر نص PDF"));
        Canvas.SetLeft(textObjectEditor, Math.Clamp(display.X - 3, 0, Math.Max(0, objectViewWidth - textObjectEditor.Width)));
        Canvas.SetTop(textObjectEditor, Math.Max(0, display.Y - 5)); textOverlay.Children.Add(textObjectEditor);
        var input = textObjectEditor;
        textObjectEditor.TextChanged += (_, _) =>
        {
            if (!ReferenceEquals(textObjectEditor, input) || editedTextObject is null || state.CommittingText) return;
            if (textObjectEditor.Text == editedTextObject.Text) { vm.RemovePendingOperation(TextObjectDraft); state.TextDraftRevision = -1; state.TextDraftValue = null; }
            else
            {
                state.TextDraftPage = page; state.TextDraftIndex = item.Index; state.TextDraftRevision = objectRevision; state.TextDraftValue = textObjectEditor.Text ?? "";
                vm.StageOperation(TextObjectDraft, "edit_text_object", new() { ["page"] = page, ["objectIds"] = new JsonArray(editedTextObject.Id), ["text"] = textObjectEditor.Text ?? "" });
            }
            vm.RefreshNativeHistory(textObjectEditor.CanUndo, textObjectEditor.CanRedo);
        };
        vm.NativeHistoryAsync = PdfTextHistoryAsync;
        textObjectEditor.KeyDown += async (_, e) =>
        {
            if (e.Key == Key.Escape) { CloseTextObjectEditor(true); e.Handled = true; return; }
            if (e.Key != Key.Enter) return;
            e.Handled = true;
            try { await CommitTextObjectEditAsync(); }
            catch (Exception error) { vm.ReportError(error); }
        };
        textObjectEditor.Focus(); textObjectEditor.SelectAll();
        status.Text = L("Edit the text in place. Enter applies; Escape cancels. Save includes the current edit.", "文字をその場で編集します。Enter で適用、Escape で取消。保存には現在の編集が含まれます。", "حرر النص في مكانه. Enter للتطبيق وEscape للإلغاء. يشمل الحفظ التعديل الحالي.");
    }
    private Task<bool> PdfTextHistoryAsync(bool redo)
    {
        if (textObjectEditor is null || !(redo ? textObjectEditor.CanRedo : textObjectEditor.CanUndo)) return Task.FromResult(false);
        if (redo) textObjectEditor.Redo(); else textObjectEditor.Undo();
        vm.RefreshNativeHistory(textObjectEditor.CanUndo, textObjectEditor.CanRedo); return Task.FromResult(true);
    }
    private async Task CommitTextObjectEditAsync(int[]? nextSelection = null, int? openTextObject = null)
    {
        if (state.CommittingText) throw new InvalidOperationException(L("The current text edit is still being applied.", "文字の編集を適用しています。", "جارٍ تطبيق تعديل النص الحالي."));
        if (vm.PendingOperation(TextObjectDraft) is null) { CloseTextObjectEditor(false); return; }
        var page = state.Page; var revision = vm.Revision;
        var selected = nextSelection ?? SelectedObjects.Select(item => item.Index).ToArray();
        var previousSelection = state.SelectedObjectIndices; var previousRevision = state.SelectedObjectRevision; var previousPage = state.SelectedObjectPage;
        var previousEditor = state.ResumeTextObjectIndex ?? (state.TextDraftRevision == revision && state.TextDraftPage == page ? state.TextDraftIndex : (int?)null);
        state.CommittingText = true;
        CloseTextObjectEditor(false);
        state.SelectedObjectIndices = selected; state.SelectedObjectPage = page; state.SelectedObjectRevision = revision + 1;
        state.OpenTextObjectIndex = openTextObject; state.TextObjectPage = page;
        try
        {
            await vm.ApplyDraftsAsync();
            // A text edit preserves the native page-object order, but changes the
            // document hash in every object ID. Carry indices only across this
            // known operation; the next inventory resolves fresh IDs.
            state.SelectedObjectIndices = selected; state.SelectedObjectPage = page; state.SelectedObjectRevision = vm.Revision;
            state.TextDraftRevision = -1; state.TextDraftValue = null;
            state.CommittingText = false;
            if (state.ActiveView?.TryGetTarget(out var active) == true && !active.lifetime.IsCancellationRequested && active.state.Page == page)
                await active.RefreshObjectsAsync();
        }
        catch
        {
            state.SelectedObjectIndices = previousSelection; state.SelectedObjectRevision = previousRevision; state.SelectedObjectPage = previousPage;
            state.OpenTextObjectIndex = null; state.ResumeTextObjectIndex = previousEditor;
            state.CommittingText = false;
            if (vm.Revision == revision && state.ActiveView?.TryGetTarget(out var active) == true && !active.lifetime.IsCancellationRequested)
                await active.RefreshObjectsAsync();
            throw;
        }
        finally { state.CommittingText = false; }
    }
    private void RestoreTextObjectInteraction()
    {
        if (state.CommittingText || objectInventory is null || objectRevision != vm.Revision || state.TextObjectPage != state.Page) return;
        var target = state.OpenTextObjectIndex;
        if (target is null && vm.PendingOperation(TextObjectDraft) is not null) target = state.ResumeTextObjectIndex;
        if (target is not { } index || objectInventory.Objects.FirstOrDefault(item => item.Index == index && item.Kind == "text") is not { } item) return;
        state.OpenTextObjectIndex = null;
        selectedObjectIds.Clear(); selectedObjectIds.Add(item.Id); UpdateSelectedArea(); DrawObjectSelection(); BeginTextObjectEdit(item);
    }
    private async Task ChangePdfPageAsync(int page)
    {
        if (page == state.Page) return;
        await CommitTextObjectEditAsync([]);
        state.Page = page; state.RegionBounds = null; state.RegionSnapshot = null;
        state.OpenTextObjectIndex = state.ResumeTextObjectIndex = null;
        if (state.ActiveView is null || !state.ActiveView.TryGetTarget(out var active) || active.lifetime.IsCancellationRequested) return;
        active.regionCancellation?.Cancel(); active.ClearObjectSelection(); active.BuildTools();
        if (active.pageNumber is { } pager) pager.Value = page;
        await active.PreviewAsync();
    }
    private void CloseTextObjectEditor(bool cancel, bool preserveState = false)
    {
        if (cancel) { vm.RemovePendingOperation(TextObjectDraft); state.TextDraftRevision = -1; state.TextDraftValue = null; }
        if (!preserveState) state.ResumeTextObjectIndex = null;
        textOverlay?.Children.Clear(); textObjectEditor = null; editedTextObject = null;
        if (vm.NativeHistoryAsync == PdfTextHistoryAsync) { vm.NativeHistoryAsync = null; vm.RefreshNativeHistory(false, false); }
        if (cancel) objectImage?.Focus();
    }
    private Control ThumbnailPane(NumericUpDown pager)
    {
        thumbnails = new ListBox { Name = "NawaPdfThumbnails", Width = 128, ItemsSource = Enumerable.Range(1, Pages.Length).ToArray(), SelectedItem = state.Page, IsVisible = state.ShowThumbnails };
        thumbnails.ItemTemplate = new FuncDataTemplate<int>((page, _) =>
        {
            var image = new Image { Width = 90, Height = 118, Stretch = Stretch.Uniform };
            var stack = new StackPanel { Spacing = 3, Margin = new(4), Children = { image, new TextBlock { Text = page.ToString(), HorizontalAlignment = HorizontalAlignment.Center, FontSize = 11 } } };
            image.AttachedToVisualTree += async (_, _) =>
            {
                try
                {
                    await thumbnailLoading.WaitAsync(lifetime.Token);
                    try
                    {
                        if (!thumbnailCache.TryGetValue(page, out var bytes))
                        {
                            bytes = await PdfRendering.RenderPageAsync(await vm.ReadBytesAsync(lifetime.Token), page, 180, lifetime.Token);
                            if (thumbnailCache.Count >= 40) thumbnailCache.Remove(thumbnailCache.Keys.First());
                            thumbnailCache[page] = bytes;
                        }
                        if (lifetime.IsCancellationRequested) return;
                        using var memory = new MemoryStream(bytes); var thumbnail = new Bitmap(memory); thumbnailImages.Add(thumbnail); image.Source = thumbnail;
                    }
                    finally { thumbnailLoading.Release(); }
                }
                catch (OperationCanceledException) { }
                catch (Exception error) { ToolTip.SetTip(image, error.Message); }
            };
            return stack;
        });
        thumbnails.SelectionChanged += (_, _) => { if (!choosingPage && thumbnails.SelectedItem is int page) pager.Value = page; };
        pager.ValueChanged += (_, _) => { choosingPage = true; try { thumbnails.SelectedItem = state.Page; } finally { choosingPage = false; } };
        return thumbnails;
    }
    private TabItem PdfViewTab()
    {
        var zoom = new ComboBox { Name = "NawaPdfZoom", Width = 80, ItemsSource = new[] { "50%", "75%", "100%", "125%", "150%", "200%", "300%" }, SelectedItem = Math.Round(state.Zoom * 100) + "%" };
        zoom.SelectionChanged += async (_, _) =>
        {
            if (zoom.SelectedItem is string value && double.TryParse(value.TrimEnd('%'), out var percent)) { state.Zoom = percent / 100; await PreviewAsync(); }
        };
        return NativeRibbon.Tab(L("View", "表示", "عرض"),
            NativeRibbon.Section(L("Zoom", "ズーム", "التكبير"), "zoom", NativeRibbon.Field(zoom, 80), NativeRibbon.Small(ReadAction(L("Fit width", "幅に合わせる", "ملاءمة العرض"), async () => { state.Zoom = Math.Clamp((main.Bounds.Width - (state.ToolsOpen ? 300 : 0) - 24) / 850, .25, 4); await PreviewAsync(); }), "fit-width")),
            NativeRibbon.Section(L("Navigation", "移動", "التنقل"), "page", NativeRibbon.Large(ReadAction(L("Page thumbnails", "ページのサムネイル", "مصغرات الصفحات"), () => { state.ShowThumbnails = !state.ShowThumbnails; if (thumbnails is not null) thumbnails.IsVisible = state.ShowThumbnails; return Task.CompletedTask; }), "pages")));
    }
}
