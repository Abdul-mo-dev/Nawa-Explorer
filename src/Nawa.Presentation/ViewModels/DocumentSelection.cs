using System.Text.Json.Nodes;
using Nawa.Presentation.Infrastructure;

namespace Nawa.Presentation.ViewModels;

public sealed partial class DocumentTabViewModel
{
    public Func<CancellationToken, Task<JsonObject?>>? CaptureSelectionAsync { get; set; }
    public Action<JsonObject, string>? ReplaceCapturedSelection { get; set; }
    public AsyncCommand OpenSelectionChat { get; }
    private async Task OpenSelectionChatAsync()
    {
        var captured = CaptureSelectionAsync is null ? null : await CaptureSelectionAsync(CancellationToken.None);
        if (captured is null) throw new InvalidOperationException(Text.Language switch { "ja" => "Word のテキスト、または PDF の「AI 用の範囲を選択」で範囲を選択してください。", "ar" => "حدد نصًا في Word أو منطقة في PDF باستخدام تحديد منطقة للذكاء الاصطناعي.", _ => "Highlight Word text or select a PDF region with Select region for AI first." });
        var chat = Shell.CreateChat("file", filePath: Path); chat.DocumentId = Id; chat.SetCapturedSelection(captured);
    }
}

public sealed partial class ChatSessionViewModel
{
    private JsonObject? selection;
    public JsonObject? CapturedSelection => selection is null ? null : (JsonObject)selection.DeepClone();
    public bool IsSelectionOnly => selection is not null;
    public string SelectionSummary => Text.Language switch
    {
        "ja" => "選択範囲のみ · " + (selection?.Text("text").Length ?? 0) + " 文字" + (selection?["image"] is JsonObject ? " · 切り抜いた画像" : ""),
        "ar" => "التحديد فقط · " + (selection?.Text("text").Length ?? 0) + " حرفًا" + (selection?["image"] is JsonObject ? " · صورة المنطقة" : ""),
        _ => "Selection only · " + (selection?.Text("text").Length ?? 0) + " characters" + (selection?["image"] is JsonObject ? " · cropped image" : "")
    };
    public string SelectionPreview => selection?.Text("text") ?? "";
    public AsyncCommand ReplaceSelection { get; private set; } = null!;
    private void InitializeSelectionCommands() => ReplaceSelection = Command(async (value, _) =>
    {
        ValidateCapturedSelection();
        var document = Shell.Documents.Single(item => item.Id == DocumentId);
        var replacement = value?.ToString();
        if (string.IsNullOrEmpty(replacement) || document.ReplaceCapturedSelection is null) throw new InvalidOperationException("Select editable Word text to apply a replacement.");
        document.ReplaceCapturedSelection((JsonObject)selection!.DeepClone(), replacement);
        ReplaceSelection.Refresh();
        Shell.SelectedDocument = document;
        await Task.CompletedTask;
    }, _ => IsSelectionOnly && selection?.Text("kind") == "docs" && !IsRunning);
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
