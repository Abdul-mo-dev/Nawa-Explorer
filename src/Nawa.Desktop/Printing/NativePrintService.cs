using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Nawa.Documents;
using SkiaSharp;

namespace Nawa.Desktop.Printing;

/// <summary>A submission receipt is not a claim that a physical printer finished the job.</summary>
public sealed record NativePrintReceipt(bool Submitted, bool Cancelled, string? JobId = null, int Pages = 0);

/// <summary>Shows print choices before submitting the supplied snapshot to the operating system.</summary>
public static class NativePrintService
{
    public static async Task<NativePrintReceipt> PrintPdfAsync(Window owner, byte[] pdf, string title, string language, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(owner); ArgumentNullException.ThrowIfNull(pdf);
        Dispatcher.UIThread.VerifyAccess(); cancellationToken.ThrowIfCancellationRequested();
        if (pdf.Length is 0 or > 64 * 1024 * 1024) throw new ArgumentException("Print a PDF snapshot of up to 64 MiB.");
        using var document = MiPdf.PdfDocument.Open(pdf); var count = document.PageCount;
        if (count is < 1 or > 1000) throw new DocumentOperationException("PRINT_LIMIT", "Print snapshots of 1–1,000 pages. Select a smaller document or worksheet range.");
        title = string.Concat(title.Where(c => !char.IsControl(c))); if (title.Length > 200) title = title[..200]; if (title.Length == 0) title = "Nawa";
        if (OperatingSystem.IsWindows()) return await PrintWindows(owner, pdf, title, count, cancellationToken);
        if (OperatingSystem.IsLinux() || OperatingSystem.IsMacOS()) return await PrintCups(owner, pdf, title, count, language, cancellationToken);
        throw new PlatformNotSupportedException("Native printing supports Windows, Linux and macOS.");
    }

    private static async Task<NativePrintReceipt> PrintWindows(Window owner, byte[] pdf, string title, int pages, CancellationToken cancellationToken)
    {
        // Published Windows targets are x64/ARM64. The historical 32-bit common
        // dialog uses different packing, so never send this layout to an x86 API.
        if (IntPtr.Size != 8 || Marshal.SizeOf<PrintDialogData>() != 120) throw new PlatformNotSupportedException("Native Windows printing requires the win-x64 or win-arm64 Nawa build.");
        var dialog = new PrintDialogData
        {
            Size = Marshal.SizeOf<PrintDialogData>(), Owner = owner.TryGetPlatformHandle()?.Handle ?? IntPtr.Zero,
            Flags = 0x00000100 /* RETURNDC */ | 0x00000004 /* NOSELECTION */ | 0x00040000 /* USEDEVMODECOPIESANDCOLLATE */ | 0x00100000 /* HIDEPRINTTOFILE */,
            FromPage = 1, ToPage = (ushort)pages, MinimumPage = 1, MaximumPage = (ushort)pages, Copies = 1
        };
        try
        {
            if (!PrintDialog(ref dialog))
            {
                var error = CommonDialogError(); if (error == 0) return new(false, true);
                throw new Win32Exception((int)error, "Windows could not open the print dialog (0x" + error.ToString("X", CultureInfo.InvariantCulture) + ").");
            }
            cancellationToken.ThrowIfCancellationRequested();
            if (dialog.DeviceContext == IntPtr.Zero) throw new InvalidOperationException("The selected printer did not supply a print device context.");
            var first = (dialog.Flags & 0x2) != 0 ? Math.Clamp((int)dialog.FromPage, 1, pages) : 1;
            var last = (dialog.Flags & 0x2) != 0 ? Math.Clamp((int)dialog.ToPage, first, pages) : pages;
            var dc = dialog.DeviceContext;
            return await Task.Run(async () =>
            {
                var information = new DocumentInfo { Size = Marshal.SizeOf<DocumentInfo>(), Name = title };
                var job = StartDocument(dc, ref information); if (job <= 0) throw new Win32Exception(Marshal.GetLastWin32Error(), "The printer did not accept the print job.");
                var ended = false;
                try
                {
                    var width = GetDeviceCapabilities(dc, 8); var height = GetDeviceCapabilities(dc, 10);
                    if (width <= 0 || height <= 0) throw new InvalidOperationException("The printer reported no printable page area.");
                    _ = SetStretchMode(dc, 4);
                    for (var page = first; page <= last; page++)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        using var decoded = SKBitmap.Decode(await PdfRendering.RenderPageAsync(pdf, page, 4096, cancellationToken)) ?? throw new InvalidDataException("The PDF page could not be rendered for printing.");
                        using var bitmap = new SKBitmap(new SKImageInfo(decoded.Width, decoded.Height, SKColorType.Bgra8888, SKAlphaType.Opaque));
                        using (var canvas = new SKCanvas(bitmap)) { canvas.Clear(SKColors.White); canvas.DrawBitmap(decoded, 0, 0); }
                        var factor = Math.Min((double)width / bitmap.Width, (double)height / bitmap.Height);
                        var drawWidth = Math.Max(1, (int)Math.Round(bitmap.Width * factor)); var drawHeight = Math.Max(1, (int)Math.Round(bitmap.Height * factor));
                        var header = new BitmapInformation { Header = new() { Size = 40, Width = bitmap.Width, Height = -bitmap.Height, Planes = 1, BitCount = 32, SizeImage = (uint)bitmap.ByteCount } };
                        if (StartPage(dc) <= 0) throw new Win32Exception(Marshal.GetLastWin32Error(), "The printer could not start a page.");
                        var written = StretchBitmap(dc, (width - drawWidth) / 2, (height - drawHeight) / 2, drawWidth, drawHeight, 0, 0, bitmap.Width, bitmap.Height, bitmap.GetPixels(), ref header, 0, 0x00CC0020);
                        if (written is 0 or -1) throw new Win32Exception(Marshal.GetLastWin32Error(), "The printer could not draw the PDF page.");
                        if (EndPage(dc) <= 0) throw new Win32Exception(Marshal.GetLastWin32Error(), "The printer could not finish a page.");
                    }
                    cancellationToken.ThrowIfCancellationRequested();
                    if (EndDocument(dc) <= 0) throw new Win32Exception(Marshal.GetLastWin32Error(), "The print spooler could not finish receiving the job.");
                    ended = true; return new NativePrintReceipt(true, false, job.ToString(CultureInfo.InvariantCulture), last - first + 1);
                }
                finally { if (!ended) _ = AbortDocument(dc); }
            }, cancellationToken);
        }
        finally
        {
            if (dialog.DeviceContext != IntPtr.Zero) _ = DeleteDeviceContext(dialog.DeviceContext);
            if (dialog.DeviceMode != IntPtr.Zero) _ = GlobalFree(dialog.DeviceMode);
            if (dialog.DeviceNames != IntPtr.Zero) _ = GlobalFree(dialog.DeviceNames);
        }
    }

    private static async Task<NativePrintReceipt> PrintCups(Window owner, byte[] pdf, string title, int pages, string language, CancellationToken cancellationToken)
    {
        string L(string en, string ja, string ar) => language switch { "ja" => ja, "ar" => ar, _ => en };
        var lp = FindCupsCommand("lp"); var lpstat = FindCupsCommand("lpstat");
        if (lp is null || lpstat is null) throw new PlatformNotSupportedException(L("Printing requires the operating system's CUPS print service (lp and lpstat). Configure a printer in system settings, then retry.", "印刷には OS の CUPS 印刷サービス（lp と lpstat）が必要です。システム設定でプリンターを登録して再試行してください。", "تتطلب الطباعة خدمة CUPS في النظام مع lp وlpstat. أضف طابعة في إعدادات النظام ثم أعد المحاولة."));
        var listing = await RunCups(lpstat, ["-a"], null, cancellationToken);
        var printers = listing.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(line => line.Split(' ', 2)[0].Trim()).Where(name => name.Length is > 0 and <= 255 && !name.Any(char.IsControl)).Distinct(StringComparer.Ordinal).ToArray();
        if (listing.ExitCode != 0 || printers.Length == 0) throw new InvalidOperationException(L("No available print queues were found. Configure and enable a printer in system settings.", "利用可能な印刷キューがありません。システム設定でプリンターを登録して有効にしてください。", "لم يُعثر على طابعات متاحة. أضف طابعة وفعّلها من إعدادات النظام."));
        var destination = new ComboBox { ItemsSource = printers, SelectedIndex = 0, HorizontalAlignment = HorizontalAlignment.Stretch };
        var from = new NumericUpDown { Minimum = 1, Maximum = pages, Value = 1, Increment = 1, FormatString = "0" };
        var to = new NumericUpDown { Minimum = 1, Maximum = pages, Value = pages, Increment = 1, FormatString = "0" };
        var copies = new NumericUpDown { Minimum = 1, Maximum = 99, Value = 1, Increment = 1, FormatString = "0" };
        var duplex = new CheckBox { Content = L("Print on both sides (long edge)", "両面印刷（長辺とじ）", "الطباعة على الوجهين (الحافة الطويلة)") };
        var error = new TextBlock { TextWrapping = TextWrapping.Wrap };
        var print = new Button { Content = L("Print", "印刷", "طباعة"), IsDefault = true };
        var cancel = new Button { Content = L("Cancel", "キャンセル", "إلغاء"), IsCancel = true };
        var dialog = new Window { Title = L("Print document", "文書を印刷", "طباعة المستند"), Width = 440, SizeToContent = SizeToContent.Height, CanResize = false, WindowStartupLocation = WindowStartupLocation.CenterOwner, FlowDirection = language == "ar" ? FlowDirection.RightToLeft : FlowDirection.LeftToRight };
        StackPanel Field(string label, Control control) => new() { Spacing = 4, Children = { new TextBlock { Text = label, TextWrapping = TextWrapping.Wrap }, control } };
        var content = new StackPanel { Margin = new Thickness(22), Spacing = 12 };
        content.Children.Add(new TextBlock { Text = title, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap });
        content.Children.Add(Field(L("Printer", "プリンター", "الطابعة"), destination));
        content.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12, Children = { Field(L("First page", "最初のページ", "أول صفحة"), from), Field(L("Last page", "最後のページ", "آخر صفحة"), to), Field(L("Copies", "部数", "النسخ"), copies) } });
        content.Children.Add(duplex); content.Children.Add(error);
        content.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 8, Children = { cancel, print } }); dialog.Content = content;
        print.Click += (_, _) => { if (from.Value > to.Value) { error.Text = L("The first page must not follow the last page.", "最初のページは最後のページ以前にしてください。", "يجب ألا تأتي الصفحة الأولى بعد الصفحة الأخيرة."); return; } dialog.Close(true); };
        cancel.Click += (_, _) => dialog.Close(false);
        using var registration = cancellationToken.Register(() => Dispatcher.UIThread.Post(() => dialog.Close(false)));
        if (!await dialog.ShowDialog<bool>(owner)) return new(false, true);
        cancellationToken.ThrowIfCancellationRequested();
        if (destination.SelectedIndex < 0 || destination.SelectedIndex >= printers.Length) throw new ArgumentException(L("Select a printer.", "プリンターを選択してください。", "اختر طابعة."));
        var first = Math.Clamp((int)(from.Value ?? 1), 1, pages); var last = Math.Clamp((int)(to.Value ?? pages), first, pages);
        var arguments = new[] { "-d", printers[destination.SelectedIndex], "-n", ((int)(copies.Value ?? 1)).ToString(CultureInfo.InvariantCulture), "-t", title, "-o", "page-ranges=" + first + "-" + last, "-o", "sides=" + (duplex.IsChecked == true ? "two-sided-long-edge" : "one-sided"), "-o", "fit-to-page", "-" };
        var submission = await RunCups(lp, arguments, pdf, cancellationToken);
        if (submission.ExitCode != 0) throw new InvalidOperationException(L("The print service rejected the job: ", "印刷サービスがジョブを拒否しました: ", "رفضت خدمة الطباعة المهمة: ") + submission.Error.Trim());
        return new(true, false, submission.Output.Trim(), last - first + 1);
    }

    private static string? FindCupsCommand(string name) => new[] { "/usr/bin/" + name, "/bin/" + name, "/usr/local/bin/" + name }.FirstOrDefault(File.Exists);
    private static async Task<(int ExitCode, string Output, string Error)> RunCups(string executable, string[] arguments, byte[]? input, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken); timeout.CancelAfter(TimeSpan.FromSeconds(input is null ? 15 : 60));
        var start = new ProcessStartInfo(executable) { UseShellExecute = false, RedirectStandardInput = input is not null, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true };
        start.Environment["LC_ALL"] = "C"; foreach (var argument in arguments) start.ArgumentList.Add(argument);
        using var process = Process.Start(start) ?? throw new InvalidOperationException("The system print command could not be started.");
        async Task<string> ReadBounded(StreamReader reader)
        {
            var buffer = new char[2048]; var result = new System.Text.StringBuilder();
            while (true) { var read = await reader.ReadAsync(buffer.AsMemory(), timeout.Token); if (read == 0) return result.ToString(); if (result.Length + read > 65536) throw new InvalidDataException("The print service returned an oversized response."); result.Append(buffer, 0, read); }
        }
        try
        {
            var output = ReadBounded(process.StandardOutput); var error = ReadBounded(process.StandardError);
            if (input is not null) { await process.StandardInput.BaseStream.WriteAsync(input, timeout.Token); process.StandardInput.Close(); }
            await process.WaitForExitAsync(timeout.Token); return (process.ExitCode, await output, await error);
        }
        catch { if (!process.HasExited) process.Kill(true); throw; }
    }

    // Win32 PRINTDLGW uses pointer-sized handles and default platform alignment.
    [StructLayout(LayoutKind.Sequential)] private struct PrintDialogData
    {
        internal int Size; internal IntPtr Owner, DeviceMode, DeviceNames, DeviceContext; internal uint Flags;
        internal ushort FromPage, ToPage, MinimumPage, MaximumPage, Copies; internal IntPtr Instance, CustomData, PrintHook, SetupHook, PrintTemplateName, SetupTemplateName, PrintTemplate, SetupTemplate;
    }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)] private struct DocumentInfo
    { internal int Size; [MarshalAs(UnmanagedType.LPWStr)] internal string Name; internal IntPtr Output, DataType; internal uint Type; }
    [StructLayout(LayoutKind.Sequential)] private struct BitmapHeader
    { internal uint Size; internal int Width, Height; internal ushort Planes, BitCount; internal uint Compression, SizeImage; internal int XPixelsPerMeter, YPixelsPerMeter; internal uint ColorsUsed, ColorsImportant; }
    [StructLayout(LayoutKind.Sequential)] private struct BitmapInformation { internal BitmapHeader Header; internal uint Colors; }
    [DllImport("comdlg32.dll", EntryPoint = "PrintDlgW", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool PrintDialog(ref PrintDialogData dialog);
    [DllImport("comdlg32.dll", EntryPoint = "CommDlgExtendedError")] private static extern uint CommonDialogError();
    [DllImport("gdi32.dll", EntryPoint = "StartDocW", CharSet = CharSet.Unicode, SetLastError = true)] private static extern int StartDocument(IntPtr dc, ref DocumentInfo information);
    [DllImport("gdi32.dll", SetLastError = true)] private static extern int StartPage(IntPtr dc);
    [DllImport("gdi32.dll", SetLastError = true)] private static extern int EndPage(IntPtr dc);
    [DllImport("gdi32.dll", EntryPoint = "EndDoc", SetLastError = true)] private static extern int EndDocument(IntPtr dc);
    [DllImport("gdi32.dll", EntryPoint = "AbortDoc")] private static extern int AbortDocument(IntPtr dc);
    [DllImport("gdi32.dll", EntryPoint = "DeleteDC")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool DeleteDeviceContext(IntPtr dc);
    [DllImport("gdi32.dll", EntryPoint = "GetDeviceCaps")] private static extern int GetDeviceCapabilities(IntPtr dc, int index);
    [DllImport("gdi32.dll", EntryPoint = "SetStretchBltMode")] private static extern int SetStretchMode(IntPtr dc, int mode);
    [DllImport("gdi32.dll", EntryPoint = "StretchDIBits", SetLastError = true)] private static extern int StretchBitmap(IntPtr dc, int x, int y, int width, int height, int sourceX, int sourceY, int sourceWidth, int sourceHeight, IntPtr bits, ref BitmapInformation information, uint usage, uint operation);
    [DllImport("kernel32.dll")] private static extern IntPtr GlobalFree(IntPtr memory);
}
