using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Nawa.Documents;

namespace Nawa.Desktop.Views;

public sealed partial class WordEditorView
{
    private CancellationTokenSource? activeZotero;
    private void CancelZotero() => activeZotero?.Cancel();
    private Control ZoteroMenu() => NativeUi.Stack(
        new TextBlock
        {
            Text = L("Open Zotero on this computer, then choose an action. Nawa connects only when you run an action. Completed updates can be undone in the editor.",
                "このコンピューターで Zotero を開き、操作を選択してください。操作を実行するときだけ接続します。完了した更新はエディターで元に戻せます。",
                "افتح Zotero على هذا الجهاز ثم اختر إجراءً. يتصل Nawa عند تشغيل الإجراء فقط. يمكنك التراجع عن التحديثات المكتملة داخل المحرر."),
            TextWrapping = TextWrapping.Wrap, MaxWidth = 430
        },
        Action(L("Add / edit citation", "引用を追加／編集", "إضافة اقتباس أو تحريره"), () => RunZoteroAsync("addEditCitation")),
        Action(L("Add / edit bibliography", "参考文献を追加／編集", "إضافة قائمة المراجع أو تحريرها"), () => RunZoteroAsync("addEditBibliography")),
        Action(L("Refresh citations", "引用を更新", "تحديث الاقتباسات"), () => RunZoteroAsync("refresh")),
        Action(L("Document preferences", "文書の設定", "تفضيلات المستند"), () => RunZoteroAsync("setDocPrefs")),
        Action(L("Unlink citations", "引用のリンクを解除", "إلغاء ارتباط الاقتباسات"), () => RunZoteroAsync("removeCodes")),
        new TextBlock
        {
            Text = L("Supports in-text citations and bibliographies. Turn off Track changes first. Note-based citation styles, Zotero note insertion and document transfer are not supported.",
                "本文中の引用と参考文献に対応します。先に変更履歴をオフにしてください。脚注形式の引用、Zotero ノートの挿入、文書転送には対応していません。",
                "يدعم الاقتباسات داخل النص وقوائم المراجع. أوقف تعقّب التغييرات أولًا. لا يدعم أنماط اقتباس الحواشي أو إدراج ملاحظات Zotero أو نقل المستندات."),
            TextWrapping = TextWrapping.Wrap, MaxWidth = 430
        });

    private async Task RunZoteroAsync(string command)
    {
        if (!loaded || !vm.CanSave || mergeBusy || TopLevel.GetTopLevel(this) is not Window owner)
            throw new InvalidOperationException(L("The document is not ready for a Zotero operation.", "この文書ではまだ Zotero の操作を実行できません。", "المستند غير جاهز لإجراء Zotero."));
        CancelWordInk();
        var revision = vm.Revision; var generation = vm.DraftGeneration;
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(editorLifetime.Token);
        activeZotero = stop;
        var progress = new Window { Title = "Zotero", Width = 460, Height = 190, CanResize = false, WindowStartupLocation = WindowStartupLocation.CenterOwner };
        progress.Content = new Border
        {
            Padding = new(20), Child = NativeUi.Stack(new TextBlock
            {
                Text = L("Complete the action in Zotero. Your document will update when Zotero finishes.", "Zotero で操作を完了してください。完了後に文書を更新します。", "أكمل الإجراء في Zotero. سيُحدَّث المستند عند اكتمال العملية."),
                TextWrapping = TextWrapping.Wrap, MaxWidth = 410
            }, Action(L("Cancel Zotero operation", "Zotero の操作をキャンセル", "إلغاء إجراء Zotero"), () => { stop.Cancel(); return Task.CompletedTask; }))
        };
        TrackWordWindow(progress); progress.Closed += (_, _) => stop.Cancel();
        mergeBusy = true; editor.IsEnabled = false; RefreshWordRibbon();
        try
        {
            using var transaction = new NativeWordZotero(editor.DocumentHost, () => loaded && vm.Revision == revision && vm.DraftGeneration == generation, stop.Token);
            progress.Show(owner);
            await new ZoteroWireClient().RunAsync(command, async (request, ct) =>
            {
                if (request.Command == "Document_activate") owner.Activate();
                return await transaction.HandleAsync(request, (message, buttons, token) => ZoteroAlertAsync(owner, message, buttons, token), ct);
            }, stop.Token);
            stop.Token.ThrowIfCancellationRequested();
            var applied = transaction.Commit();
            status.Text = applied ? L("Zotero updated the document. Save this tab to keep the changes.", "Zotero が文書を更新しました。このタブを保存して変更を保持してください。", "حدّث Zotero المستند. احفظ علامة التبويب للاحتفاظ بالتغييرات.")
                : L("Zotero finished without changing the document.", "Zotero の操作が完了しました。文書の変更はありません。", "انتهى Zotero دون تغيير المستند.");
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested)
        { status.Text = L("Zotero operation cancelled. No Zotero changes were applied.", "Zotero の操作をキャンセルしました。変更は適用されていません。", "أُلغي إجراء Zotero. لم تُطبَّق تغييرات Zotero."); }
        catch (System.Net.Sockets.SocketException error)
        { throw new InvalidOperationException(L("Nawa could not connect to Zotero on this computer. Open Zotero and try again.", "このコンピューターの Zotero に接続できませんでした。Zotero を開いて再試行してください。", "تعذر الاتصال بـ Zotero على هذا الجهاز. افتح Zotero وحاول مجددًا."), error); }
        finally { activeZotero = null; progress.Close(); mergeBusy = false; editor.IsEnabled = loaded; RefreshWordRibbon(); }
    }

    private async Task<int> ZoteroAlertAsync(Window owner, string message, int buttons, CancellationToken cancellationToken)
    {
        if (buttons is < 0 or > 3) throw new InvalidDataException("Unsupported Zotero dialog button set.");
        var window = new Window { Title = "Zotero", Width = 570, Height = 350, WindowStartupLocation = WindowStartupLocation.CenterOwner };
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right };
        void Add(string title, int result)
        { var button = new Button { Content = title }; button.Click += (_, _) => window.Close(result); actions.Children.Add(button); }
        if (buttons is 1 or 3) Add(L("Cancel", "キャンセル", "إلغاء"), 0);
        if (buttons is 2 or 3) Add(L("No", "いいえ", "لا"), buttons == 3 ? 1 : 0);
        Add(buttons < 2 ? L("OK", "OK", "موافق") : L("Yes", "はい", "نعم"), buttons == 3 ? 2 : 1);
        window.Content = new Border { Padding = new(18), Child = NativeUi.Stack(new ScrollViewer { Content = new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap }, MaxHeight = 230 }, actions) };
        TrackWordWindow(window);
        using var cancelled = cancellationToken.Register(() => Dispatcher.UIThread.Post(() => window.Close(0)));
        var result = await window.ShowDialog<int>(owner); cancellationToken.ThrowIfCancellationRequested(); return result;
    }
}
