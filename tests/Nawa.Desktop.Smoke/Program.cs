using System.Text.Json.Nodes;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Markup.Xaml.Styling;
using Avalonia.Media;
using Avalonia.Themes.Fluent;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Nawa.Core;
using Nawa.Core.Contracts;
using Nawa.Desktop.Controls;
using Nawa.Desktop.Hosting;
using Nawa.Desktop.Views;
using Nawa.Documents;
using Nawa.Presentation.Models;
using Nawa.Presentation.Services;
using Nawa.Presentation.ViewModels;

namespace Nawa.Desktop.Smoke;

public static class Program
{
    private static int checks;
    private static string phase = "setup";
    public static async Task<int> Main(string[] args)
    {
        var output = Path.GetFullPath(args.FirstOrDefault() ?? Path.Combine("TestResults", "native"));
        Directory.CreateDirectory(output);
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(5));
        HeadlessUnitTestSession? session = null;
        try
        {
            SmokeBootstrap.OverlayPopups = !args.Contains("--native-popups", StringComparer.Ordinal);
            session = HeadlessUnitTestSession.StartNew(typeof(SmokeBootstrap));
            await session.Dispatch<bool>(async () =>
            {
                if (args.Contains("--office-ribbon", StringComparer.Ordinal)) { phase = "native Office ribbon"; await OfficeRibbonSmoke.RunAsync(output, Check, Flush); }
                else if (args.Contains("--office-controls", StringComparer.Ordinal)) { phase = "native Office controls"; await OfficeRibbonSmoke.RunAsync(output, Check, Flush, captureMatrix: false); }
                else if (args.Contains("--word-controls", StringComparer.Ordinal)) { phase = "native Word controls"; await OfficeRibbonSmoke.RunAsync(output, Check, Flush, captureMatrix: false, onlyEditor: "word"); }
                else if (args.Contains("--sheets-controls", StringComparer.Ordinal)) { phase = "native Sheets controls"; await OfficeRibbonSmoke.RunAsync(output, Check, Flush, captureMatrix: false, onlyEditor: "sheets"); }
                else if (args.Contains("--slides-controls", StringComparer.Ordinal)) { phase = "native Slides controls"; await OfficeRibbonSmoke.RunAsync(output, Check, Flush, captureMatrix: false, onlyEditor: "slides"); }
                else if (args.Contains("--source-controls", StringComparer.Ordinal)) { phase = "native source controls"; await SourceExperienceSmoke.RunAsync(output, Check, Flush); }
                else if (args.Contains("--pdf-controls", StringComparer.Ordinal)) { phase = "native PDF controls"; await SourceExperienceSmoke.RunAsync(output, Check, Flush, pdfOnly: true); }
                else if (args.Contains("--word-ink", StringComparer.Ordinal)) { phase = "native Word ink"; await WordInkSmoke.RunFocusedAsync(output, Check, Flush); }
                else await RunAsync(output);
                return true;
            }, timeout.Token).ConfigureAwait(false);
            if (checks == 0) throw new InvalidOperationException("No native checks executed.");
            Console.WriteLine($"PASS: {checks} native integration checks. Captures: {output}"); return 0;
        }
        catch (Exception error) { Console.Error.WriteLine($"FAIL during {phase}: {error}"); return 1; }
        finally { if (session is not null) await Task.Run(session.Dispose).ConfigureAwait(false); }
    }

    private static async Task RunAsync(string output)
    {
        var directory = Path.Combine(Path.GetTempPath(), "nawa-native-smoke-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(directory);
        var native = new SmokeInteraction();
        try
        {
            var environment = new NawaEnvironment(Path.Combine(directory, "profile"), AppContext.BaseDirectory, Path.Combine(AppContext.BaseDirectory, "Content"));
            await using var runtime = await NawaApplication.CreateAsync(environment, native, new MemorySecrets(), context => new DocumentModule(context.NativeHost, context.Events, context.Workspace.RecordRecentAsync));
            await using var shell = new ShellViewModel(runtime, native, new AvaloniaDispatcher());
            await shell.InitializeAsync();
            var window = new MainWindow(shell); window.Show(); await Flush();
            var info = await runtime.InvokeAsync("system.info");
            Check(info?["agentRuntime"]?.GetValue<string>().StartsWith("Microsoft.Copilot.SDK ", StringComparison.Ordinal) == true && info?["documentRuntime"]?.GetValue<string>() == "C#", "Official Copilot SDK with native C# document runtime");
            Check(info?["externalRuntimes"] is JsonArray runtimes && runtimes.Any(value => value?.GetValue<string>() == "SDK-pinned Copilot runtime"), "SDK-pinned Copilot runtime is declared");
            Check(window.GetVisualDescendants().OfType<Button>().Any(), "Native shell controls created");
            Capture(window, output, "01-explorer-home-en");

            phase = "all application pages";
            foreach (var page in new[] { "files", "history", "knowledge", "analytics", "media", "guide", "agent" })
            {
                await shell.NavigateAsync(page); await Flush();
                Check(!shell.HasError, $"Open {page} page");
                Check(window.GetVisualDescendants().OfType<Control>().Any(control => control.Bounds.Width > 100), $"Layout {page} page");
            }
            Check(shell.Guide.Topics.Count >= 15, "Packaged guide topics loaded without repository paths");

            phase = "embedded settings panel";
            await shell.OpenSettingsAsync("general"); await Flush();
            var settings = window.GetVisualDescendants().OfType<SettingsView>().Single();
            Check(shell.IsSettingsPage && ReferenceEquals(shell.CurrentPage, shell.Settings) && settings.IsVisible, "Settings occupies the native main content panel");
            Check(!shell.Settings.General.HasUnsavedChanges, "Rendering General with no model does not create a settings draft");
            foreach (var section in shell.Settings.Sections)
            {
                phase = "settings " + section.Key;
                Console.WriteLine("CHECK " + phase);
                await shell.Settings.SelectSectionAsync(section.Key);
                Console.WriteLine("LOADED " + phase + " current=" + shell.Settings.Current.Key + " dirty=" + shell.Settings.HasUnsavedChanges + " error=" + shell.Error);
                await Flush();
                Check(!shell.HasError && shell.Settings.Current == section, $"Native settings section {section.Key}");
                Check(!section.HasUnsavedChanges, $"Initial native {section.Key} controls preserve saved values");
            }
            phase = "native model manager interactions";
            await ModelSettingsSmoke.CheckAsync(shell, window, output, Check, Flush);
            foreach (var language in new[] { "en", "ja", "ar" })
            {
                await runtime.InvokeAsync("settings.update", new() { ["language"] = language });
                await shell.RefreshPreferencesAsync(); await shell.Guide.ReloadLanguageAsync();
                await shell.Settings.SelectSectionAsync("models"); await Flush(); ModelSettingsSmoke.CheckLabels(shell, window, Check);
                await shell.Settings.SelectSectionAsync("general"); await Flush();
                Check(shell.Text.Language == language, $"Apply {language} UI language");
                Check((window.FlowDirection == FlowDirection.RightToLeft) == (language == "ar"), $"Main {language} reading direction");
                Check(settings.FlowDirection == window.FlowDirection, $"Settings {language} reading direction");
                Check(settings.GetVisualDescendants().OfType<TextBlock>().Any(label => label.Text == shell.Text["settings"]), $"Settings {language} heading translation updates in place");
                Check(settings.GetVisualDescendants().OfType<TextBlock>().Any(label => label.Text == shell.Text["defaultSaveFolder"]), $"Settings {language} field labels update in place");
                Check(shell.Guide.Markdown.Length > 100 && shell.Guide.Title.Length > 0, $"Load {language} guide content");
                Capture(window, output, "02-settings-" + language);
            }
            await shell.CloseSettings.ExecuteAsync();
            await runtime.InvokeAsync("settings.update", new() { ["language"] = "en" }); await shell.RefreshPreferencesAsync(); await Flush();

            phase = "Explorer layout and native interactions";
            await ExplorerShellSmoke.CheckAsync(runtime, shell, window, directory, output, Check, Flush);

            phase = "static chat visuals";
            await ChatVisualSmoke.CheckAsync(shell, window, output, Check, Flush);

            phase = "native Markdown and source editing";
            var markdown = await shell.CreateDocumentAsync("markdown", Path.Combine(directory, "review.md")) ?? throw new Exception("No Markdown session");
            await Flush();
            var sourceView = window.GetVisualDescendants().OfType<SourceDocumentView>().Single();
            sourceView.GetVisualDescendants().OfType<TabControl>().Single(control => control.Name == "NawaSourceModes").SelectedIndex = 0; await Flush();
            var editor = sourceView.GetVisualDescendants().OfType<TextBox>().Single(box => box.Name == "NawaSourceEditor");
            editor.Focus(); editor.SelectAll(); window.KeyTextInput("# Native review\n\n**Bold**, 日本語 and العربية.\n\n| Feature | Status |\n| --- | --- |\n| C# UI | Ready |\n\n```csharp\nConsole.WriteLine(\"Nawa\");\n```\n\n```mermaid\nflowchart LR\n A[Native C#] --> B[Nawa]\n```\n\n$$\nx^2 + y^2 = z^2\n$$\n\nDone.\n");
            await Flush(); Check(markdown.HasLocalDraft && markdown.Content.Contains("日本語"), "Native Unicode text input updates document draft");
            Check(await markdown.SaveAsync(), "Save native Markdown draft");
            Check((await File.ReadAllTextAsync(markdown.Path)).Contains("العربية"), "Saved multilingual text round-trips");
            var documentTabs = sourceView.GetVisualDescendants().OfType<TabControl>().Single(control => control.Name == "NawaSourceModes"); documentTabs.SelectedIndex = 1; await Flush();
            Check(window.GetVisualDescendants().OfType<MarkdownPresenter>().Any(), "Markdown preview uses native presenter");
            Check(window.GetVisualDescendants().OfType<TextBlock>().Any(block => block.Inlines?.Text?.Contains("Native review") == true || block.Text?.Contains("Native review") == true), "Native Markdown heading renders");
            await WaitFor(() => window.GetVisualDescendants().OfType<Border>().Any(border => border.Classes.Contains("markdown-mermaid") && border.GetVisualDescendants().OfType<Image>().Any(image => image.Source is not null)));
            Check(!window.GetVisualDescendants().OfType<Border>().Any(border => border.Classes.Contains("markdown-mermaid-fallback")), "Mermaid renders natively with the shared Skia 3 runtime");
            Capture(window, output, "03-markdown");
            await SourceEditorSmoke.CheckAsync(markdown, window, output, Check, Flush);
            await SourceExperienceSmoke.CheckHtmlAsync(shell, window, directory, output, Check, Flush);

            phase = "native Word editing";
            var word = await shell.CreateDocumentAsync("docs", Path.Combine(directory, "review.docx")) ?? throw new Exception("No Word session");
            await word.ExecuteAsync("append_paragraph", new() { ["text"] = "Native paragraph 日本語 العربية" }); await Flush();
            await WaitFor(() => window.GetVisualDescendants().OfType<ProEdit.Controls.Skia.Avalonia.ProEditDocumentEditor>().Any(control => control.Document is not null && control.IsEnabled));
            var wordControl = window.GetVisualDescendants().OfType<ProEdit.Controls.Skia.Avalonia.ProEditDocumentEditor>().First();
            wordControl.Focus(); window.KeyPress(Key.End, Avalonia.Input.RawInputModifiers.Control, PhysicalKey.End, null); window.KeyRelease(Key.End, Avalonia.Input.RawInputModifiers.Control, PhysicalKey.End, null);
            window.KeyTextInput("Edited from C# · 日本語 · العربية"); await Flush();
            Check(word.HasLocalDraft, "Typing in the native paginated Word canvas marks a draft");
            Check(await word.SaveAsync(), "Native visual Word changes save through the managed session"); await Flush();
            Capture(window, output, "04-word");
            await File.WriteAllBytesAsync(Path.Combine(output, "word-native.docx"), await word.ReadBytesAsync());
            var independentWordPdf = await Nawa.Documents.NativeDocumentRenderer.RenderPdfAsync("docs", await word.ReadBytesAsync());
            await File.WriteAllBytesAsync(Path.Combine(output, "word-independent.pdf"), independentWordPdf);
            var wordPdf = await window.GetVisualDescendants().OfType<WordEditorView>().First().GetPdfAsync();
            await File.WriteAllBytesAsync(Path.Combine(output, "word-native.pdf"), wordPdf);
            using (var inspectedWord = UglyToad.PdfPig.PdfDocument.Open(wordPdf)) await File.WriteAllTextAsync(Path.Combine(output, "word-native-extracted.txt"), string.Join("\n", inspectedWord.GetPages().Select(page => page.Text)));
            using (var renderedWord = UglyToad.PdfPig.PdfDocument.Open(wordPdf)) Check(renderedWord.NumberOfPages > 0 && renderedWord.GetPages().Any(page => page.Text.Contains("Edited from C#")), "Native Word PDF contains actual document text");
            WordRenderingSmoke.CheckArabicGeometry(wordPdf, "Native Word PDF", output, Check);
            WordRenderingSmoke.CheckArabicGeometry(independentWordPdf, "Independent Word PDF", output, Check);
            var wordRead = await runtime.InvokeAsync("documents.extract", new() { ["path"] = word.Path });
            Check(wordRead?.ToJsonString().Contains("Edited from C#") == true, "DOCX native save and extraction"); Capture(window, output, "04-word");

            await WordRibbonInteractionSmoke.RunAsync(word, window, Check, Flush);
            await RibbonPopupKeyboardSmoke.RunAsync(word, window, Check, Flush);
            await WordRtlInteractionSmoke.CheckAsync(window, output, Check, Flush);
            await WordAdvancedInteractionSmoke.CheckAsync(word, window, output, Check, Flush);
            await WordInkSmoke.CheckAsync(word, window, output, Check, Flush);

            phase = "native spreadsheet editing";
            var detachedLabel = new TextBlock { Text = "Detached editor toolbar" };
            detachedLabel.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            var expectedUiFont = OperatingSystem.IsWindows() ? "Segoe UI" : "Inter";
            Check(FontManager.Current.DefaultFontFamily.Name == expectedUiFont && detachedLabel.DesiredSize.Width > 50,
                "Detached editor controls resolve the Windows or bundled fallback UI font");
            var workbook = await shell.CreateDocumentAsync("sheets", Path.Combine(directory, "review.xlsx")) ?? throw new Exception("No workbook"); await Flush();
            var cell = window.GetVisualDescendants().OfType<TextBox>().First(box => box.Name == "NawaSpreadsheetFormula");
            cell.Focus(); window.KeyTextInput("123.5"); await Flush();
            Check(workbook.HasLocalDraft, "Native grid edits track blank-cell drafts"); await workbook.SaveAsync(); await Flush();
            Check(workbook.SelectedWorksheet!.Cells.Any(value => value.Id == "A1" && value.Text == "123.5"), "Native grid save retains numeric cell");
            Check(window.GetVisualDescendants().OfType<Control>().Any(control => control.Name == "NawaSpreadsheetGrid" && control.Bounds.Width > 200 && control.Bounds.Height > 100), "Native virtual spreadsheet grid has a usable viewport"); Capture(window, output, "05-sheets");

            await SheetSlideRibbonSmoke.SheetsAsync(workbook, window, Check, Flush);
            await SpreadsheetEditorExperienceSmoke.RunAsync(workbook, window, Check, Flush);
            await SpreadsheetSlideInteractionSmoke.SheetsAsync(workbook, window, output, Check, Flush);
            await SpreadsheetDrawingInteractionSmoke.RunAsync(workbook, window, output, Check, Flush);

            phase = "native slide editing";
            var slides = await shell.CreateDocumentAsync("slides", Path.Combine(directory, "review.pptx")) ?? throw new Exception("No presentation");
            await slides.ExecuteAsync("add_slide", new() { ["title"] = "Quarterly review", ["text"] = "First point\nSecond point" }); await Flush();
            Check(slides.Structure["slides"] is JsonArray { Count: 2 }, "Native slide append updates outline");
            slides.Elements.Last().Text = "Updated native slide text"; await slides.SaveAsync(); await Flush(); Capture(window, output, "06-slides");

            await SheetSlideRibbonSmoke.SlidesAsync(slides, window, Check, Flush);
            await SlideEditorExperienceSmoke.RunAsync(slides, window, output, Check, Flush);
            await SheetSlideRibbonSmoke.SlideWorkspaceAsync(slides, window, Check, Flush);
            await SpreadsheetSlideInteractionSmoke.SlidesAsync(slides, window, output, Check, Flush);

            phase = "native PDF rendering";
            var descriptor = (await runtime.InvokeAsync("documents.new", new() { ["kind"] = "pdf", ["path"] = Path.Combine(directory, "review.pdf"), ["title"] = "Review", ["content"] = PdfObjectInteractionSmoke.EditableFixtureContent }))!.AsObject();
            var pdf = await shell.OpenDocumentAsync(descriptor["path"]!.GetValue<string>()); await Flush();
            await WaitFor(() => window.GetVisualDescendants().OfType<Image>().Any(image => image.Source is not null));
            Check(window.GetVisualDescendants().OfType<Image>().Any(image => image.Source is not null), "PDFium renders actual PDF bytes in native Avalonia Image");
            await pdf.ExecuteAsync("add_annotation", new() { ["page"] = 1, ["text"] = "Review 日本語 العربية", ["x"] = 36, ["y"] = 700, ["width"] = 24, ["height"] = 24 }); await Flush();
            await WaitFor(() => window.GetVisualDescendants().OfType<Image>().Any(image => image.Source is not null));
            Check(pdf.IsDirty && pdf.Structure["pages"]?[0]?["annotations"] is JsonArray { Count: 1 }, "Unsaved PDF note is visible in current document state");
            Capture(window, output, "07-pdf"); await pdf.SaveAsync();
            await PdfObjectInteractionSmoke.CheckAsync(pdf, window, output, Check, Flush);

            phase = "small window and guide";
            await shell.NavigateAsync("guide"); await shell.Guide.NavigateAsync("getting-started"); window.Width = 780; window.Height = 600; await Flush();
            Check(window.ClientSize.Width >= 760 && !shell.HasError, "Compact native shell and guide"); Capture(window, output, "08-compact-guide");
            window.Close();
        }
        finally { try { Directory.Delete(directory, true); } catch (IOException) { } }
    }
    private static void Check(bool condition, string label)
    {
        if (!condition) { Console.Error.WriteLine("FAILED CHECK: " + label); throw new InvalidOperationException(label); }
        checks++; Console.WriteLine("PASS " + label);
    }
    private static async Task Flush()
    {
        try { Dispatcher.UIThread.RunJobs(); await Task.Delay(35); Dispatcher.UIThread.RunJobs(); AvaloniaHeadlessPlatform.ForceRenderTimerTick(); }
        catch (Exception error) { Console.Error.WriteLine("NATIVE FLUSH FAILURE: " + error); throw; }
    }
    private static async Task WaitFor(Func<bool> predicate)
    {
        for (var i = 0; i < 100; i++) { await Flush(); if (predicate()) return; }
        throw new TimeoutException("The native preview did not finish. Inspect PDF/Skia native assets and the preview error control.");
    }
    private static void Capture(Window window, string output, string name)
    {
        using var frame = window.CaptureRenderedFrame() ?? throw new InvalidOperationException("No Skia frame captured.");
        if (frame.PixelSize.Width < 100) throw new InvalidOperationException("Invalid native layout frame."); frame.Save(Path.Combine(output, name + ".png"), Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
    }
}

public sealed class SmokeApplication : Application
{
    public override void Initialize()
    {
        Styles.Add(new FluentTheme());
        Styles.Add(new StyleInclude(new Uri("avares://MarkView.Avalonia/")) { Source = new Uri("avares://MarkView.Avalonia/Themes/MarkdownTheme.axaml") });
        Styles.Add(new StyleInclude(new Uri("avares://Nawa/")) { Source = new Uri("avares://Nawa/Themes/NawaTheme.axaml") });
    }
}
public static class SmokeBootstrap
{
    public static bool OverlayPopups { get; set; } = true;
    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<SmokeApplication>().UseSkia().WithNawaUiFonts().UseHeadless(new AvaloniaHeadlessPlatformOptions
    {
        UseHeadlessDrawing = false,
        OverlayPopups = OverlayPopups,
        // Desktop popup windows share the physical pointer with their owner.
        UseSharedMouseDevice = OverlayPopups ? null : true
    });
}
internal sealed class MemorySecrets : ISecretStore
{
    private readonly Dictionary<string, string> values = [];
    public Task<string?> GetAsync(string key, CancellationToken ct = default) => Task.FromResult(values.GetValueOrDefault(key));
    public Task SetAsync(string key, string value, CancellationToken ct = default) { values[key] = value; return Task.CompletedTask; }
    public Task RemoveAsync(string key, CancellationToken ct = default) { values.Remove(key); return Task.CompletedTask; }
}
internal sealed class SmokeInteraction : INativeHost, IUserInteraction
{
    public bool IsDesktop => true;
    public Task<JsonNode?> InvokeAsync(string operation, JsonObject args, CancellationToken ct = default) => throw new NotSupportedException("Unexpected native dialog in the test: " + operation);
    public Task<bool> ConfirmAsync(string title, string message, CancellationToken cancellationToken = default) => Task.FromResult(true);
    public Task<SaveChangesDecision> ConfirmSaveAsync(string title, string message, CancellationToken cancellationToken = default) => Task.FromResult(SaveChangesDecision.Cancel);
    public Task<IReadOnlyList<string>> OpenFilesAsync(FileDialogRequest request, bool multiple = false, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<string>>([]);
    public Task<string?> SaveFileAsync(FileDialogRequest request, CancellationToken cancellationToken = default) => Task.FromResult<string?>(null);
    public Task<string?> PickFolderAsync(string title, string? initialDirectory = null, CancellationToken cancellationToken = default) => Task.FromResult<string?>(null);
    public Task CopyTextAsync(string text, CancellationToken cancellationToken = default) => Task.CompletedTask;
    public Task OpenExternalAsync(Uri uri, CancellationToken cancellationToken = default) => Task.CompletedTask;
    public Task RevealAsync(string path, CancellationToken cancellationToken = default) => Task.CompletedTask;
}
