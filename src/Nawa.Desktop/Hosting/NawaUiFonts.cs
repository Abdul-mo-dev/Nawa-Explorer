using Avalonia;
using Avalonia.Media;

namespace Nawa.Desktop.Hosting;

/// <summary>
/// Prefer the installed Windows UI face while retaining a bundled fallback for
/// detached controls and non-Windows hosts. Office document fonts are separate.
/// </summary>
public static class NawaUiFonts
{
    public static AppBuilder WithNawaUiFonts(this AppBuilder builder) => builder.WithInterFont()
        .With(new FontManagerOptions { DefaultFamilyName = OperatingSystem.IsWindows() ? "Segoe UI" : "fonts:Inter#Inter" });
}
