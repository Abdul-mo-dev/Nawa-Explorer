using System.Security.Cryptography;
using System.ComponentModel;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Nawa.Documents;
using Nawa.Presentation.Infrastructure;
using Nawa.Presentation.ViewModels;

namespace Nawa.Desktop.Views;

/// <summary>Read-only native message headers, safe body text and explicit attachment export.</summary>
public sealed class EmailView : UserControl, IDisposable
{
    private readonly DocumentTabViewModel vm;
    private CancellationTokenSource lifetime = new();
    private bool subscribed;
    private readonly TextBlock status = new() { TextWrapping = TextWrapping.Wrap };
    public EmailView(DocumentTabViewModel model)
    {
        vm = model; DataContext = vm; Build();
        AttachedToVisualTree += (_, _) =>
        {
            if (lifetime.IsCancellationRequested) { lifetime.Dispose(); lifetime = new(); }
            if (!subscribed) { vm.PropertyChanged += Changed; subscribed = true; } Build();
        };
        DetachedFromVisualTree += (_, _) => { lifetime.Cancel(); if (subscribed) { vm.PropertyChanged -= Changed; subscribed = false; } };
    }
    private void Changed(object? sender, PropertyChangedEventArgs e) { if (e.PropertyName == nameof(DocumentTabViewModel.Structure)) Build(); }
    private void Build()
    {
        if (status.Parent is Panel previous) previous.Children.Remove(status);
        var message = vm.Structure;
        var subject = new TextBlock { Text = message.Text("subject", vm.Title), FontSize = 24, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap };
        var headers = NativeUi.Stack(subject, Header(L("From", "差出人", "من"), message.Text("from")), Header(L("To", "宛先", "إلى"), string.Join(", ", message["to"].Strings())), Header(L("Date", "日時", "التاريخ"), message.Text("date")));
        if (message["cc"].Strings().Length > 0) headers.Children.Add(Header("Cc", string.Join(", ", message["cc"].Strings())));
        headers.Children.Add(Label(L("Read-only message · External images and scripts are blocked", "読み取り専用メッセージ · 外部の画像やスクリプトは読み込みません", "رسالة للقراءة فقط · الصور الخارجية والنصوص البرمجية محظورة")));
        var body = new TextBox { Text = message.Text("body"), IsReadOnly = true, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 200, BorderThickness = new(0), Background = Brushes.Transparent };
        AutomationProperties.SetName(body, L("Message body", "メッセージ本文", "نص الرسالة")); ScrollViewer.SetVerticalScrollBarVisibility(body, ScrollBarVisibility.Auto);
        var tabs = new TabControl(); tabs.Items.Add(new TabItem { Header = L("Message", "メッセージ", "الرسالة"), Content = body });
        var attachments = NativeUi.Stack();
        foreach (var attachment in message["attachments"].Objects())
        {
            var id = attachment.Text("id"); var name = attachment.Text("name"); var bytes = attachment.Long("size");
            var card = NativeUi.Stack(new TextBlock { Text = name, TextWrapping = TextWrapping.Wrap, FontWeight = FontWeight.SemiBold }, Label(attachment.Text("contentType") + " · " + Size(bytes)));
            if (attachment.Bool("canSave")) card.Children.Add(new Button { Content = L("Save attachment…", "添付ファイルを保存…", "حفظ المرفق…"), HorizontalAlignment = HorizontalAlignment.Left, Command = new AsyncCommand(() => SaveAttachmentAsync(id), onError: vm.ReportError) });
            else card.Children.Add(Label(L("This attachment is an external reference or an unsupported OLE object.", "この添付ファイルは外部参照または未対応の OLE オブジェクトです。", "هذا المرفق مرجع خارجي أو كائن OLE غير مدعوم.")));
            attachments.Children.Add(NativeUi.Card(card));
        }
        if (attachments.Children.Count == 0) attachments.Children.Add(Label(L("No attachments", "添付ファイルはありません", "لا توجد مرفقات")));
        tabs.Items.Add(new TabItem { Header = L("Attachments", "添付ファイル", "المرفقات") + " (" + message["attachments"].Objects().Count() + ")", Content = NativeUi.Scroll(attachments) });
        var rawHeaders = string.Join("\n\n", message["headers"].Object().Select(pair => pair.Key + ": " + pair.Value?.ToString()));
        tabs.Items.Add(new TabItem { Header = L("Headers", "ヘッダー", "الترويسات"), Content = new TextBox { Text = rawHeaders, IsReadOnly = true, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, BorderThickness = new(0) } });
        var layout = new Grid { RowDefinitions = new("Auto,*,Auto"), RowSpacing = 12 }; layout.Children.Add(NativeUi.Card(headers)); Grid.SetRow(tabs, 1); layout.Children.Add(tabs); Grid.SetRow(status, 2); layout.Children.Add(status); Content = layout;
    }
    private string L(string english, string japanese, string arabic) => vm.Text.Language switch { "ja" => japanese, "ar" => arabic, _ => english };
    private static TextBlock Label(string text) => new() { Text = text, TextWrapping = TextWrapping.Wrap };
    private static Control Header(string label, string value)
    {
        var grid = new Grid { ColumnDefinitions = new("Auto,*"), ColumnSpacing = 10 }; grid.Children.Add(new TextBlock { Text = label + ":", MinWidth = 64, FontWeight = FontWeight.Medium, VerticalAlignment = VerticalAlignment.Top });
        var text = new SelectableTextBlock { Text = value, TextWrapping = TextWrapping.Wrap }; Grid.SetColumn(text, 1); grid.Children.Add(text); return grid;
    }
    private static string Size(long bytes) => bytes >= 1024 * 1024 ? (bytes / 1048576d).ToString("0.##") + " MB" : bytes >= 1024 ? (bytes / 1024d).ToString("0.##") + " KB" : bytes + " B";
    private async Task SaveAttachmentAsync(string id)
    {
        if (TopLevel.GetTopLevel(this) is not { } top) return;
        var cancellation = lifetime.Token; var revision = vm.Revision; var source = await vm.ReadBytesAsync(cancellation);
        var attachment = await Task.Run(() => EmailReader.ExtractAttachment(source, id, cancellation), cancellation);
        var file = await top.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions { Title = L("Save attachment", "添付ファイルを保存", "حفظ المرفق"), SuggestedFileName = attachment.Attachment.FileName, ShowOverwritePrompt = true });
        if (file is null) return; var target = file.TryGetLocalPath();
        if (target is null) throw new InvalidOperationException(L("Choose a local destination for this attachment.", "添付ファイルの保存先としてローカルの場所を選択してください。", "اختر موقعًا محليًا لحفظ هذا المرفق."));
        if (revision != vm.Revision) throw new InvalidOperationException(L("The message changed. Select its attachment again.", "メッセージが変更されました。添付ファイルをもう一度選択してください。", "تغيّرت الرسالة. حدد المرفق مرة أخرى."));
        if (string.Equals(Path.GetFullPath(target), Path.GetFullPath(vm.Path), OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal)) throw new InvalidOperationException(L("Save the attachment under a different name from the original message.", "元のメッセージとは異なる名前で添付ファイルを保存してください。", "احفظ المرفق باسم مختلف عن الرسالة الأصلية."));
        cancellation.ThrowIfCancellationRequested(); var originalHash = await ExistingHashAsync(target, cancellation);
        var temporary = Path.Combine(Path.GetDirectoryName(target)!, ".nawa-attachment-" + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            await using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, FileOptions.Asynchronous | FileOptions.WriteThrough))
            {
                await output.WriteAsync(attachment.Bytes, cancellation); await output.FlushAsync(cancellation); output.Flush(true);
            }
            if (originalHash != await ExistingHashAsync(target, cancellation)) throw new IOException(L("The destination changed while saving. Choose a new destination.", "保存中に保存先が変更されました。別の保存先を選択してください。", "تغيّر الملف الوجهة أثناء الحفظ. اختر وجهة أخرى."));
            if (File.Exists(target) && (File.GetAttributes(target) & FileAttributes.ReadOnly) != 0) throw new UnauthorizedAccessException(vm.Text["readOnly"]);
            cancellation.ThrowIfCancellationRequested(); File.Move(temporary, target, originalHash is not null);
            status.Text = L("Attachment saved: ", "添付ファイルを保存しました: ", "تم حفظ المرفق: ") + target;
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }
    private static async Task<string?> ExistingHashAsync(string path, CancellationToken ct)
    {
        if (!File.Exists(path)) return null;
        await using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 65536, FileOptions.Asynchronous | FileOptions.SequentialScan);
        return Convert.ToHexStringLower(await SHA256.HashDataAsync(file, ct));
    }
    public void Dispose() { if (subscribed) vm.PropertyChanged -= Changed; subscribed = false; lifetime.Cancel(); lifetime.Dispose(); }
}
