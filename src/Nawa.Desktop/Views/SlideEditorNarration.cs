using System.Globalization;
using System.Text.Json.Nodes;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Nawa.Desktop.Media;
using Nawa.Documents;
using Nawa.Presentation.Infrastructure;

namespace Nawa.Desktop.Views;

public sealed partial class SlideEditorView
{
    private Control NarrationMenu() => NativeUi.Stack(
        Action(L("Record narration", "ナレーションを録音", "تسجيل التعليق الصوتي"), RecordNarration),
        Action(L("Import WAV narration", "WAV ナレーションを取り込む", "استيراد تعليق صوتي WAV"), ImportNarration),
        Action(L("Remove slide narration", "スライドのナレーションを削除", "إزالة التعليق الصوتي للشريحة"), () => Run("remove_narration", new())),
        new TextBlock { Text = L("Narration starts with the slide. The recording is embedded in the PowerPoint file.", "ナレーションはスライドと同時に開始し、PowerPoint ファイルに埋め込まれます。", "يبدأ التعليق الصوتي مع الشريحة ويُضمّن التسجيل في ملف PowerPoint."), TextWrapping = TextWrapping.Wrap, MaxWidth = 350 });

    private async Task ImportNarration()
    {
        if (Current is null || TopLevel.GetTopLevel(this) is not Window owner) return; var slideId = selectedSlide;
        var files = await owner.StorageProvider.OpenFilePickerAsync(new() { Title = L("Import narration", "ナレーションを取り込む", "استيراد تعليق صوتي"), AllowMultiple = false, FileTypeFilter = [new("PCM WAV") { Patterns = ["*.wav"] }] });
        if (files.Count == 0) return; await using var input = await files[0].OpenReadAsync(); var bytes = await ReadBounded(input, PresentationMedia.MaximumBytes);
        var duration = NarrationAudio.WaveDurationMilliseconds(bytes) ?? throw new ArgumentException(L("Choose a PCM WAV recording so the duration can be measured from its samples.", "長さを正確に測定できる PCM WAV 録音を選択してください。", "اختر تسجيل PCM WAV لقياس مدته من العينات الصوتية."));
        var advance = new CheckBox { Content = L("Advance after narration", "ナレーション終了後に次へ", "الانتقال بعد التعليق الصوتي"), IsChecked = true };
        var apply = new Button { Content = L("Use narration", "ナレーションを使用", "استخدام التعليق الصوتي") }; var cancel = new Button { Content = vm.Text["close"] }; var error = new TextBlock { TextWrapping = TextWrapping.Wrap };
        var preview = new NativeMediaPlayer(vm.Text.Language) { Height = 200 }; var window = new Window { Title = L("Review narration", "ナレーションを確認", "مراجعة التعليق الصوتي"), Width = 590, Height = 380, WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Content = NativeUi.Stack(new TextBlock { Text = files[0].Name + " · " + TimeSpan.FromMilliseconds(duration).ToString(@"mm\:ss", CultureInfo.InvariantCulture) }, preview, advance, NativeUi.Row(apply, cancel), error) };
        preview.Open(PresentationMedia.Inspect(bytes)); cancel.Click += (_, _) => window.Close();
        apply.Click += async (_, _) => { apply.IsEnabled = false; try { await Run("set_narration", new() { ["slideId"] = slideId, ["base64"] = Convert.ToBase64String(bytes), ["autoAdvance"] = advance.IsChecked == true }); window.Close(); } catch (Exception exception) { error.Text = exception.Message; apply.IsEnabled = true; } };
        try { await window.ShowDialog(owner); } finally { preview.Dispose(); }
    }

    private async Task RecordNarration()
    {
        if (Current is null || TopLevel.GetTopLevel(this) is not Window owner) return; var slideId = selectedSlide;
        NativeNarrationRecorder? recorder = null; NativeMediaPlayer? player = null; var closed = false; var busy = false;
        var record = new Button { Content = L("Record", "録音", "تسجيل"), IsEnabled = NativeNarrationRecorder.IsAvailable };
        var pause = new Button { Content = L("Pause", "一時停止", "إيقاف مؤقت"), IsEnabled = false }; var stop = new Button { Content = L("Stop", "停止", "إيقاف"), IsEnabled = false };
        var insert = new Button { Content = L("Use recording", "録音を使用", "استخدام التسجيل"), IsEnabled = false }; var close = new Button { Content = vm.Text["close"] };
        var elapsed = new TextBlock { Text = "00:00", FontSize = 28, HorizontalAlignment = HorizontalAlignment.Center }; var level = new ProgressBar { Minimum = 0, Maximum = 100, Height = 8 };
        var status = new TextBlock { TextWrapping = TextWrapping.Wrap, Text = NativeNarrationRecorder.IsAvailable ? L("Record from the Windows default microphone. Pause excludes the break from the recording. Limit: about 17 minutes per slide.", "Windows の既定のマイクから録音します。一時停止した時間は録音に含まれません。上限は 1 枚あたり約 17 分です。", "سجّل من ميكروفون Windows الافتراضي. لا تُضاف فترة الإيقاف المؤقت إلى التسجيل. الحد نحو 17 دقيقة لكل شريحة.") : L("Microphone capture is available on Windows. Use Import WAV narration to embed an existing recording on this platform.", "マイク録音は Windows で利用できます。この環境では WAV ナレーションの取り込みを使用してください。", "التسجيل من الميكروفون متاح في Windows. استخدم استيراد تعليق صوتي WAV لإضافة تسجيل موجود على هذا النظام.") };
        var advance = new CheckBox { Content = L("Advance after narration", "ナレーション終了後に次へ", "الانتقال بعد التعليق الصوتي"), IsChecked = true }; var preview = new ContentControl();
        var window = new Window { Title = L("Record slide narration", "スライドのナレーションを録音", "تسجيل تعليق الشريحة"), Width = 620, Height = 470, MinWidth = 540, MinHeight = 420, WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Content = new ScrollViewer { Content = NativeUi.Stack(elapsed, level, NativeUi.Row(record, pause, stop), status, preview, advance, NativeUi.Row(insert, close)) } };
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
        void Update()
        {
            if (closed) return; elapsed.Text = TimeSpan.FromMilliseconds(recorder?.DurationMilliseconds ?? 0).ToString(@"mm\:ss", CultureInfo.InvariantCulture); level.Value = (recorder?.Peak ?? 0) * 100;
            pause.IsEnabled = !busy && recorder is not null && (recorder.IsRecording || recorder.IsPaused); stop.IsEnabled = pause.IsEnabled;
            pause.Content = recorder?.IsPaused == true ? L("Resume", "再開", "استئناف") : L("Pause", "一時停止", "إيقاف مؤقت");
            insert.IsEnabled = !busy && recorder?.IsStopped == true && recorder.Error is null && recorder.DurationMilliseconds > 0;
            record.IsEnabled = !busy && NativeNarrationRecorder.IsAvailable && (recorder is null || recorder.IsStopped);
            record.Content = recorder?.IsStopped == true ? L("New take", "録り直す", "تسجيل جديد") : L("Record", "録音", "تسجيل");
            if (recorder?.Error is { } failure) status.Text = failure.Message;
            else if (recorder?.LimitReached == true) status.Text = L("The recording reached the embedded audio size limit and stopped. Review this take before inserting it.", "埋め込み音声の容量上限に達したため録音を停止しました。挿入前に確認してください。", "بلغ التسجيل الحد الأقصى لحجم الصوت المضمن فتوقف. راجع التسجيل قبل إدراجه.");
        }
        async Task Finish()
        {
            if (recorder is null || busy) return; busy = true; Update();
            try
            {
                await recorder.StopAsync(); if (closed) return; if (recorder.Error is not null) throw recorder.Error;
                var bytes = recorder.GetWave(); player?.Dispose(); player = new NativeMediaPlayer(vm.Text.Language) { Height = 180 }; preview.Content = player; player.Open(PresentationMedia.Inspect(bytes));
                status.Text = L("Recording stopped. Review it, start a new take, or use it on this slide.", "録音を停止しました。確認、録り直し、スライドへの適用ができます。", "توقف التسجيل. يمكنك مراجعته أو تسجيله مجددًا أو استخدامه في هذه الشريحة.");
            }
            catch (Exception error) { status.Text = error.Message; }
            finally { busy = false; Update(); }
        }
        record.Click += async (_, _) =>
        {
            if (busy) return; busy = true; Update();
            try { player?.Dispose(); player = null; preview.Content = null; if (recorder is not null) await recorder.DisposeAsync(); if (closed) return; recorder = new(); recorder.Start(); status.Text = L("Recording…", "録音中…", "جارٍ التسجيل…"); }
            catch (Exception error) { status.Text = error.Message; }
            finally { busy = false; Update(); }
        };
        pause.Click += (_, _) => { try { if (recorder?.IsPaused == true) recorder.Resume(); else recorder?.Pause(); } catch (Exception error) { status.Text = error.Message; } Update(); };
        stop.Click += async (_, _) => await Finish();
        insert.Click += async (_, _) =>
        {
            if (recorder is null || busy) return; busy = true; Update();
            try { var wave = recorder.GetWave(); await Run("set_narration", new JsonObject { ["slideId"] = slideId, ["base64"] = Convert.ToBase64String(wave), ["autoAdvance"] = advance.IsChecked == true }); window.Close(); }
            catch (Exception error) { status.Text = error.Message; }
            finally { busy = false; Update(); }
        };
        close.Click += (_, _) => window.Close(); timer.Tick += (_, _) => Update(); window.Opened += (_, _) => timer.Start(); window.Closed += (_, _) => { closed = true; timer.Stop(); };
        try { await window.ShowDialog(owner); } finally { timer.Stop(); player?.Dispose(); if (recorder is not null) await recorder.DisposeAsync(); }
    }
}
