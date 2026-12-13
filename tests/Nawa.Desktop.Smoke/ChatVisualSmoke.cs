using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using HtmlAgilityPack;
using Nawa.Desktop.Controls;
using Nawa.Presentation.ViewModels;

namespace Nawa.Desktop.Smoke;

internal static class ChatVisualSmoke
{
    public static async Task CheckAsync(ShellViewModel shell, Window window, string output, Action<bool, string> check, Func<Task> flush)
    {
        const string unsafeHtml = "<html><head><base href='file:///'><script>window.__unsafe=1</script></head><body onload='alert(1)'><iframe src='https://example.invalid'></iframe><img src='file:///private/secret.png' onerror='alert(2)'><a href='https://example.invalid'>Static label</a><input value='draft'><div title='&quot; onmouseover=&quot;alert(3)'>Card</div></body></html>";
        var prepared = ChatHtmlPreviewPolicy.Prepare(unsafeHtml, "body{color:teal}", language: "ar");
        var parsed = new HtmlDocument(); parsed.LoadHtml(prepared);
        check(parsed.DocumentNode.SelectNodes("//script|//iframe|//base|//link|//*[@onload or @onerror or @onmouseover or @href or @action]") is null, "Static chat HTML removes executable tags, URL navigation and event attributes");
        check(parsed.DocumentNode.SelectSingleNode("//img").Attributes["src"] is null && parsed.DocumentNode.SelectSingleNode("//input").Attributes["disabled"] is not null, "Static chat HTML cannot read local assets or submit interactive controls");
        var policy = parsed.DocumentNode.SelectSingleNode("//meta[@http-equiv='Content-Security-Policy']").GetAttributeValue("content", "");
        check(policy.Contains("script-src 'none'", StringComparison.Ordinal) && policy.Contains("connect-src 'none'", StringComparison.Ordinal) && policy.Contains("img-src data:", StringComparison.Ordinal), "Static chat preview has no script or network capability");
        check(parsed.DocumentNode.SelectSingleNode("//html").GetAttributeValue("dir", "") == "rtl", "Static reply preview follows Arabic reading direction");
        var rejectedDeepMarkup = false;
        try { ChatHtmlPreviewPolicy.Prepare(string.Concat(Enumerable.Repeat("<div>", 80)) + "deep" + string.Concat(Enumerable.Repeat("</div>", 80))); }
        catch (InvalidDataException) { rejectedDeepMarkup = true; }
        check(rejectedDeepMarkup, "Excessive model HTML nesting is rejected as a recoverable preview error");
        const string html = "<section class='result'><h2>Quarterly result 日本語 العربية</h2><p>Revenue grew by <strong>12%</strong>.</p><table><tr><th>Quarter</th><th>Revenue</th></tr><tr><td>Q4</td><td>1200</td></tr></table></section>";
        const string css = ".result{padding:16px;border:2px solid teal;border-radius:12px}th,td{padding:8px;text-align:start}";
        var response = "A static result card:\n\n```html\n" + html + "\n```\n\n```css\n" + css + "\n```\n\nReview the source before saving.";
        var parts = ChatResponseParts.Parse(response);
        check(parts.Count == 3 && parts[1].Kind == "html" && parts[1].Content.Trim() == html && parts[1].Css.Trim() == css, "Adjacent HTML and CSS fences form one preview between Markdown sections");
        check(ChatResponseParts.Parse("```html\n<h1>Still streaming").All(part => part.Kind == "markdown"), "An incomplete streamed HTML fence remains readable source");
        await shell.NavigateAsync("agent"); var chat = shell.Chat;
        chat.Messages.Add(new("static-visual-fixture", "assistant", response)); await flush(); await flush();
        var preview = window.GetVisualDescendants().OfType<Control>().Single(control => control.Name == "NawaChatHtmlPreview");
        preview.BringIntoView(); await flush();
        check(preview.IsEffectivelyVisible, "The shared native transcript hosts its HTML response preview");
        var open = window.GetVisualDescendants().OfType<Button>().Single(button => button.Name == "NawaOpenResponseInEditor"); open.BringIntoView(); await flush();
        using (var frame = window.CaptureRenderedFrame()) frame?.Save(Path.Combine(output, "16-static-chat-preview.png"), Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
        var point = open.TranslatePoint(new Point(Math.Min(80, open.Bounds.Width / 2), open.Bounds.Height / 2), window) ?? throw new InvalidOperationException("Detached response action");
        window.MouseMove(point); window.MouseDown(point, MouseButton.Left); window.MouseUp(point, MouseButton.Left);
        for (var attempt = 0; attempt < 80 && shell.SelectedDocument?.Content.Contains("Quarterly result", StringComparison.Ordinal) != true; attempt++) await flush();
        check(shell.SelectedDocument is { Kind: "html", IsDirty: true, Path.Length: 0 } document && document.Content.Contains(html, StringComparison.Ordinal) && document.Content.Contains(css, StringComparison.Ordinal), "Open in editor creates an actual unsaved HTML document with response source and CSS");
        var descriptor = await shell.Api.InvokeAsync("documents.read", new() { ["id"] = shell.SelectedDocument!.Id });
        check(descriptor?["requiresSaveAs"]?.GetValue<bool>() == true, "Response drafts require a user-chosen Save As destination");
        shell.SelectChat(chat); await flush();
    }
}
