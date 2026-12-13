using Avalonia;
using Nawa.Desktop.Hosting;

namespace Nawa.Desktop;

public static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        if (args.Contains("--version", StringComparer.Ordinal)) { Console.WriteLine("Nawa standalone C# · " + typeof(Program).Assembly.GetName().Version); return 0; }
        return BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    }

    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<App>().UsePlatformDetect().WithNawaUiFonts().LogToTrace();
}
