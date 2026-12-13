using System.Text.Json.Nodes;
using Nawa.Presentation.Infrastructure;

namespace Nawa.Presentation.ViewModels;

public sealed partial class DocumentTabViewModel
{
    private Func<CancellationToken, Task<JsonObject?>>? captureSelection;
    public Func<CancellationToken, Task<JsonObject?>>? CaptureSelectionAsync
    {
        get => captureSelection;
        set { captureSelection = value; OpenSelectionChat?.Refresh(); }
    }
    public Action<JsonObject, string>? ReplaceCapturedSelection { get; set; }
    public AsyncCommand OpenSelectionChat { get; }
    private async Task OpenSelectionChatAsync()
    {
        var captured = CaptureSelectionAsync is null ? null : await CaptureSelectionAsync(CancellationToken.None);
        if (captured is null) throw new InvalidOperationException(Text.Language switch { "ja" => "編集画面で対象の文字、セル、オブジェクト、または PDF の範囲を選択してください。", "ar" => "حدد النص أو الخلايا أو العناصر أو منطقة PDF المقصودة في المحرر أولاً.", _ => "Select the intended text, cells, objects, or PDF region in the editor first." });
        var chat = Shell.ShowFileChat(this, newConversation: true); chat.SetCapturedSelection(captured);
    }

    public async Task StartEditorTaskAsync(string instruction, bool selectionOnly = false, bool wholeDocument = false)
    {
        if (IsClosing || string.IsNullOrWhiteSpace(instruction)) return;
        var captured = wholeDocument || CaptureSelectionAsync is null ? null : await CaptureSelectionAsync(CancellationToken.None);
        if (selectionOnly && captured is null) { await OpenSelectionChatAsync(); return; }
        if (captured is null) await PrepareChatSnapshotAsync();
        var chat = Shell.ShowFileChat(this, newConversation: captured is not null || Shell.FileChatFor(this).IsSelectionOnly);
        if (captured is not null) chat.SetCapturedSelection(captured);
        // Keep any existing composer draft. The normal Send command retains the
        // selected model, Copilot session, history and approval pipeline.
        chat.Draft = string.IsNullOrWhiteSpace(chat.Draft) ? instruction : chat.Draft + "\n\n" + instruction;
    }
}

public sealed partial class ChatSessionViewModel
{
    private JsonObject? selection;
    public JsonObject? CapturedSelection => selection is null ? null : (JsonObject)selection.DeepClone();
    public bool IsSelectionOnly => selection is not null;
    public string SelectionSummary => Text.Language switch
    {
        "ja" => SelectionScopeLabel + " · " + (selection?.Text("text").Length ?? 0) + " 文字" + (selection?["image"] is JsonObject ? " · 切り抜いた画像" : ""),
        "ar" => SelectionScopeLabel + " · " + (selection?.Text("text").Length ?? 0) + " حرفًا" + (selection?["image"] is JsonObject ? " · صورة المنطقة" : ""),
        _ => SelectionScopeLabel + " · " + (selection?.Text("text").Length ?? 0) + " characters" + (selection?["image"] is JsonObject ? " · cropped image" : "")
    };
    private string SelectionScopeLabel
    {
        get
        {
            string L(string en, string ja, string ar) => Text.Language switch { "ja" => ja, "ar" => ar, _ => en };
            return selection?.Text("kind") switch
            {
                "sheets" when selection.Text("scope") == "object" => L("Selected worksheet object", "選択したワークシートのオブジェクト", "عنصر ورقة العمل المحدد") + " · " + selection.Text("objectKind"),
                "sheets" => L("Cells ", "セル ", "الخلايا ") + selection.Text("range"),
                "slides" when selection.Text("scope") == "tableCell" => L("Selected slide table cell", "選択したスライドの表セル", "خلية جدول الشريحة المحددة"),
                "slides" => L("Selected slide objects", "選択したスライドのオブジェクト", "عناصر الشريحة المحددة"),
                "markdown" when selection.Text("scope") == "block" => L("Active Markdown block", "編集中の Markdown ブロック", "فقرة Markdown النشطة"),
                "html" when selection.Text("scope") == "element" => L("Selected HTML element", "選択した HTML 要素", "عنصر HTML المحدد"),
                "pdf" when selection.Text("scope") == "objects" => L("Selected PDF objects", "選択した PDF オブジェクト", "عناصر PDF المحددة"),
                _ => L("Selection only", "選択範囲のみ", "التحديد فقط")
            };
        }
    }
    public string SelectionPreview => selection?.Text("text") ?? "";
    public AsyncCommand ReplaceSelection { get; private set; } = null!;
    private void InitializeSelectionCommands() => ReplaceSelection = Command(async (value, _) =>
    {
        ValidateCapturedSelection();
        var document = Shell.Documents.Single(item => item.Id == DocumentId);
        var replacement = value?.ToString();
        if (string.IsNullOrEmpty(replacement) || document.ReplaceCapturedSelection is null) throw new InvalidOperationException("Select editable text to apply a replacement.");
        document.ReplaceCapturedSelection((JsonObject)selection!.DeepClone(), replacement);
        ReplaceSelection.Refresh();
        Shell.SelectedDocument = document;
        await Task.CompletedTask;
    }, _ => IsSelectionOnly && !IsRunning && Shell.Documents.Any(item => item.Id == DocumentId && item.ReplaceCapturedSelection is not null));
    public void SetCapturedSelection(JsonObject captured)
    {
        if (captured.Text("documentId") != DocumentId) throw new ArgumentException("The selection belongs to another document.");
        selection = captured.Copy(); Attachments.Clear();
        Raise(nameof(IsSelectionOnly)); Raise(nameof(SelectionSummary)); Raise(nameof(SelectionPreview)); ReplaceSelection.Refresh();
    }
    private void ValidateCapturedSelection()
    {
        var document = Shell.Documents.FirstOrDefault(item => item.Id == DocumentId);
        if (selection is null || document is null || selection.Long("revision", -1) != document.Revision || selection.Long("draftGeneration", -1) != document.DraftGeneration)
            throw new InvalidOperationException(Text.Language switch { "ja" => "選択後に文書が変更されたか閉じられました。対象の範囲を選び直してください。", "ar" => "تغير المستند أو أُغلق بعد التقاط التحديد. حدد المحتوى المقصود مجددًا.", _ => "The document changed or closed after this selection was captured. Select the intended content again." });
    }
}
