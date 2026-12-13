using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Nawa.Desktop.Hosting;
using Nawa.Licensing;
using Nawa.Presentation.Services;

namespace Nawa.Desktop.Views;

public sealed class ApprovalWindow : Window
{
    public ApprovalWindow(OfflineApprovalService service, AvaloniaNativeHost native)
    {
        var language = native.Language;
        string T(string en, string ja, string ar) => language switch { "ja" => ja, "ar" => ar, _ => en };
        Title = T("Nawa · PC approval", "Nawa · PC の承認", "نواة · اعتماد الكمبيوتر"); Width = 620; SizeToContent = SizeToContent.Height; CanResize = false; WindowStartupLocation = WindowStartupLocation.CenterOwner;
        if (language == "ar") FlowDirection = Avalonia.Media.FlowDirection.RightToLeft;
        var state = new TextBlock { Text = service.Status().Message, TextWrapping = TextWrapping.Wrap };
        var software = new CheckBox { Content = T("Use a software key if TPM is unavailable (administrator approval required).", "TPM が利用できない場合はソフトウェア鍵を使用（管理者の承認が必要）。", "استخدام مفتاح برمجي عند تعذّر TPM (يتطلب اعتماد المسؤول).") };
        var export = new Button { Content = T("Export device request", "デバイス要求を保存", "تصدير طلب الجهاز") };
        var import = new Button { Content = T("Import approval", "承認を読み込む", "استيراد الاعتماد") };
        var cancel = new Button { Content = T("Cancel", "キャンセル", "إلغاء") }; cancel.Click += (_, _) => Close(false);
        export.Click += async (_, _) =>
        {
            try
            {
                var path = await native.SaveFileAsync(new(Title!, Environment.MachineName + ".nawa-request", Filters: [new("Nawa device request", ["nawa-request"])]));
                if (path is null) return; service.ExportRequest(path, software.IsChecked == true);
                state.Text = T("Send the saved request to your administrator, then import the signed approval.", "保存した要求を管理者に送り、署名済みの承認を読み込んでください。", "أرسل الطلب المحفوظ إلى المسؤول ثم استورد الاعتماد الموقّع.");
            }
            catch (Exception error) { state.Text = error.Message; }
        };
        import.Click += async (_, _) =>
        {
            try
            {
                var paths = await native.OpenFilesAsync(new(Title!, Filters: [new("Nawa approval", ["nawa-license"])]));
                if (paths.Count == 0) return; service.Import(paths[0]); if (service.Status().Approved) Close(true);
            }
            catch (Exception error) { state.Text = error.Message; }
        };
        Content = new StackPanel { Margin = new(24), Spacing = 18, Children =
        {
            new TextBlock { Text = Title, FontSize = 22, FontWeight = FontWeight.SemiBold },
            new TextBlock { Text = T("This PC and Windows account require signed administrator approval before Nawa can start.", "Nawa の起動には、この PC と Windows アカウントに対する管理者の署名済み承認が必要です。", "يتطلب تشغيل نواة اعتمادًا موقّعًا من المسؤول لهذا الكمبيوتر وحساب Windows."), TextWrapping = TextWrapping.Wrap },
            state, software,
            new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right, Children = { export, import, cancel } }
        } };
    }
}
