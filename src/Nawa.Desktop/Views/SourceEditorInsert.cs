using System.Net;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Platform.Storage;
using Nawa.Documents;

namespace Nawa.Desktop.Views;

public sealed partial class SourceDocumentView
{
    private Button SourceLinkMenu()
    {
        var address = new TextBox { Name = "NawaSourceLinkUrl", PlaceholderText = "https://", MinWidth = 280 };
        var label = new TextBox { Name = "NawaSourceLinkText", Text = L("Link text", "リンクの文字", "نص الرابط"), MinWidth = 280 };
        var button = new Button { Content = L("Link", "リンク", "رابط") }; var flyout = new Flyout(); button.Flyout = flyout;
        flyout.Content = NativeUi.Stack(label, address, Button(L("Insert link", "リンクを挿入", "إدراج رابط"), async () =>
        {
            var url = SourceUrl(address.Text, false);
            if (tabs.SelectedIndex == 3 && markdownComposer?.ActiveRichEditor is { } editor)
            {
                if (editor.HasSelection) editor.SetHyperlink(url);
                else editor.InsertHtml("<a href=\"" + WebUtility.HtmlEncode(url) + "\">" + WebUtility.HtmlEncode(label.Text ?? url) + "</a>");
                editor.FocusEditor();
            }
            else if (vm.Kind == "markdown") await InsertSource("[", "](<" + url.Replace(">", "%3E", StringComparison.Ordinal) + ">)", label.Text ?? "");
            else await InsertSource("<a href=\"" + WebUtility.HtmlEncode(url) + "\">", "</a>", WebUtility.HtmlEncode(label.Text ?? ""));
            flyout.Hide();
        }));
        return button;
    }
    private Button SourceImageMenu()
    {
        var address = new TextBox { Name = "NawaSourceImageUrl", PlaceholderText = L("Image URL or relative path", "画像の URL または相対パス", "رابط الصورة أو مسارها النسبي"), MinWidth = 280, MaxWidth = 400 };
        var description = new TextBox { Name = "NawaSourceImageAlt", PlaceholderText = L("Image description", "画像の説明", "وصف الصورة"), MinWidth = 280 };
        var button = new Button { Content = L("Image", "画像", "صورة") }; var flyout = new Flyout(); button.Flyout = flyout;
        flyout.Content = NativeUi.Stack(address, description, Button(L("Choose local image…", "ローカル画像を選択…", "اختيار صورة محلية…"), async () =>
        {
            if (TopLevel.GetTopLevel(this)?.StorageProvider is not { } storage) return;
            var files = await storage.OpenFilePickerAsync(new FilePickerOpenOptions { Title = L("Insert image", "画像を挿入", "إدراج صورة"), AllowMultiple = false,
                FileTypeFilter = [new FilePickerFileType("Images") { Patterns = ["*.png", "*.jpg", "*.jpeg", "*.webp", "*.gif", "*.bmp"] }] });
            if (files.Count == 0) return;
            await using var stream = await files[0].OpenReadAsync(); using var memory = new MemoryStream(); var buffer = new byte[8192]; int count;
            while ((count = await stream.ReadAsync(buffer)) > 0) { if (memory.Length + count > 1_000_000) throw new InvalidDataException("Inline images are limited to 1 MB. Use an image URL or a relative asset path for a larger image."); await memory.WriteAsync(buffer.AsMemory(0, count)); }
            var bytes = memory.ToArray(); using var codec = SkiaSharp.SKCodec.Create(new MemoryStream(bytes)) ?? throw new InvalidDataException("Choose a valid image.");
            if ((long)codec.Info.Width * codec.Info.Height > 40_000_000) throw new InvalidDataException("The image exceeds 40 million pixels.");
            var mime = codec.EncodedFormat switch { SkiaSharp.SKEncodedImageFormat.Jpeg => "image/jpeg", SkiaSharp.SKEncodedImageFormat.Png => "image/png", SkiaSharp.SKEncodedImageFormat.Webp => "image/webp", SkiaSharp.SKEncodedImageFormat.Gif => "image/gif", SkiaSharp.SKEncodedImageFormat.Bmp => "image/bmp", _ => throw new InvalidDataException("Choose PNG, JPEG, WebP, GIF or BMP.") };
            address.Text = "data:" + mime + ";base64," + Convert.ToBase64String(bytes); description.Text ??= files[0].Name;
        }), Button(L("Insert image", "画像を挿入", "إدراج صورة"), async () =>
        {
            var url = SourceUrl(address.Text, true); var alt = description.Text ?? "";
            if (vm.Kind == "markdown") await InsertSource("![" + alt.Replace("]", "\\]", StringComparison.Ordinal) + "](<" + url.Replace(">", "%3E", StringComparison.Ordinal) + ">)");
            else await InsertSource("<img src=\"" + WebUtility.HtmlEncode(url) + "\" alt=\"" + WebUtility.HtmlEncode(alt) + "\">");
            flyout.Hide();
        })); return button;
    }
    private Button SourceTableMenu()
    {
        var rows = new NumericUpDown { Minimum = 1, Maximum = 100, Value = 3, Width = 90, FormatString = "0" };
        var columns = new NumericUpDown { Minimum = 1, Maximum = 30, Value = 3, Width = 90, FormatString = "0" };
        var button = new Button { Content = L("Table", "表", "جدول") }; var flyout = new Flyout(); button.Flyout = flyout;
        flyout.Content = NativeUi.Stack(NativeUi.Row(new TextBlock { Text = L("Rows", "行", "الصفوف") }, rows, new TextBlock { Text = L("Columns", "列", "الأعمدة") }, columns),
            Button(L("Insert table", "表を挿入", "إدراج جدول"), async () =>
            {
                var r = (int)(rows.Value ?? 3); var c = (int)(columns.Value ?? 3);
                if (tabs.SelectedIndex == 3 && markdownComposer?.ActiveRichEditor is { } editor) editor.InsertTable(r, c);
                else if (vm.Kind == "markdown")
                {
                    var header = "| " + string.Join(" | ", Enumerable.Range(1, c).Select(index => L("Column ", "列 ", "عمود ") + index)) + " |\n";
                    var separator = "| " + string.Join(" | ", Enumerable.Repeat("---", c)) + " |\n";
                    var row = "| " + string.Join(" | ", Enumerable.Repeat(" ", c)) + " |\n";
                    await InsertSource("\n" + header + separator + string.Concat(Enumerable.Repeat(row, r)));
                }
                else await InsertSource("\n<table><thead><tr>" + string.Concat(Enumerable.Range(1, c).Select(index => "<th>" + index + "</th>")) + "</tr></thead><tbody>" + string.Concat(Enumerable.Repeat("<tr>" + string.Concat(Enumerable.Repeat("<td></td>", c)) + "</tr>", r)) + "</tbody></table>\n");
                flyout.Hide();
            })); return button;
    }
    private static string SourceUrl(string? input, bool image)
    {
        var value = input?.Trim() ?? "";
        if (value.Length == 0 || value.Contains('\r') || value.Contains('\n') || value.Contains('\0')) throw new ArgumentException("Enter a valid address.");
        if (Uri.TryCreate(value, UriKind.Absolute, out var uri) && uri.Scheme is not ("http" or "https" or "mailto") && !(image && value.StartsWith("data:image/", StringComparison.Ordinal)))
            throw new ArgumentException("Use HTTP, HTTPS, a relative asset path, or an inline image.");
        return value;
    }
    private Button SourceOutlineMenu()
    {
        var button = new Button { Content = L("Outline", "アウトライン", "المخطط التفصيلي") }; var flyout = new Flyout(); button.Flyout = flyout;
        flyout.Opening += (_, _) =>
        {
            var outline = new StackPanel { Spacing = 2, MaxWidth = 340 };
            foreach (var block in MarkdownBlockMap.Parse(vm.Content).Where(item => item.Kind == "HeadingBlock"))
                outline.Children.Add(Button(block.Source.TrimStart('#', ' ').Trim(), () =>
                {
                    if (tabs.SelectedIndex == 3 && markdownComposer is not null) markdownComposer.Reveal(block.Start);
                    else { var source = SourceBox(); source.SelectionStart = block.Start; source.SelectionEnd = block.End; source.Focus(); }
                    flyout.Hide(); return Task.CompletedTask;
                }));
            if (outline.Children.Count == 0) outline.Children.Add(new TextBlock { Text = L("No headings", "見出しはありません", "لا توجد عناوين") });
            flyout.Content = new ScrollViewer { Content = outline, MaxHeight = 420 };
        }; return button;
    }
}
