using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Nawa.Documents;

namespace Nawa.Desktop.Views;

/// <summary>Lists recognizers actually installed in Windows; an unavailable saved language is never silently replaced.</summary>
internal sealed class OcrLanguagePicker : UserControl
{
    private sealed record Choice(string Tag, string Label, bool Installed) { public override string ToString() => Label; }
    private readonly string uiLanguage;
    private readonly ComboBox languages = new() { MinWidth = 180, HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly TextBlock explanation = new() { TextWrapping = TextWrapping.Wrap };
    private CancellationTokenSource? refresh;
    private OcrAvailability? readiness;
    private string selected;
    public event Action? Changed;
    public string SelectedLanguage => selected;
    public bool CanRecognize => readiness?.Available == true && (languages.SelectedItem as Choice)?.Installed == true;

    public OcrLanguagePicker(string uiLanguage, string selected = "auto")
    {
        this.uiLanguage = uiLanguage;
        try { this.selected = OcrProtocol.NormalizeLanguage(selected); } catch (ArgumentException) { this.selected = selected; }
        AutomationProperties.SetName(languages, L("Windows OCR language", "Windows OCR の言語", "لغة Windows OCR"));
        explanation.Text = L("Checking Windows OCR…", "Windows OCR を確認しています…", "جارٍ التحقق من Windows OCR…");
        var reload = new Button { Content = L("Refresh languages", "言語を再読み込み", "تحديث اللغات") }; reload.Click += async (_, _) => await RefreshAsync();
        Content = NativeUi.Stack(languages, reload, explanation);
        languages.SelectionChanged += (_, _) => { if (languages.SelectedItem is Choice choice) selected = this.selected = choice.Tag; Changed?.Invoke(); };
        AttachedToVisualTree += async (_, _) => await RefreshAsync(); DetachedFromVisualTree += (_, _) => refresh?.Cancel();
    }
    private string L(string en, string ja, string ar) => uiLanguage switch { "ja" => ja, "ar" => ar, _ => en };
    private async Task RefreshAsync()
    {
        refresh?.Cancel(); refresh?.Dispose(); refresh = new(); var token = refresh.Token;
        try
        {
            readiness = null; Changed?.Invoke(); var ready = await NativeOcr.AvailabilityAsync(token); token.ThrowIfCancellationRequested(); readiness = ready;
            var choices = new List<Choice> { new("auto", L("Automatic — Windows preferences", "自動（Windows の優先言語）", "تلقائي — تفضيلات Windows"), ready.Available) };
            foreach (var language in ready.LanguageDetails ?? ready.Languages.Select(tag => new OcrLanguage(tag, tag, tag)).ToArray())
                choices.Add(new(language.Tag, language.NativeName + " (" + language.Tag + ")", true));
            var choice = choices.FirstOrDefault(item => item.Tag.Equals(selected, StringComparison.OrdinalIgnoreCase))
                ?? choices.FirstOrDefault(item => item.Tag.StartsWith(selected + "-", StringComparison.OrdinalIgnoreCase));
            if (choice is null) { choice = new(selected, selected + " — " + L("not installed", "未インストール", "غير مثبتة"), false); choices.Add(choice); }
            // Replacing ItemsSource clears selection; retain the requested tag until the explicit selection is restored.
            languages.ItemsSource = choices; languages.SelectedItem = choice;
            explanation.Text = ready.Available
                ? L("Recognizers installed in Windows. Add another supported OCR language in Windows Settings > Time & language, then refresh.", "Windows にインストール済みの認識言語です。言語を追加するには Windows の設定 → 時刻と言語で対応する OCR を追加し、再読み込みしてください。", "هذه لغات التعرف المثبتة في Windows. أضف لغة OCR مدعومة من إعدادات Windows ← الوقت واللغة، ثم حدّث القائمة.")
                : ready.Code switch
                {
                    "OCR_PLATFORM_UNSUPPORTED" => L("Windows system OCR requires Windows 10 version 2004 or later. Embedded document text can still be read on this platform.", "Windows OCR には Windows 10 バージョン 2004 以降が必要です。この環境でも埋め込みテキストは読み取れます。", "يتطلب Windows OCR الإصدار 2004 أو أحدث من Windows 10. لا تزال قراءة النص المضمّن في المستندات متاحة على هذا النظام."),
                    "OCR_PACKAGE_IDENTITY_REQUIRED" => L("Install and launch the signed Nawa MSIX package to use Windows OCR. The portable app does not have the package identity this API requires.", "Windows OCR を使用するには署名済み Nawa MSIX をインストールして起動してください。ポータブル版には、この API が必要とするパッケージ ID がありません。", "ثبّت حزمة Nawa MSIX الموقّعة وشغّلها لاستخدام Windows OCR. لا يملك التطبيق المحمول هوية الحزمة التي تتطلبها هذه الواجهة."),
                    "OCR_LANGUAGES_MISSING" => L("Add Optical character recognition for a supported language in Windows Settings > Time & language > Language & region, then refresh.", "Windows の設定 → 時刻と言語 → 言語と地域で、対応する言語の光学式文字認識を追加し、再読み込みしてください。", "أضف التعرف البصري على الأحرف للغة مدعومة من إعدادات Windows ← الوقت واللغة ← اللغة والمنطقة، ثم حدّث القائمة."),
                    "OCR_APPROVAL_REQUIRED" => L("This PC needs its signed Nawa approval before OCR can run. Complete the approval flow in Nawa, then refresh.", "OCR を実行する前に、この PC の署名済み Nawa 承認が必要です。Nawa の承認手順を完了し、再読み込みしてください。", "يحتاج هذا الكمبيوتر إلى اعتماد Nawa الموقّع قبل تشغيل OCR. أكمل إجراء الاعتماد في Nawa، ثم حدّث القائمة."),
                    _ => ready.Message
                };
            Changed?.Invoke();
        }
        catch (OperationCanceledException) { }
        catch (Exception error) { if (!token.IsCancellationRequested) { readiness = null; explanation.Text = error.Message; Changed?.Invoke(); } }
    }
}
