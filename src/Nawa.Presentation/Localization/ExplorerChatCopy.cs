namespace Nawa.Presentation.Localization;

internal static class ExplorerChatCopy
{
    public static readonly IReadOnlyDictionary<string, string[]> Entries = new Dictionary<string, string[]>
    {
        ["collapseNavigation"] = ["Collapse navigation", "ナビゲーションを折りたたむ", "طي التنقل"],
        ["expandNavigation"] = ["Expand navigation", "ナビゲーションを展開", "توسيع التنقل"],
        ["showChatSidebar"] = ["Show chat", "チャットを表示", "إظهار المحادثة"],
        ["hideChatSidebar"] = ["Hide chat", "チャットを隠す", "إخفاء المحادثة"],
        ["chatSources"] = ["Sources", "参照ファイル", "المصادر"],
        ["sourceCount"] = ["{0} sources", "{0} 個の参照ファイル", "{0} مصادر"],
        ["sourcesHint"] = ["Checked files are included in your next workspace message. Opening a file keeps these choices.", "チェックしたファイルを次のワークスペースメッセージで参照します。ファイルを開いても選択は保持されます。", "تُضمّن الملفات المحددة في رسالتك التالية لمساحة العمل. لا يغير فتح ملف هذا الاختيار."],
        ["workingDirectory"] = ["Working folder", "作業フォルダー", "مجلد العمل"],
        ["useCurrentFolder"] = ["Use opened folder", "開いているフォルダーを使用", "استخدام المجلد المفتوح"],
        ["searchReadiness"] = ["Index", "索引", "الفهرسة"],
        ["analysisReadiness"] = ["Analysis", "分析", "التحليل"],
        ["notPrepared"] = ["Not prepared", "未準備", "غير مجهز"],
        ["statusUnknown"] = ["Not checked", "未確認", "لم يُفحص"],
        ["statusNotApplicable"] = ["—", "—", "—"],
        ["indexSelectedSources"] = ["Index selected sources", "選択した参照ファイルを索引化", "فهرسة المصادر المحددة"],
        ["reviewTableSource"] = ["Review table data", "表データを確認", "مراجعة بيانات الجدول"],
        ["refreshSourceStatus"] = ["Refresh source status", "参照ファイルの状態を更新", "تحديث حالة المصادر"],
        ["conversationDetails"] = ["Details", "詳細", "التفاصيل"],
        ["jumpToLatest"] = ["Jump to latest", "最新のメッセージへ", "الانتقال إلى الأحدث"],
        ["draftSaveFailed"] = ["Draft could not be saved", "下書きを保存できませんでした", "تعذر حفظ المسودة"],
        ["retryDraftSave"] = ["Retry saving draft", "下書きの保存を再試行", "إعادة حفظ المسودة"],
        ["draftConflict"] = ["The saved draft changed. Your current text is still here; copy it before reopening the conversation.", "保存済みの下書きが変更されました。現在のテキストは保持されています。会話を開き直す前にコピーしてください。", "تغيرت المسودة المحفوظة. ما زال نصك الحالي هنا؛ انسخه قبل إعادة فتح المحادثة."],
        ["unregisteredSource"] = ["Add this folder to use knowledge search", "ナレッジ検索にはこのフォルダーを追加してください", "أضف هذا المجلد لاستخدام البحث المعرفي"],
        ["newFileConversation"] = ["New file conversation", "ファイルの新しい会話", "محادثة جديدة للملف"],
        ["staticHtmlPreview"] = ["HTML preview", "HTML プレビュー", "معاينة HTML"],
        ["staticPreviewSource"] = ["Source", "ソース", "المصدر"],
        ["staticPreviewHint"] = ["Static HTML and CSS. Open in the editor to inspect or save the source.", "静的な HTML と CSS です。ソースの確認や保存にはエディターで開きます。", "HTML وCSS ثابتان. افتح في المحرر لمراجعة المصدر أو حفظه."],
        ["staticPreviewUnavailable"] = ["The preview is unavailable on this host. The source is shown below and can be opened in the editor.", "この環境ではプレビューを表示できません。以下のソースをエディターで開くことができます。", "المعاينة غير متاحة على هذا الجهاز. يظهر المصدر أدناه ويمكن فتحه في المحرر."],
        ["openResponseInEditor"] = ["Open in editor", "エディターで開く", "فتح في المحرر"],
        ["chatResponseDocument"] = ["Chat response", "会話の回答", "رد المحادثة"]
    };
}
