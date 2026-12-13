using System.Text.Json.Nodes;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using Nawa.Core;
using Nawa.Core.Contracts;
using Nawa.Desktop.Hosting;
using Nawa.Desktop.Views;
using Nawa.Documents;
using Nawa.Presentation.ViewModels;

namespace Nawa.Desktop.Smoke;

public static class SourceExperienceSmoke
{
    public static async Task RunAsync(string output, Action<bool, string> check, Func<Task> flush, bool pdfOnly = false)
    {
        var directory = Path.Combine(Path.GetTempPath(), "nawa-source-experience-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory); MainWindow? window = null;
        try
        {
            var native = new SmokeInteraction();
            var environment = new NawaEnvironment(Path.Combine(directory, "profile"), AppContext.BaseDirectory, Path.Combine(AppContext.BaseDirectory, "Content"));
            await using var runtime = await NawaApplication.CreateAsync(environment, native, new MemorySecrets(), context => new DocumentModule(context.NativeHost, context.Events, context.Workspace.RecordRecentAsync));
            await using var shell = new ShellViewModel(runtime, native, new AvaloniaDispatcher()); await shell.InitializeAsync();
            window = new MainWindow(shell) { Width = 1500, Height = 950 }; window.Show(); shell.HideChatSidebar.Execute(null); await flush();
            if (pdfOnly)
            {
                var descriptor = (await runtime.InvokeAsync("documents.new", new() { ["kind"] = "pdf", ["path"] = Path.Combine(directory, "Review.pdf"), ["title"] = "Review", ["content"] = PdfObjectInteractionSmoke.EditableFixtureContent }))!.AsObject();
                var pdf = await shell.OpenDocumentAsync(descriptor["path"]!.GetValue<string>()); await flush();
                await PdfObjectInteractionSmoke.CheckAsync(pdf, window, output, check, flush);
            }
            else
            {
                var markdown = await shell.CreateDocumentAsync("markdown", Path.Combine(directory, "Review.md")) ?? throw new InvalidOperationException("No Markdown session.");
                markdown.Content = "# Native review\n\n**Bold**, 日本語 and العربية.\n\n| Feature | Status |\n| --- | --- |\n| C# UI | Ready |\n\n```csharp\nConsole.WriteLine(\"Nawa\");\n```\n\n```mermaid\nflowchart LR\n A[Native C#] --> B[Nawa]\n```\n\n$$\nx^2 + y^2 = z^2\n$$\n\nDone.\n";
                await markdown.SaveAsync(); await flush();
                await SourceEditorSmoke.CheckAsync(markdown, window, output, check, flush);
                await CheckHtmlAsync(shell, window, directory, output, check, flush);
            }
            check(!shell.HasError, "Source/PDF editing completes without a shell error");
        }
        finally { window?.Close(); try { Directory.Delete(directory, true); } catch (IOException) { } }
    }

    public static async Task CheckHtmlAsync(ShellViewModel shell, Window window, string directory, string output, Action<bool, string> check, Func<Task> flush)
    {
        var html = await shell.CreateDocumentAsync("html", Path.Combine(directory, "Element.html")) ?? throw new InvalidOperationException("No HTML session.");
        const string original = "<!doctype html>\n<html><head><style>.note { color: navy; }</style><script>window.keep = 'unchanged';</script></head><body><h1>Native HTML</h1><p id='target' class='note'>Edit this text</p><p>Unchanged sibling</p></body></html>";
        html.Content = original; await html.SaveAsync(); await flush();
        var view = window.GetVisualDescendants().OfType<SourceDocumentView>().Single();
        var ribbon = view.GetVisualDescendants().OfType<TabControl>().Single(control => control.Name == "NawaHtmlRibbon");
        ribbon.SelectedIndex = 1; await flush();
        var select = view.GetVisualDescendants().OfType<Button>().Single(button => AutomationProperties.GetName(button) == "Select element");
        select.BringIntoView(); await flush(); Click(select); await flush();
        var list = view.GetVisualDescendants().OfType<ListBox>().Single(control => control.Name == "NawaHtmlElements");
        check(list.IsEffectivelyVisible, "HTML Select element opens the native source-preserving inspector beside preview");
        list.SelectedItem = list.Items.OfType<HtmlSourceElement>().Single(element => element.Source.StartsWith("<p id='target'", StringComparison.Ordinal)); await flush();
        var markup = view.GetVisualDescendants().OfType<TextBox>().Single(control => control.Name == "NawaHtmlElementMarkup");
        markup.Focus(); markup.SelectAll(); window.KeyTextInput("Revised <strong>日本語</strong>"); await flush();
        Click(view.GetVisualDescendants().OfType<Button>().Single(button => button.Content?.ToString() == "Apply content")); await flush();
        var expected = original.Replace("Edit this text", "Revised <strong>日本語</strong>", StringComparison.Ordinal);
        check(html.Content == expected, "Editing an HTML element preserves exact surrounding CSS, scripts, attributes and siblings");
        check(view.CaptureSelection()?["text"]?.GetValue<string>() == "<p id='target' class='note'>Revised <strong>日本語</strong></p>", "HTML chat captures the actual edited element rather than the whole page");
        await html.Undo.ExecuteAsync(); await flush(); check(html.Content == original, "HTML element edits use native Undo without discarding the document draft");
        await html.Redo.ExecuteAsync(); await flush(); check(html.Content == expected, "HTML element Redo restores the exact edit");
        var style = view.GetVisualDescendants().OfType<TextBox>().Single(control => control.Name == "NawaHtmlElementStyle");
        style.Focus(); style.SelectAll(); window.KeyTextInput("font-size: 20px; color: #124abc;"); await flush();
        Click(view.GetVisualDescendants().OfType<Button>().Single(button => button.Content?.ToString() == "Apply style")); await flush();
        check(html.Content.Contains("font-size: 20px", StringComparison.Ordinal) && html.Content.Contains("<script>window.keep = 'unchanged';</script>", StringComparison.Ordinal), "Element CSS applies while retaining the document script source");
        check(await html.SaveAsync() && await File.ReadAllTextAsync(html.Path) == html.Content, "HTML element and CSS edits save exact current source");
        using var frame = window.CaptureRenderedFrame(); frame?.Save(Path.Combine(output, "html-native-inspector.png"), Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
    }

    private static void Click(Control control)
    {
        if (!control.IsEffectivelyVisible || !control.IsEffectivelyEnabled || control.Bounds.Width <= 0) throw new InvalidOperationException("Unavailable native source control: " + control.Name);
        var top = TopLevel.GetTopLevel(control) ?? throw new InvalidOperationException("Detached native source control.");
        var point = control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), top) ?? throw new InvalidOperationException("Unarranged native source control.");
        top.MouseMove(point); top.MouseDown(point, MouseButton.Left); top.MouseUp(point, MouseButton.Left);
    }
}
