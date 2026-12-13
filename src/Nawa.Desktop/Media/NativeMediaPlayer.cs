using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using LibVLCSharp.Shared;
using Nawa.Documents;

namespace Nawa.Desktop.Media;

/// <summary>In-process, bounded, local media playback through LibVLC's decoded video callbacks.</summary>
public sealed class NativeMediaPlayer : UserControl, IDisposable
{
    private static readonly object Initialization = new();
    private static bool initialized;
    private readonly Image image = new() { Stretch = Stretch.Uniform };
    private readonly TextBlock status = new() { TextWrapping = TextWrapping.Wrap };
    private readonly Slider seek = new() { Minimum = 0, Maximum = 1, Width = 250 };
    private readonly Button play = new();
    private readonly DispatcherTimer clock = new() { Interval = TimeSpan.FromMilliseconds(250) };
    private readonly SemaphoreSlim pixelsGate = new(1, 1);
    private readonly string language;
    private LibVLC? vlc;
    private LibVLCSharp.Shared.Media? media;
    private MediaPlayer? player;
    private MemoryStream? source;
    private StreamMediaInput? input;
    private WriteableBitmap? bitmap;
    private IntPtr allocation, pixels;
    private uint width, height, pitch;
    private bool disposed, updatingSeek;
    private int postedFrame;
    private long pendingSeek = -1;
    // LibVLC holds unmanaged function pointers for the full playback lifetime.
    private readonly MediaPlayer.LibVLCVideoFormatCb formatCallback;
    private readonly MediaPlayer.LibVLCVideoCleanupCb cleanupCallback;
    private readonly MediaPlayer.LibVLCVideoLockCb lockCallback;
    private readonly MediaPlayer.LibVLCVideoUnlockCb unlockCallback;
    private readonly MediaPlayer.LibVLCVideoDisplayCb displayCallback;
    public bool IsPlaying => player?.IsPlaying == true;
    public bool IsAvailable => player is not null;
    public event Action<string>? PlaybackError;
    public NativeMediaPlayer(string language = "en")
    {
        this.language = language; status.Foreground = Brushes.White;
        formatCallback = Configure; cleanupCallback = Cleanup; lockCallback = Lock; unlockCallback = Unlock; displayCallback = (_, _) => { };
        play.Content = L("Play", "再生", "تشغيل"); play.Click += (_, _) => Toggle();
        var stop = new Button { Content = L("Stop", "停止", "إيقاف") }; stop.Click += (_, _) => Stop();
        var mute = new CheckBox { Content = L("Mute", "ミュート", "كتم") }; mute.IsCheckedChanged += (_, _) => { if (player is not null) player.Mute = mute.IsChecked == true; };
        var volume = new Slider { Minimum = 0, Maximum = 100, Value = 80, Width = 100 }; volume.ValueChanged += (_, _) => { if (player is not null) player.Volume = (int)volume.Value; };
        seek.ValueChanged += (_, _) => { if (!updatingSeek && player?.IsSeekable == true) player.Time = (long)seek.Value; };
        var controls = new WrapPanel { Orientation = Orientation.Horizontal, Children = { play, stop, seek, mute, new TextBlock { Text = L("Volume", "音量", "الصوت"), VerticalAlignment = VerticalAlignment.Center }, volume } };
        var grid = new Grid { RowDefinitions = new("*,Auto,Auto"), Background = Brushes.Black }; grid.Children.Add(image); Grid.SetRow(controls, 1); grid.Children.Add(controls); Grid.SetRow(status, 2); grid.Children.Add(status); Content = grid;
        clock.Tick += (_, _) => UpdateClock();
    }
    public void Open(EmbeddedPresentationMedia asset, bool autoPlay = false)
    {
        if (disposed) throw new ObjectDisposedException(nameof(NativeMediaPlayer));
        if (player is not null) throw new InvalidOperationException("Create a fresh player when changing the media source.");
        _ = PresentationMedia.Inspect(asset.Bytes);
        try
        {
            lock (Initialization)
            {
                if (!initialized)
                {
                    if (OperatingSystem.IsWindows())
                    {
                        var architecture = RuntimeInformation.ProcessArchitecture switch { Architecture.X64 => "win-x64", Architecture.Arm64 => "win-arm64", _ => throw new PlatformNotSupportedException("The bundled Windows player requires x64 or ARM64.") };
                        var directory = Path.Combine(AppContext.BaseDirectory, "libvlc", architecture);
                        if (!File.Exists(Path.Combine(directory, "libvlc.dll")) || !File.Exists(Path.Combine(directory, "libvlccore.dll"))) throw new DllNotFoundException(L("The matching bundled VLC media libraries are missing from this installation.", "このインストールには対応する VLC メディアライブラリがありません。", "مكتبات VLC المرفقة المناسبة مفقودة من هذا التثبيت."));
                        LibVLCSharp.Shared.Core.Initialize(directory);
                    }
                    else LibVLCSharp.Shared.Core.Initialize();
                    initialized = true;
                }
            }
            vlc = new LibVLC("--no-video-title-show", "--no-osd", "--no-stats", "--no-metadata-network-access", "--no-sub-autodetect-file");
            source = new MemoryStream(asset.Bytes, false); input = new StreamMediaInput(source); media = new LibVLCSharp.Shared.Media(vlc, input);
            // Force a verified container demuxer. Embedded playlists and URLs never
            // become implicit media children, and no path is handed to VLC.
            media.AddOption(":demux=" + asset.Demuxer); media.AddOption(":network-caching=0");
            player = new MediaPlayer(media) { EnableKeyInput = false, EnableMouseInput = false, Volume = 80 };
            player.SetVideoCallbacks(lockCallback, unlockCallback, displayCallback); player.SetVideoFormatCallbacks(formatCallback, cleanupCallback);
            player.Playing += (_, _) => Dispatcher.UIThread.Post(() => { if (!disposed && player is not null && pendingSeek >= 0) { player.Time = pendingSeek; pendingSeek = -1; } });
            player.EncounteredError += (_, _) => Dispatcher.UIThread.Post(() => Error(L("This media could not be decoded by the bundled player.", "このメディアはプレーヤーでデコードできませんでした。", "تعذر فك ترميز هذه الوسائط باستخدام المشغل المرفق.")));
            player.EndReached += (_, _) => Dispatcher.UIThread.Post(() => { if (!disposed) { play.Content = L("Replay", "もう一度再生", "إعادة التشغيل"); UpdateClock(); } });
            status.Text = L("Embedded media · ready", "埋め込みメディア · 再生可能", "وسائط مضمنة · جاهزة"); clock.Start(); if (autoPlay) Play();
        }
        catch (Exception error) when (error is DllNotFoundException or TypeInitializationException or VLCException or PlatformNotSupportedException or EntryPointNotFoundException)
        {
            ReleaseNative(); var message = OperatingSystem.IsWindows() ? error.Message : L("Native media playback requires libvlc on this operating system. The embedded media and poster remain intact.", "この OS のメディア再生には libvlc が必要です。埋め込みメディアとポスターは保持されています。", "يتطلب تشغيل الوسائط الأصلي libvlc على نظام التشغيل هذا. تبقى الوسائط المضمنة وصورة المعاينة محفوظتين."); Error(message);
        }
    }
    public void Play() { if (player is null || disposed) return; if (!player.Play()) { Error(L("The media player could not start.", "再生を開始できませんでした。", "تعذر بدء مشغل الوسائط.")); return; } play.Content = L("Pause", "一時停止", "إيقاف مؤقت"); }
    public void SeekTo(double milliseconds) { if (player is null || disposed || !double.IsFinite(milliseconds)) return; var time = (long)Math.Clamp(milliseconds, 0, 86400000); if (player.IsPlaying && player.IsSeekable) player.Time = time; else pendingSeek = time; }
    public void SetVolume(int value) { if (player is not null && !disposed) player.Volume = Math.Clamp(value, 0, 100); }
    public void Pause() { if (player is null || disposed) return; player.SetPause(true); play.Content = L("Play", "再生", "تشغيل"); }
    public void Stop() { if (player is null || disposed) return; player.Stop(); play.Content = L("Play", "再生", "تشغيل"); UpdateClock(); }
    private void Toggle() { if (IsPlaying) Pause(); else Play(); }
    private string L(string english, string japanese, string arabic) => language switch { "ja" => japanese, "ar" => arabic, _ => english };
    private void Error(string message) { if (disposed) return; status.Text = message; PlaybackError?.Invoke(message); }
    private void UpdateClock()
    {
        if (disposed || player is null) return; updatingSeek = true; seek.Maximum = Math.Max(1, player.Length); seek.Value = Math.Clamp(player.Time, 0, seek.Maximum); seek.IsEnabled = player.IsSeekable; updatingSeek = false;
        if (player.Length > 0) status.Text = TimeSpan.FromMilliseconds(Math.Max(0, player.Time)).ToString(@"mm\:ss") + " / " + TimeSpan.FromMilliseconds(player.Length).ToString(@"mm\:ss");
    }
    private uint Configure(ref IntPtr opaque, IntPtr chroma, ref uint w, ref uint h, ref uint pitches, ref uint lines)
    {
        if (disposed || w == 0 || h == 0 || w > 65536 || h > 65536) return 0;
        pixelsGate.Wait();
        try
        {
            FreePixels(); var scale = Math.Min(1d, Math.Min(1920d / w, 1080d / h)); w = (uint)Math.Max(1, Math.Round(w * scale)); h = (uint)Math.Max(1, Math.Round(h * scale));
            width = w; height = h; pitch = pitches = checked((w * 4 + 31) / 32 * 32); lines = (h + 31) / 32 * 32;
            var bytes = checked((int)(pitch * lines)); allocation = Marshal.AllocHGlobal(bytes + 31); pixels = new IntPtr((allocation.ToInt64() + 31) & ~31L); Marshal.Copy("RV32"u8.ToArray(), 0, chroma, 4); return 1;
        }
        catch (Exception error) when (error is OutOfMemoryException or OverflowException) { FreePixels(); return 0; }
        finally { pixelsGate.Release(); }
    }
    private IntPtr Lock(IntPtr opaque, IntPtr planes) { pixelsGate.Wait(); Marshal.WriteIntPtr(planes, pixels); return IntPtr.Zero; }
    private void Unlock(IntPtr opaque, IntPtr picture, IntPtr planes)
    {
        try
        {
            if (disposed || pixels == IntPtr.Zero || Interlocked.CompareExchange(ref postedFrame, 1, 0) != 0) return;
            var w = (int)width; var h = (int)height; var stride = (int)pitch; var buffer = new byte[checked(stride * h)]; Marshal.Copy(pixels, buffer, 0, buffer.Length);
            Dispatcher.UIThread.Post(() =>
            {
                try
                {
                    if (disposed) return;
                    if (bitmap is null || bitmap.PixelSize.Width != w || bitmap.PixelSize.Height != h) { var previous = bitmap; bitmap = new WriteableBitmap(new(w, h), new(96, 96), PixelFormat.Bgra8888, AlphaFormat.Opaque); image.Source = bitmap; previous?.Dispose(); }
                    using var frame = bitmap.Lock(); for (var row = 0; row < h; row++) Marshal.Copy(buffer, row * stride, IntPtr.Add(frame.Address, row * frame.RowBytes), w * 4); image.InvalidateVisual();
                }
                finally { Interlocked.Exchange(ref postedFrame, 0); }
            }, DispatcherPriority.Render);
        }
        catch (Exception error) when (error is OutOfMemoryException or OverflowException) { Interlocked.Exchange(ref postedFrame, 0); }
        finally { pixelsGate.Release(); }
    }
    private void Cleanup(ref IntPtr opaque) { pixelsGate.Wait(); try { FreePixels(); } finally { pixelsGate.Release(); } }
    private void FreePixels() { if (allocation != IntPtr.Zero) Marshal.FreeHGlobal(allocation); allocation = pixels = IntPtr.Zero; }
    private void ReleaseNative()
    {
        clock.Stop(); if (player is not null) { player.Stop(); player.Dispose(); player = null; }
        media?.Dispose(); media = null; input?.Dispose(); input = null; source?.Dispose(); source = null; vlc?.Dispose(); vlc = null; var opaque = IntPtr.Zero; Cleanup(ref opaque);
    }
    public void Dispose() { if (disposed) return; disposed = true; ReleaseNative(); image.Source = null; bitmap?.Dispose(); bitmap = null; }
}
