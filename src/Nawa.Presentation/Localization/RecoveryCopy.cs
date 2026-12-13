namespace Nawa.Presentation.Localization;

public static class RecoveryCopy
{
    public static IReadOnlyDictionary<string, string[]> Entries { get; } = new Dictionary<string, string[]>
    {
        ["recoveryTitle"] = ["Recover unsaved documents", "未保存の文書を復元", "استعادة المستندات غير المحفوظة"],
        ["recoveryHint"] = ["Select the drafts you want to restore. Restoring opens an unsaved document; it does not replace the original file. You can leave this window and review these entries later.", "復元する下書きを選択してください。未保存の文書として開き、元のファイルは置き換えません。後からこの一覧を確認することもできます。", "حدد المسودات التي تريد استعادتها. تفتح الاستعادة مستندًا غير محفوظ ولا تستبدل ملف الأصل. يمكنك مغادرة هذه النافذة ومراجعة هذه النسخ لاحقًا."],
        ["recoveryAvailable"] = ["Original source unchanged", "元のファイルに変更なし", "لم يتغير ملف الأصل"],
        ["recoverySourceChanged"] = ["Source changed — restore as a separate copy", "元のファイルに変更あり・別のコピーとして復元", "تغيّر المصدر — استعده كنسخة منفصلة"],
        ["recoverySourceMissing"] = ["Source missing — choose a new save location", "元のファイルがありません・新しい保存先が必要", "المصدر مفقود — اختر موقع حفظ جديدًا"],
        ["recoverySourceUnavailable"] = ["Source cannot be checked — Save As required", "元のファイルを確認できません・別名保存が必要", "تعذّر فحص المصدر — يلزم الحفظ باسم"],
        ["recoveryNeedsCopy"] = ["Imported draft — Save As required", "インポートした下書き・別名保存が必要", "مسودة مستوردة — يلزم الحفظ باسم"],
        ["recoveryAlreadyOpen"] = ["Restored and open", "復元して開いています", "تمت استعادته وهو مفتوح"],
        ["recoveryCorruptTitle"] = ["Unreadable recovery entry", "読み取れない復元データ", "نسخة استعادة غير قابلة للقراءة"],
        ["recoveryCorrupt"] = ["Recovery checksum or metadata is invalid. The source file was not changed.", "復元データの検証値または情報が不正です。元のファイルは変更していません。", "بصمة نسخة الاستعادة أو بياناتها غير صالحة. لم يتغير ملف المصدر."],
        ["recoveryRestoreSelected"] = ["Restore selected", "選択した下書きを復元", "استعادة المحدد"],
        ["recoveryDiscardSelected"] = ["Discard selected copies", "選択した復元コピーを破棄", "تجاهل النسخ المحددة"],
        ["recoveryDiscardConfirm"] = ["Permanently discard {0} selected recovery copies? Their original source files will remain unchanged.", "選択した {0} 件の復元コピーを完全に削除しますか？元のファイルは変更されません。", "هل تريد حذف {0} نسخ استعادة محددة نهائيًا؟ ستبقى ملفات المصدر الأصلية دون تغيير."],
        ["recoveryRestored"] = ["Restored {0} document(s). Review and save them in their tabs.", "{0} 件の文書を復元しました。各タブで確認して保存してください。", "تمت استعادة {0} مستندات. راجعها واحفظها من علامات تبويبها."],
        ["recoveryDiscarded"] = ["Discarded {0} recovery copy/copies.", "{0} 件の復元コピーを破棄しました。", "تم حذف {0} نسخ استعادة."],
        ["recoveryContinue"] = ["Continue to Nawa", "Nawa に戻る", "المتابعة إلى نواة"],
        ["recoveryCheckpointHint"] = ["Nawa checks dirty editors every 30 seconds and keeps recovery copies separately. Save still writes the original; normal Save or an explicitly reviewed close clears its recovery copy.", "Nawa は 30 秒ごとに変更のあるエディターを確認し、復元コピーを別に保持します。元のファイルへの書き込みは保存時に行い、保存または確認済みの終了で復元コピーを削除します。", "يفحص نواة المحررات المعدّلة كل 30 ثانية ويحتفظ بنسخ الاستعادة منفصلة. يكتب الحفظ ملف الأصل، ويزيل الحفظ أو الإغلاق المؤكد نسخة الاستعادة."],
        ["recoveryCheckpointFailed"] = ["A recovery copy could not be updated. Keep the document open and save a copy:", "復元コピーを更新できませんでした。文書を開いたままコピーを保存してください:", "تعذّر تحديث نسخة استعادة. أبقِ المستند مفتوحًا واحفظ نسخة:"],
        ["recoveryCheckpointSaved"] = ["Recovery copies updated at {0}", "復元コピーを {0} に更新", "تم تحديث نسخ الاستعادة في {0}"],
        ["recoveryUnsupportedDraft"] = ["Some recovered editor fields do not match this document snapshot. The stored recovery copy was kept for review.", "復元した入力項目の一部が文書の版と一致しません。保存済みの復元コピーは保持されています。", "بعض حقول المحرر المستعادة لا تطابق نسخة المستند. تم الاحتفاظ بنسخة الاستعادة المخزنة للمراجعة."],
        ["recoveryEmpty"] = ["No previous unsaved recovery copies are available.", "以前の未保存の復元コピーはありません。", "لا توجد نسخ استعادة سابقة غير محفوظة."],
    };
}
