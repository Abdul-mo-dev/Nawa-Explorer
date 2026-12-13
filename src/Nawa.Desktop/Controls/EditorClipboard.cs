using Avalonia.Input;
using Avalonia.Input.Platform;
using Nawa.Documents;

namespace Nawa.Desktop.Controls;

/// <summary>The platform HTML interchange used by every editor, alongside plain text.</summary>
internal static class EditorClipboard
{
    internal static DataFormat<string> HtmlFormat { get; } = DataFormat.CreateStringPlatformFormat(
        OperatingSystem.IsWindows() ? "HTML Format" : OperatingSystem.IsMacOS() ? "public.html" : "text/html");

    internal static async Task<string?> ReadHtmlAsync(IClipboard clipboard)
    {
        var html = await clipboard.TryGetValueAsync(HtmlFormat);
        if (string.IsNullOrWhiteSpace(html)) return null;
        return NativeWordExperience.ClipboardDocumentHtml(html);
    }

    internal static DataTransferItem CreateHtmlTextItem(string html, string text)
    {
        if (html.Length > 8_000_000 || text.Length > 8_000_000) throw new ArgumentException("Clipboard content exceeds 8 MB.");
        var item = new DataTransferItem(); item.SetText(text);
        item.Set(HtmlFormat, OperatingSystem.IsWindows() ? NativeWordExperience.WindowsClipboardHtml(html) : html);
        return item;
    }

    internal static Task SetHtmlAsync(IClipboard clipboard, string html, string text)
    {
        var data = new DataTransfer(); data.Add(CreateHtmlTextItem(html, text));
        return clipboard.SetDataAsync(data);
    }
}
