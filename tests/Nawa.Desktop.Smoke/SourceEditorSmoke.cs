using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Avalonia.Headless;
using AvaloniaRichEditor.Controls;
using HtmlAgilityPack;
using Nawa.Desktop.Controls;
using Nawa.Desktop.Views;
using Nawa.Presentation.ViewModels;
using SkiaSharp;

namespace Nawa.Desktop.Smoke;

/// <summary>Real native rendering and loss-prevention checks; no browser or model endpoint is contacted.</summary>
public static class SourceEditorSmoke
{
    public static async Task CheckAsync(DocumentTabViewModel vm, Window window, string output, Action<bool, string> check, Func<Task> flush)
    {
        CheckPolicies(check);
        var view = window.GetVisualDescendants().OfType<SourceDocumentView>().First();
        var tabs = view.GetVisualDescendants().OfType<TabControl>().First(control => control.Name == "NawaSourceModes");
        var original = vm.Content;
        try
        {
            var ribbon = view.GetVisualDescendants().OfType<TabControl>().Single(control => control.Name == "NawaMarkdownRibbon");
            check(ribbon.Items.OfType<TabItem>().Select(item => item.Header?.ToString()).SequenceEqual(new[] { "Home", "Insert", "View" }), "Markdown has native grouped Home, Insert and View ribbon tabs");
            tabs.SelectedIndex = 0; ribbon.SelectedIndex = 0; await flush();
            var source = view.GetVisualDescendants().OfType<TextBox>().First(control => control.Name == "NawaSourceEditor");
            var target = original.IndexOf("Native review", StringComparison.Ordinal); source.SelectionStart = target; source.SelectionEnd = target + "Native review".Length;
            await ClickRibbon("Bold");
            check(vm.Content == original.Insert(target + "Native review".Length, "**").Insert(target, "**"), "The native Markdown ribbon wraps the real source selection without replacing surrounding content");
            await ClickRibbon("Undo source"); check(vm.Content == original, "Source ribbon insertions use the native TextBox undo history");
            await ClickRibbon("Redo source"); check(vm.Content.Contains("**Native review**", StringComparison.Ordinal), "Source ribbon edits can be redone");
            await ClickRibbon("Undo source");
            tabs.SelectedIndex = 3; await flush();
            check(vm.Content == original && !vm.HasStagedDrafts, "Switching to Formatted preserves all Markdown source exactly");
            check(view.GetVisualDescendants().Any(control => control is Control { Name: "NawaMarkdownComposer", IsVisible: true }), "Math, Mermaid and code coexist with the live formatted Markdown block editor");
            tabs.SelectedIndex = 1; await flush();
            var visualPdf = await view.GetPdfAsync();
            await File.WriteAllBytesAsync(Path.Combine(output, "source-markdown-visual.pdf"), visualPdf);
            using (var pdf = UglyToad.PdfPig.PdfDocument.Open(visualPdf))
            {
                var text = string.Concat(pdf.GetPages().Select(page => page.Text)).Normalize(System.Text.NormalizationForm.FormKC);
                check(pdf.NumberOfPages >= 1 && text.Contains("Native review", StringComparison.Ordinal) && text.Contains("Console.WriteLine", StringComparison.Ordinal), "Markdown PDF preserves real selectable heading, prose and highlighted code glyphs");
                check(text.Contains("日本語", StringComparison.Ordinal), "Native Markdown PDF retains selectable Japanese glyphs");
                check(pdf.GetPages().All(page => page.GetImages().All(image => image.BoundingBox.Width < page.Width * .8 || image.BoundingBox.Height < page.Height * .8)), "Markdown PDF draws vector text and paths without full-page screenshot images");
            }
            var png = await Nawa.Documents.PdfRendering.RenderPageAsync(visualPdf, 1, 1400);
            using (var image = SKBitmap.Decode(png))
            {
                var ink = 0;
                for (var y = 0; y < image.Height; y += 3) for (var x = 0; x < image.Width; x += 3)
                { var pixel = image.GetPixel(x, y); if (pixel.Alpha > 200 && (pixel.Red < 225 || pixel.Green < 225 || pixel.Blue < 225)) ink++; }
                check(ink > 500, "Independent PDFium raster confirms nonblank Markdown visual export");
            }
            var longSource = original + "\n\n[Open Nawa](https://example.test/nawa-guide)\n\n" + string.Join("\n\n", Enumerable.Range(1, 70).Select(index => $"Paragraph {index}: native page continuation, 日本語 and العربية. This paragraph remains in the final rendered document."));
            var longPdf = await NativeMarkdownPdfExporter.ExportAsync(longSource, new Uri(vm.Path), false, window);
            using (var pdf = UglyToad.PdfPig.PdfDocument.Open(longPdf))
                check(pdf.NumberOfPages > 1 && pdf.GetPages().All(page => page.Letters.Count > 0) && pdf.GetPage(pdf.NumberOfPages).Text.Contains("70", StringComparison.Ordinal), "Native vector Markdown exporter paginates selectable text through the final paragraph");
            using (var input = new MemoryStream(longPdf))
            using (var links = PdfSharp.Pdf.IO.PdfReader.Open(input, PdfSharp.Pdf.IO.PdfDocumentOpenMode.Import))
                check(links.Pages.Cast<PdfSharp.Pdf.PdfPage>().Any(page => page.Annotations.Cast<PdfSharp.Pdf.Annotations.PdfAnnotation>().Any(annotation => annotation.Elements.GetDictionary("/A")?.Elements.GetString("/URI") == "https://example.test/nawa-guide")), "Markdown links become clickable PDF URI annotations at their actual text bounds");

            var pending = view.GetPdfAsync(); vm.Content = original + "\nChanged during rendering.";
            var fenced = false;
            try { _ = await pending; } catch (InvalidOperationException error) when (error.Message.Contains("changed", StringComparison.OrdinalIgnoreCase)) { fenced = true; }
            check(fenced, "Changing the source during native PDF rendering rejects the stale export");
            vm.Content = original;
            tabs.SelectedIndex = 3; await flush();
            var block = view.GetVisualDescendants().OfType<Border>().First(control => control.Name == "NawaMarkdownBlock" && control.Child is MarkdownPresenter markdown && markdown.Text?.StartsWith("# Native review", StringComparison.Ordinal) == true);
            block.Focus(); window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null); window.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null); await flush();
            var rich = view.GetVisualDescendants().OfType<RichEditor>().Single(control => control.Name == "NawaMarkdownBlockRich");
            rich.FocusDocumentEnd(); rich.FocusEditor(); window.KeyTextInput(" edited inline"); await flush();
            check(!vm.HasStagedDrafts && vm.HasLocalDraft && vm.Content.Contains("edited inline", StringComparison.Ordinal), "Markdown edits directly in the native formatted block and participates in Save without a separate Apply mode");
            check(vm.Content.Contains("```csharp\nConsole.WriteLine(\"Nawa\");\n```", StringComparison.Ordinal) && vm.Content.Contains("```mermaid\nflowchart LR\n A[Native C#] --> B[Nawa]\n```", StringComparison.Ordinal) && vm.Content.Contains("$$\nx^2 + y^2 = z^2\n$$", StringComparison.Ordinal), "Editing one rich heading preserves the exact neighboring code, diagram and equation source");
            var changed = vm.Content; await vm.Undo.ExecuteAsync(); await flush(); check(vm.Content == original, "Native Markdown block undo restores the exact original source");
            await vm.Redo.ExecuteAsync(); await flush(); check(vm.Content == changed, "Native Markdown block redo restores the edit without regenerating opaque blocks");
            check(await vm.SaveAsync(), "Formatted Markdown saves through the normal document lifecycle");
            check(await File.ReadAllTextAsync(vm.Path) == changed, "The saved Markdown source includes the actual native block edit");
            tabs.SelectedIndex = 0; await flush(); source = view.GetVisualDescendants().OfType<TextBox>().First(control => control.Name == "NawaSourceEditor");
            source.SelectionStart = 2; source.SelectionEnd = 15;
            var captured = view.CaptureSelection(); check(captured?["text"]?.GetValue<string>() == vm.Content[2..15], "Markdown selection chat captures the real source range");
            tabs.SelectedIndex = 3; await flush();
            var code = view.GetVisualDescendants().OfType<Border>().First(control => control.Name == "NawaMarkdownBlock" && control.Child is MarkdownPresenter markdown && markdown.Text?.StartsWith("```csharp", StringComparison.Ordinal) == true);
            code.Focus(); window.KeyPress(Key.F2, RawInputModifiers.None, PhysicalKey.F2, null); window.KeyRelease(Key.F2, RawInputModifiers.None, PhysicalKey.F2, null); await flush();
            var raw = view.GetVisualDescendants().OfType<TextBox>().Single(control => control.Name == "NawaMarkdownBlockSource");
            check(raw.Text?.Contains("Console.WriteLine", StringComparison.Ordinal) == true, "F2 opens a native source editor for the selected complex Markdown block");
            await CheckMarkdownLinksAsync(vm, view, tabs, ribbon, window, output, check, flush);

            async Task ClickRibbon(string label)
            {
                PointerClick(await RevealRibbonButtonAsync(ribbon, label, flush)); await flush();
                HideRibbonFlyouts(ribbon); await flush();
            }
        }
        finally
        {
            vm.ClearEditorDraft("source.formatted"); vm.Content = original; tabs.SelectedIndex = 1; await flush();
        }
    }

    private static async Task CheckMarkdownLinksAsync(DocumentTabViewModel vm, SourceDocumentView view, TabControl tabs, TabControl ribbon,
        Window window, string output, Action<bool, string> check, Func<Task> flush)
    {
        var directory = Path.GetDirectoryName(vm.Path)!;
        var outgoingPath = Path.Combine(directory, "linked-target.md");
        var incomingPath = Path.Combine(directory, "incoming-reference.md");
        await File.WriteAllTextAsync(outgoingPath, "# Linked target\n\nA linked document.");
        await File.WriteAllTextAsync(incomingPath, "# Incoming reference\n\n[Review](" + Path.GetFileName(vm.Path) + ")");
        vm.Content = "# Unsaved link graph\n\n[Target](linked-target.md)\n\n[Unresolved](missing-target.md)\n";
        check(!File.ReadAllText(vm.Path).Contains("linked-target", StringComparison.Ordinal), "Markdown graph fixture exists only in the unsaved editor source");
        ribbon.SelectedIndex = 2; await flush();
        PointerClick(await RevealRibbonButtonAsync(ribbon, "Graph", flush)); await flush(); HideRibbonFlyouts(ribbon); await flush();
        var links = view.GetVisualDescendants().OfType<Control>().Single(control => control.Name == "NawaMarkdownLinks");
        var modes = links.GetVisualDescendants().OfType<TabControl>().Single(control => control.Name == "NawaMarkdownLinkModes");
        for (var attempt = 0; attempt < 100 && !links.GetVisualDescendants().OfType<MarkdownPresenter>().Any(item => item.Text?.Contains("Linked target", StringComparison.Ordinal) == true); attempt++) await flush();
        check(tabs.SelectedIndex == 4 && modes.SelectedIndex == 0 && modes.Items.Count == 4, "The native View ribbon opens the Markdown Links tab with Graph, Backlinks, Outgoing and Unresolved modes");
        check(links.GetVisualDescendants().OfType<MarkdownPresenter>().Any(item => item.Text?.Contains("Unsaved link graph", StringComparison.Ordinal) == true && item.Text.Contains(" --> ", StringComparison.Ordinal)), "Markdown graph includes the unsaved title and real resolved links");
        bool GraphRendered() => links.GetVisualDescendants().OfType<Border>().Any(border => border.Classes.Contains("markdown-mermaid") && border.GetVisualDescendants().OfType<Image>().Any(image => image.Source is not null));
        for (var attempt = 0; attempt < 100 && !GraphRendered(); attempt++) await flush();
        check(GraphRendered(), "The Markdown workspace graph renders its real Mermaid diagram in the native view");
        await flush();
        using (var frame = window.CaptureRenderedFrame()) frame?.Save(Path.Combine(output, "17-markdown-link-graph.png"), Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
        modes.SelectedIndex = 2; await flush();
        check(links.GetVisualDescendants().OfType<Button>().Any(button => button.Content?.ToString() == "linked-target.md"), "Outgoing links use the current unsaved Markdown source");
        modes.SelectedIndex = 3; await flush();
        check(links.GetVisualDescendants().OfType<TextBlock>().Any(label => label.Text == "missing-target.md"), "Unresolved local Markdown targets remain visible");
        PointerClick(await RevealRibbonButtonAsync(ribbon, "Backlinks", flush)); await flush(); HideRibbonFlyouts(ribbon); await flush();
        check(modes.SelectedIndex == 1, "The native Backlinks ribbon button selects incoming links");
        var incoming = links.GetVisualDescendants().OfType<Button>().Single(button => button.Content?.ToString() == "incoming-reference.md");
        incoming.BringIntoView(); await flush(); PointerClick(incoming);
        for (var attempt = 0; attempt < 100 && !window.GetVisualDescendants().OfType<MarkdownPresenter>().Any(markdown => markdown.Text?.Contains("# Incoming reference", StringComparison.Ordinal) == true); attempt++) await flush();
        check(window.GetVisualDescendants().OfType<MarkdownPresenter>().Any(markdown => markdown.Text?.Contains("# Incoming reference", StringComparison.Ordinal) == true), "A backlink opens its real referenced Markdown document");
        await vm.OpenRelatedDocumentAsync(vm.Path); await flush();

    }

    private static async Task<Button> RevealRibbonButtonAsync(TabControl ribbon, string label, Func<Task> flush)
    {
        HideRibbonFlyouts(ribbon); await flush();
        Button Find() => AllRibbonControls(ribbon).OfType<Button>().Single(button => AutomationProperties.GetName(button) == label || button.Content?.ToString() == label);
        var button = Find();
        if (!button.IsEffectivelyVisible || button.Bounds.Width <= 0)
        {
            var group = button.GetVisualAncestors().OfType<Panel>().FirstOrDefault(panel => panel.Children.OfType<Button>().Any(item => item.Classes.Contains("ribbon-group-menu") && item.IsEffectivelyVisible));
            var compact = group?.Children.OfType<Button>().Single(item => item.Classes.Contains("ribbon-group-menu")) ?? throw new InvalidOperationException("No reachable source ribbon group for " + label);
            PointerClick(compact); await flush(); button = Find();
        }
        button.BringIntoView(); await flush(); return button;
    }

    private static IEnumerable<Control> AllRibbonControls(Control root)
    {
        var pending = new Queue<Control>(); pending.Enqueue(root); var seen = new HashSet<Control>();
        while (pending.TryDequeue(out var current))
            foreach (var control in current.GetVisualDescendants().OfType<Control>().Prepend(current))
            {
                if (!seen.Add(control)) continue; yield return control;
                if (control is Button { Flyout: Flyout { Content: Control popup } }) pending.Enqueue(popup);
            }
    }

    private static void HideRibbonFlyouts(Control root)
    { foreach (var button in AllRibbonControls(root).OfType<Button>().ToArray()) button.Flyout?.Hide(); }

    private static void PointerClick(Control control)
    {
        if (!control.IsEffectivelyVisible || !control.IsEffectivelyEnabled || control.Bounds.Width <= 0 || control.Bounds.Height <= 0) throw new InvalidOperationException("Unavailable Markdown control: " + control.Name);
        var top = TopLevel.GetTopLevel(control) ?? throw new InvalidOperationException("Detached Markdown control: " + control.Name);
        var point = control.TranslatePoint(new Point(Math.Min(70, control.Bounds.Width / 2), control.Bounds.Height / 2), top) ?? throw new InvalidOperationException("Unarranged Markdown control: " + control.Name);
        top.MouseMove(point); top.MouseDown(point, MouseButton.Left); top.MouseUp(point, MouseButton.Left);
    }

    private static void Click(SourceDocumentView view, string name)
    {
        var button = view.GetVisualDescendants().OfType<Button>().First(control => control.Name == name);
        if (!button.IsEnabled || !button.IsVisible) throw new InvalidOperationException("Source editor action is unavailable: " + name);
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    }
    private static void CheckPolicies(Action<bool, string> check)
    {
        var directory = Path.Combine(Path.GetTempPath(), "nawa-source-smoke-" + Guid.NewGuid().ToString("N"));
        var root = Path.Combine(directory, "document"); Directory.CreateDirectory(Path.Combine(root, "assets"));
        try
        {
            var inside = Path.Combine(root, "inside.png"); var outside = Path.Combine(directory, "secret.png");
            var image = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+jMloAAAAASUVORK5CYII=");
            File.WriteAllBytes(inside, image); File.WriteAllBytes(outside, "PRIVATE OUTSIDE ASSET"u8.ToArray());
            File.WriteAllBytes(Path.Combine(root, "assets", "tile.png"), image);
            File.WriteAllText(Path.Combine(root, "assets", "site.css"), ".tile { background-image: url('tile.png'); } .outside {background:url('../../secret.png')} @import '../recursive.css';");
            check(HtmlPreviewPolicy.ResolveLocalFile(root, "inside.png") == inside, "HTML preview resolves a same-folder asset");
            check(HtmlPreviewPolicy.ResolveLocalFile(root, "../secret.png") is null && HtmlPreviewPolicy.ResolveLocalFile(root, "%2e%2e/secret.png") is null && HtmlPreviewPolicy.ResolveLocalFile(root, new Uri(outside).AbsoluteUri) is null, "HTML local assets reject direct, encoded and file-URI traversal");
            check(HtmlPreviewPolicy.ResolveLocalFile(root, "https://example.invalid/image.png") is null && HtmlPreviewPolicy.ResolveLocalFile(root, "\\\\server\\share\\file.png") is null, "HTML local asset resolver rejects web and UNC addresses");
            if (!OperatingSystem.IsWindows())
            {
                Directory.CreateSymbolicLink(Path.Combine(root, "escape"), directory);
                File.CreateSymbolicLink(Path.Combine(root, "linked.png"), outside);
                check(HtmlPreviewPolicy.ResolveLocalFile(root, "escape/secret.png") is null && HtmlPreviewPolicy.ResolveLocalFile(root, "linked.png") is null, "HTML local assets reject directory and file symlink escapes");
            }
            var source = "<html><head><base href='file:///outside/'><meta http-equiv='refresh' content='0;url=https://example.invalid'><meta http-equiv='Content-Security-Policy' content='default-src *'><link rel='stylesheet' href='assets/site.css'></head><body><img id='inside' src='inside.png' srcset='../secret.png 2x'><img id='outside' src='../secret.png'><iframe src='file:///outside/secret.html'></iframe><script>window.test=true;</script></body></html>";
            var prepared = HtmlPreviewPolicy.Prepare(source, root, false, false, "preview-token");
            var html = new HtmlDocument(); html.LoadHtml(prepared);
            var policy = html.DocumentNode.SelectSingleNode("//meta[@http-equiv='Content-Security-Policy']")!.GetAttributeValue("content", "");
            check(policy.Contains("script-src 'none'", StringComparison.Ordinal) && policy.Contains("connect-src 'none'", StringComparison.Ordinal) && policy.Contains("base-uri 'none'", StringComparison.Ordinal), "HTML preview enforces scripts/network/base restrictions in its first CSP");
            check(html.DocumentNode.SelectNodes("//base|//iframe|//meta[@http-equiv='refresh']") is null && html.DocumentNode.SelectNodes("//meta[@http-equiv='Content-Security-Policy']")!.Count == 1, "Document-supplied base, refresh, frames and replacement CSP cannot bypass preview policy");
            check(html.DocumentNode.SelectSingleNode("//img[@id='inside']")!.GetAttributeValue("src", "").StartsWith("data:image/png;base64,", StringComparison.Ordinal) && html.DocumentNode.SelectSingleNode("//img[@id='outside']")!.Attributes["src"] is null, "HTML preview embeds only the authorized image bytes");
            check(html.DocumentNode.SelectNodes("//*[@srcset]") is null && html.DocumentNode.SelectSingleNode("//html")!.GetAttributeValue("data-nawa-preview-id", "") == "preview-token", "HTML snapshot tags support fresh export and srcset cannot bypass asset checks");
            var cssData = html.DocumentNode.SelectSingleNode("//link")!.GetAttributeValue("href", "");
            var css = System.Text.Encoding.UTF8.GetString(Convert.FromBase64String(cssData[(cssData.IndexOf(',') + 1)..]));
            check(css.Contains("data:image/png;base64,", StringComparison.Ordinal) && !css.Contains("secret.png", StringComparison.Ordinal) && !css.Contains("@import", StringComparison.Ordinal), "Local stylesheet assets resolve from their own folder while remaining confined");
            check(!prepared.Contains(Convert.ToBase64String(File.ReadAllBytes(outside)), StringComparison.Ordinal), "Private bytes outside the source folder never enter the prepared page");
            var draftSource = "<img src='" + new Uri(inside).AbsoluteUri + "'><link rel='stylesheet' href='assets/site.css'><style>body{background:url('" + new Uri(inside).AbsoluteUri + "')}</style><p style=\"background:url('inside.png')\">Unsaved</p>";
            var draft = new HtmlDocument(); draft.LoadHtml(HtmlPreviewPolicy.Prepare(draftSource, null, false, false));
            check(draft.DocumentNode.SelectSingleNode("//img")!.Attributes["src"] is null && draft.DocumentNode.SelectSingleNode("//link")!.Attributes["href"] is null && !draft.DocumentNode.OuterHtml.Contains("data:image", StringComparison.Ordinal) && !draft.DocumentNode.OuterHtml.Contains("inside.png", StringComparison.Ordinal), "Unsaved HTML has no local asset base, including absolute file URLs and CSS images");
            check(HtmlPreviewPolicy.ResolveLocalFile(null, inside) is null && HtmlPreviewPolicy.ResolveLocalFile("", inside) is null, "An empty source path cannot inherit the process working directory as an asset grant");
            foreach (var fragment in new[] { "", "Plain text", "<p>Preview</p>", "<p>One</p><p>Two</p>" })
            {
                var normalized = new HtmlDocument(); normalized.LoadHtml(HtmlPreviewPolicy.Prepare(fragment, root, false, false));
                check(normalized.DocumentNode.SelectNodes("//html") is { Count: 1 } && normalized.DocumentNode.SelectNodes("//body") is { Count: 1 }, "HTML empty/plain/fragment input normalizes without corrupting the DOM: " + (fragment.Length == 0 ? "empty" : fragment));
            }
            var enabled = HtmlPreviewPolicy.Prepare("<p>Preview</p>", root, true, true);
            check(enabled.Contains("connect-src https: http: wss: ws:", StringComparison.Ordinal) && enabled.Contains("script-src 'unsafe-inline'", StringComparison.Ordinal), "Script and network choices remain separate explicit preview options");
            foreach (var advanced in new[] { "```mermaid\nflowchart LR\n A-->B\n```", "$$\nx^2\n$$", "text $x^2$", "---\ntitle: Metadata\n---\nText", "<!-- keep me -->\nText", "[unused]: https://example.invalid\n\nText", "![Image](inside.png)", "<script>test()</script>" })
                check(SourceFormattingPolicy.Restriction("markdown", advanced) is not null, "Advanced Markdown remains source-preserving: " + advanced.Split('\n')[0]);
            check(SourceFormattingPolicy.Restriction("markdown", "# Heading\n\nA **bold** and *italic* paragraph.") is null, "Simple Markdown remains eligible for explicit formatted editing");
            check(SourceFormattingPolicy.Restriction("html", "<body><script>state()</script><p>Text</p></body>") is not null && SourceFormattingPolicy.Restriction("html", "<head><style>p{color:red}</style></head><body><p>Text</p></body>") is not null, "HTML scripts and layout are never reconstructed by the simple formatter");
            const string original = "<!DOCTYPE HTML>\n<html lang='en'><head><meta charset='utf-8'><title>Keep exact envelope</title></head><body>\n<p>Before</p>\n</body></html>";
            var changed = SourceFormattingPolicy.ReplaceSimpleBody(original, "<p>After</p>");
            check(changed == original.Replace("\n<p>Before</p>\n", "<p>After</p>", StringComparison.Ordinal), "Simple HTML formatting preserves the exact original head and document envelope");
            var slices = NativeMarkdownPdfExporter.Paginate(250, 100, [(90, 30), (170, 40)]);
            check(slices.Count == 3 && slices[0] == (0d, 90d) && slices[1] == (90d, 80d) && Math.Abs(slices.Sum(slice => slice.Height) - 250) < .01, "Markdown PDF pagination moves fitting diagrams/lines intact without losing source height");
        }
        finally { Directory.Delete(directory, true); }
    }
}
