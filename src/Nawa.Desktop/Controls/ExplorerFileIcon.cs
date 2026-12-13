using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;

namespace Nawa.Desktop.Controls;

/// <summary>Explorer file-type icons from the Windows shell, with bounded native-vector fallbacks.</summary>
public static class ExplorerFileIcon
{
    private sealed class ShellIconHost : ContentControl { public CachedIcon? Request { get; set; } }
    private sealed class CachedIcon(Task<byte[]?> pixels, int size)
    {
        public Task<byte[]?> Pixels { get; } = pixels;
        public int Size { get; } = size;
        public Bitmap? Image { get; set; }
        public bool Converted { get; set; }
    }
    private static readonly Dictionary<string, CachedIcon> Cache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly object CacheGate = new();
    private static readonly SemaphoreSlim Workers = new(2, 2);
    private const int MaximumCachedTypes = 128;

    public static Control Create(string path, string kind, bool directory, double size = 16)
    {
        if (kind == "drive") return ExplorerIcon.Create("drive", size);
        var fallback = directory ? ExplorerIcon.Create("folder", size) : Fallback(kind, Path.GetExtension(path).ToLowerInvariant(), size);
        var host = new ShellIconHost { Name = "NawaExplorerFileIcon", Tag = "native-fallback", Content = fallback,
            Width = size, Height = size, MinWidth = 0, MinHeight = 0, IsHitTestVisible = false, VerticalAlignment = VerticalAlignment.Center,
            HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Stretch };
        // File badges and shell images are authored artwork (including letters),
        // not directional navigation. Keep those pixels intact in an RTL row.
        if (!directory) host.FlowDirection = FlowDirection.LeftToRight;
        if (OperatingSystem.IsWindows())
        {
            UpdateShellIcon(host, path, directory, size, 1);
            host.AttachedToVisualTree += (_, _) => UpdateShellIcon(host, path, directory, size, TopLevel.GetTopLevel(host)?.RenderScaling ?? 1);
        }
        return host;
    }

    private static void UpdateShellIcon(ShellIconHost host, string path, bool directory, double logicalSize, double scaling)
    {
        // Use the next shell size up, including for 18-DIP rows and 16-DIP icons
        // on a 125–200% display. Attachment provides the actual owning window DPI.
        var request = RequestShellIcon(path, directory, logicalSize * scaling <= 16 ? 16 : 32);
        if (request is null || ReferenceEquals(host.Request, request)) return;
        host.Request = request;
        if (request.Pixels.IsCompletedSuccessfully) ApplyShellIcon(host, request);
        else _ = CompleteShellIconAsync(new WeakReference<ShellIconHost>(host), request);
    }

    private static CachedIcon? RequestShellIcon(string path, bool directory, int size)
    {
        var extension = Path.GetExtension(path).ToLowerInvariant();
        if (extension.Length > 24) extension = "";
        var key = (directory ? "folder" : extension) + ":" + size;
        lock (CacheGate)
        {
            if (Cache.TryGetValue(key, out var existing)) return existing;
            if (Cache.Count >= MaximumCachedTypes) return null;
            // One shared request per type/size, including unsuccessful lookups. Native
            // association handlers never run on the UI thread or under this cache lock.
            var request = new CachedIcon(Task.Run(async () =>
            {
                await Workers.WaitAsync().ConfigureAwait(false);
                try { return ReadShellIcon(extension, directory, size); }
                finally { Workers.Release(); }
            }), size);
            Cache.Add(key, request); return request;
        }
    }

    private static async Task CompleteShellIconAsync(WeakReference<ShellIconHost> target, CachedIcon request)
    {
        try { await request.Pixels.ConfigureAwait(false); }
        catch (Exception error) when (RecoverableIconError(error)) { return; }
        Dispatcher.UIThread.Post(() => { if (target.TryGetTarget(out var host)) ApplyShellIcon(host, request); });
    }

    private static void ApplyShellIcon(ShellIconHost host, CachedIcon request)
    {
        // A slower 16px request must not replace a newer DPI-aware 32px request.
        if (!ReferenceEquals(host.Request, request)) return;
        // Bitmap creation and visual replacement stay on the UI thread. Several rows
        // share this immutable image; completed failures retain the immediate fallback.
        if (!request.Converted)
        {
            request.Converted = true;
            if (request.Pixels.Result is { } pixels)
            {
                WriteableBitmap? bitmap = null;
                try
                {
                    bitmap = new WriteableBitmap(new PixelSize(request.Size, request.Size), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Premul);
                    using (var locked = bitmap.Lock())
                        for (var row = 0; row < request.Size; row++) Marshal.Copy(pixels, row * request.Size * 4, locked.Address + row * locked.RowBytes, request.Size * 4);
                    request.Image = bitmap; bitmap = null;
                }
                catch (Exception error) when (RecoverableIconError(error)) { /* Retain the immediate vector fallback. */ }
                finally { bitmap?.Dispose(); }
            }
        }
        if (request.Image is { } image)
        {
            host.Tag = "windows-shell"; host.Content = new Image { Source = image, Stretch = Stretch.Uniform, IsHitTestVisible = false };
        }
    }

    private static bool RecoverableIconError(Exception error) => error is DllNotFoundException or EntryPointNotFoundException or ExternalException or ArgumentException or InvalidOperationException or NotSupportedException;

    private static byte[]? ReadShellIcon(string extension, bool directory, int size)
    {
        var initialized = false;
        try
        {
            // SHGetFileInfo requires COM. A bounded pool worker initializes its MTA
            // explicitly and balances both S_OK and S_FALSE with CoUninitialize.
            var result = CoInitializeEx(IntPtr.Zero, 0);
            if (result < 0) return null;
            initialized = true;
            // USEFILEATTRIBUTES asks for the registered file-type icon. It does not
            // open the user's document, extract thumbnails, or inspect a network path.
            var shellResult = SHGetFileInfoW(directory ? "NawaFolder" : "NawaFile" + extension, directory ? 0x10u : 0x80u,
                out var information, (uint)Marshal.SizeOf<ShellFileInformation>(), 0x100u | 0x10u | (size == 16 ? 1u : 0u));
            if (shellResult == IntPtr.Zero || information.Icon == IntPtr.Zero) return null;
            try
            {
                var pixels = RenderIcon(information.Icon, size, 3);
                if (pixels is null) return null;
                if (!Enumerable.Range(0, size * size).Any(index => pixels[index * 4 + 3] != 0))
                {
                    var mask = RenderIcon(information.Icon, size, 1);
                    if (mask is null) return null;
                    for (var index = 0; index < size * size; index++)
                    {
                        var offset = index * 4; pixels[offset + 3] = (byte)(255 - mask[offset]);
                        if (pixels[offset + 3] == 0) pixels[offset] = pixels[offset + 1] = pixels[offset + 2] = 0;
                    }
                }
                return pixels;
            }
            finally { DestroyIcon(information.Icon); }
        }
        catch (Exception error) when (error is DllNotFoundException or EntryPointNotFoundException or ExternalException or ArgumentException) { return null; }
        finally { if (initialized) CoUninitialize(); }
    }

    private static byte[]? RenderIcon(IntPtr icon, int size, uint flags)
    {
        var info = new BitmapInformation { Header = new() { Size = 40, Width = size, Height = -size, Planes = 1, BitCount = 32, SizeImage = (uint)(size * size * 4) } };
        var dc = CreateCompatibleDC(IntPtr.Zero); if (dc == IntPtr.Zero) return null;
        IntPtr bitmap = IntPtr.Zero, previous = IntPtr.Zero;
        try
        {
            bitmap = CreateDIBSection(dc, ref info, 0, out var bits, IntPtr.Zero, 0); if (bitmap == IntPtr.Zero || bits == IntPtr.Zero) return null;
            previous = SelectObject(dc, bitmap); if (previous == IntPtr.Zero || previous == new IntPtr(-1)) { previous = IntPtr.Zero; return null; }
            var pixels = new byte[size * size * 4]; Marshal.Copy(pixels, 0, bits, pixels.Length);
            if (!DrawIconEx(dc, 0, 0, icon, size, size, 0, IntPtr.Zero, flags)) return null;
            // CreateDIBSection requires synchronization before directly reading bits
            // that GDI has drawn. Flush this worker's batch before Marshal.Copy.
            if (!GdiFlush()) return null;
            Marshal.Copy(bits, pixels, 0, pixels.Length); return pixels;
        }
        finally { if (previous != IntPtr.Zero) SelectObject(dc, previous); if (bitmap != IntPtr.Zero) DeleteObject(bitmap); DeleteDC(dc); }
    }

    private static Control Fallback(string kind, string extension, double size)
    {
        var (accent, letter) = kind switch
        {
            "docs" => ("#185ABD", "W"), "sheets" => ("#107C41", extension is ".csv" or ".tsv" ? "CSV" : "X"), "slides" => ("#C43E1C", "P"),
            "pdf" => ("#D6332F", "PDF"), "markdown" => ("#46525E", "M↓"), "html" => ("#D45F22", "<>"),
            "image" => ("#2384B8", ""), "email" => ("#0078D4", "@"), "audio" => ("#7956A5", "♪"), "video" => ("#7956A5", "▶"), _ => ("#7C8996", "")
        };
        var canvas = new Canvas { Width = 32, Height = 32 };
        canvas.Children.Add(new Avalonia.Controls.Shapes.Path { Data = Geometry.Parse("M8 1h15l7 7v23H8Z"), Fill = Brushes.White, Stroke = Brush.Parse("#A9B1BA"), StrokeThickness = 1 });
        canvas.Children.Add(new Avalonia.Controls.Shapes.Path { Data = Geometry.Parse("M23 1v7h7"), Fill = Brush.Parse("#E2E7EC"), Stroke = Brush.Parse("#A9B1BA"), StrokeThickness = .7 });
        canvas.Children.Add(new Avalonia.Controls.Shapes.Path { Data = Geometry.Parse(kind == "image" ? "M11 23l5-6 4 4 4-7 4 9M14 12h.1" : "M12 12h13M12 16h13M12 20h13M12 24h9"), Stroke = Brush.Parse(accent), StrokeThickness = kind == "image" ? 1.5 : 1, StrokeLineCap = PenLineCap.Round });
        if (letter.Length > 0)
        {
            var label = new TextBlock { Text = letter, Foreground = Brushes.White, FontFamily = FontFamily.Parse("Segoe UI,Inter"), FontWeight = FontWeight.SemiBold,
                FontSize = letter.Length > 2 ? 7.5 : letter.Length > 1 ? 9 : 13, TextAlignment = TextAlignment.Center, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center };
            var badge = new Border { Width = 18, Height = 18, Background = Brush.Parse(accent), CornerRadius = new(1), Child = label }; Canvas.SetLeft(badge, 0); Canvas.SetTop(badge, 10); canvas.Children.Add(badge);
        }
        return new Viewbox { Child = canvas, Width = size, Height = size, Stretch = Stretch.Uniform, IsHitTestVisible = false, VerticalAlignment = VerticalAlignment.Center };
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ShellFileInformation { public IntPtr Icon; public int IconIndex; public uint Attributes; [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string? DisplayName; [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)] public string? TypeName; }
    [StructLayout(LayoutKind.Sequential)]
    private struct BitmapHeader { public uint Size; public int Width, Height; public ushort Planes, BitCount; public uint Compression, SizeImage; public int XPelsPerMeter, YPelsPerMeter; public uint ColorsUsed, ColorsImportant; }
    [StructLayout(LayoutKind.Sequential)] private struct BitmapInformation { public BitmapHeader Header; public uint Colors; }
    [DllImport("ole32.dll")] private static extern int CoInitializeEx(IntPtr reserved, uint apartment);
    [DllImport("ole32.dll")] private static extern void CoUninitialize();
    [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)] private static extern IntPtr SHGetFileInfoW(string path, uint attributes, out ShellFileInformation information, uint size, uint flags);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool DestroyIcon(IntPtr icon);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool DrawIconEx(IntPtr dc, int x, int y, IntPtr icon, int width, int height, uint step, IntPtr brush, uint flags);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleDC(IntPtr dc);
    [DllImport("gdi32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool DeleteDC(IntPtr dc);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateDIBSection(IntPtr dc, ref BitmapInformation info, uint usage, out IntPtr bits, IntPtr section, uint offset);
    [DllImport("gdi32.dll")] private static extern IntPtr SelectObject(IntPtr dc, IntPtr value);
    [DllImport("gdi32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool GdiFlush();
    [DllImport("gdi32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool DeleteObject(IntPtr value);
}
