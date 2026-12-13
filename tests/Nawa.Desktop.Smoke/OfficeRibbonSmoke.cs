using System.Text.Json.Nodes;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Styling;
using Avalonia.VisualTree;
using Nawa.Core;
using Nawa.Core.Contracts;
using Nawa.Desktop.Controls;
using Nawa.Desktop.Hosting;
using Nawa.Desktop.Views;
using Nawa.Documents;
using Nawa.Presentation.ViewModels;

namespace Nawa.Desktop.Smoke;

/// <summary>Rendered Nawa-agent ribbon density/overflow contracts and real document commands.</summary>
public static class OfficeRibbonSmoke
{
    public static async Task RunAsync(string output, Action<bool, string> check, Func<Task> flush, bool captureMatrix = true, string? onlyEditor = null)
    {
        var directory = Path.Combine(Path.GetTempPath(), "nawa-office-ribbon-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(directory);
        MainWindow? window = null;
        try
        {
            var native = new SmokeInteraction();
            var environment = new NawaEnvironment(Path.Combine(directory, "profile"), AppContext.BaseDirectory, Path.Combine(AppContext.BaseDirectory, "Content"));
            await using var runtime = await NawaApplication.CreateAsync(environment, native, new MemorySecrets(), context => new DocumentModule(context.NativeHost, context.Events, context.Workspace.RecordRecentAsync));
            await using var shell = new ShellViewModel(runtime, native, new AvaloniaDispatcher()); await shell.InitializeAsync();
            window = new MainWindow(shell) { Width = 1850, Height = 980 }; window.Show(); await flush(); shell.HideChatSidebar.Execute(null);
            await runtime.InvokeAsync("settings.update", new() { ["theme"] = "light", ["language"] = "en" }); await shell.RefreshPreferencesAsync();
            if (Application.Current is { } app) app.RequestedThemeVariant = ThemeVariant.Light;
            var documents = new List<(string Name, string Ribbon, DocumentTabViewModel Document)>();
            var layoutFailures = new List<string>();
            void MatrixCheck(bool condition, string label)
            { if (condition) check(true, label); else { layoutFailures.Add(label); Console.WriteLine("LAYOUT FAILURE: " + label); } }

            var wordDescriptor = (await runtime.InvokeAsync("documents.new", new() { ["kind"] = "docs", ["path"] = Path.Combine(directory, "Quarterly review.docx"),
                ["content"] = "Quarterly review\nReview the results, confirm the next steps and keep the supporting documents together. 日本語の資料も編集できます。" }))!.AsObject();
            var word = await shell.OpenDocumentAsync(wordDescriptor["path"]!.GetValue<string>()); var openingGeneration = word.DraftGeneration;
            await flush(); await Wait(() => Controls<ProEdit.Controls.Skia.Avalonia.ProEditDocumentEditor>(window).Any(editor => editor.Document is not null && editor.IsEnabled), flush);
            var openingDraftWasClean = !word.HasLocalDraft && word.DraftGeneration == openingGeneration;
            Console.WriteLine($"WORD INITIAL DRAFT local={word.HasLocalDraft} generation={word.DraftGeneration} opened={openingGeneration}");
            documents.Add(("word", "NawaWordRibbon", word));
            CheckLayout(window, "NawaWordRibbon", "Word initial", MatrixCheck);

            var sheets = await New("sheets", "Quarterly budget.xlsx");
            await sheets.ExecuteAsync("import_delimited", new() { ["sheetId"] = sheets.SelectedWorksheet!.Id, ["address"] = "A1", ["content"] = "Quarter,Revenue,Expenses\nQ1,12000,7800\nQ2,14600,8400\nQ3,15900,8900\nQ4,18300,9600" }); await flush();
            documents.Add(("sheets", "NawaSheetsRibbon", sheets));

            var slides = await New("slides", "Quarterly presentation.pptx");
            await slides.ExecuteAsync("add_slide", new() { ["title"] = "Quarterly review", ["text"] = "Revenue and expenses\nNext-quarter priorities" }); await flush();
            documents.Add(("slides", "NawaSlidesRibbon", slides));

            var markdown = await New("markdown", "Review notes.md");
            markdown.Content = "# Quarterly review\n\nA **native workspace** keeps documents and context together.\n\n## Next steps\n\n- Review the budget\n- Share the presentation\n- Follow up on the decisions\n\n日本語の資料を確認します。\n";
            await markdown.SaveAsync(); await flush(); documents.Add(("markdown", "NawaMarkdownRibbon", markdown));
            check(Controls<Control>(window).Any(control => control.Name == "NawaMarkdownComposer" && control.IsEffectivelyVisible && control.Bounds.Height > 250)
                && ((TabControl)Named(window, "NawaSourceModes")).SelectedIndex == 3, "Markdown opens directly in the formatted block composer without an activation step");
            var html = await New("html", "Report page.html");
            html.Content = "<!doctype html>\n<html lang=\"en\">\n<head><meta charset=\"utf-8\"><title>Quarterly report</title></head>\n<body>\n  <main>\n    <h1>Quarterly review</h1>\n    <p>Revenue, expenses and next-quarter priorities.</p>\n  </main>\n</body>\n</html>\n";
            await html.SaveAsync(); await flush(); documents.Add(("html", "NawaHtmlRibbon", html));
            var descriptor = (await runtime.InvokeAsync("documents.new", new() { ["kind"] = "pdf", ["path"] = Path.Combine(directory, "Review handout.pdf"), ["title"] = "Quarterly review", ["content"] = "Quarterly review\nRevenue, expenses and next-quarter priorities." }))!.AsObject();
            var pdf = await shell.OpenDocumentAsync(descriptor["path"]!.GetValue<string>()); await flush();
            await Wait(() => Controls<Image>(window).Any(image => image.Name == "pdf-page-image" && image.Source is not null), flush);
            documents.Add(("pdf", "NawaPdfRibbon", pdf));

            if (onlyEditor is not null)
            {
                await Appearance("en", "light"); window.Width = 1850; window.Height = 980; shell.HideChatSidebar.Execute(null);
                switch (onlyEditor)
                {
                    case "word": await RunWord(); break;
                    case "sheets": await RunSheets(); break;
                    case "slides": await RunSlides(); break;
                    case "pdf": await CheckPdfTools(pdf, shell, window, check, flush); break;
                    case "source":
                        shell.SelectedDocument = markdown; await flush(); await SetHome("NawaMarkdownRibbon");
                        await CheckAdaptiveSource(markdown, window, output, check, flush);
                        await CheckCollapseAndFileMenu(markdown, pdf, runtime, shell, window, "NawaMarkdownRibbon", check, flush); break;
                    default: throw new ArgumentException("Choose word, sheets, slides, source, or pdf for the focused controls run.", nameof(onlyEditor));
                }
                check(!shell.HasError, onlyEditor + " controls finish without a shell error"); window.Close(); return;
            }

            if (captureMatrix)
            {
                foreach (var (name, ribbon, document) in documents)
                {
                    Console.WriteLine("OFFICE LAYOUT " + name); shell.SelectedDocument = document;
                    window.Width = 1850; window.Height = 980; shell.HideChatSidebar.Execute(null);
                    await Appearance("en", "light"); await flush(); await SetHome(ribbon);
                    CheckLayout(window, ribbon, name + " wide", MatrixCheck); Capture(window, output, name + "-wide");

                    window.Width = 1366; window.Height = 768; if (!shell.IsChatSidebarOpen) shell.ToggleChatSidebar.Execute(null); await flush();
                    CheckLayout(window, ribbon, name + " laptop sidebar", MatrixCheck);
                    check(Bounds(Named(window, "NawaMainContent"), window).Right <= Bounds(Named(window, "NawaChatSidebar"), window).Left + 1, name + " ribbon and canvas stay beside the live file chat without overlap");
                    Capture(window, output, name + "-1366-sidebar");

                    window.Width = 900; window.Height = 680; if (!shell.IsNavigationCollapsed) await shell.ToggleNavigationAsync(); await flush();
                    CheckLayout(window, ribbon, name + " narrow sidebar", MatrixCheck);
                    check(Controls<TabItem>(Named(window, ribbon)).All(tab => tab.Bounds.Height <= 33), name + " narrow ribbon tabs remain one line with horizontal access");
                    Capture(window, output, name + "-narrow-sidebar");

                    window.Width = 1366; window.Height = 768; if (shell.IsNavigationCollapsed) await shell.ToggleNavigationAsync();
                    await Appearance("en", "dark"); await flush(); await SetHome(ribbon);
                    CheckLayout(window, ribbon, name + " dark", MatrixCheck); Capture(window, output, name + "-dark");
                    await Appearance("ja", "light"); await flush(); await SetHome(ribbon);
                    CheckLayout(window, ribbon, name + " Japanese", MatrixCheck);
                    check(AutomationProperties.GetName(Named(window, "NawaDocumentFileMenu")) == "ファイル", name + " File menu follows Japanese wording in the ribbon row");
                    Capture(window, output, name + "-ja");
                    if (name == "word")
                    {
                        if (!shell.IsNavigationCollapsed) await shell.ToggleNavigationAsync(); shell.HideChatSidebar.Execute(null);
                        await Appearance("en", "light"); await flush(); await SetHome(ribbon);
                        CheckLayout(window, ribbon, "Word primary 1366", MatrixCheck); Capture(window, output, "word-primary-1366");
                        await shell.ToggleNavigationAsync();
                    }
                }
                window.Width = 900; window.Height = 680;
                if (!shell.IsNavigationCollapsed) await shell.ToggleNavigationAsync(); if (!shell.IsChatSidebarOpen) shell.ToggleChatSidebar.Execute(null);
                await Appearance("ar", "light");
                foreach (var (name, ribbon, document) in documents.Take(3))
                {
                    shell.SelectedDocument = document; await flush(); await SetHome(ribbon);
                    CheckLayout(window, ribbon, name + " Arabic narrow sidebar", MatrixCheck);
                    var first = ((TabControl)Named(window, ribbon)).Items.OfType<TabItem>().First();
                    Capture(window, output, name + "-ar-narrow-sidebar");
                    check(window.FlowDirection == Avalonia.Media.FlowDirection.RightToLeft && Bounds(Named(window, "NawaDocumentFileMenu"), window).Right > Bounds(first, window).Right,
                        name + " Arabic ribbon places File at the leading RTL edge while keeping one-row tab access");
                    var canvas = name == "word" ? Controls<ProEdit.Controls.Skia.Avalonia.ProEditDocumentEditor>(window).Single() : Named(window, name == "sheets" ? "NawaSpreadsheetGrid" : "NawaSlideCanvas");
                    check(canvas.TranslatePoint(default, window)!.Value.X < canvas.TranslatePoint(new Point(10, 0), window)!.Value.X,
                        name + " Arabic Office chrome preserves native document coordinates instead of mirroring its glyphs");
                    check(first.Header?.ToString() == "الصفحة الرئيسية", name + " cached document adopts the current interface language when reopened");
                }
            }
            await Appearance("en", "light"); await CheckFiles(runtime, shell, window, directory, output, check, flush);
            await SheetSlideRibbonSmoke.FileIconDirectionAsync(window, check, flush);
            check(layoutFailures.Count == 0, "Every captured ribbon layout satisfies its native geometry checks" + (layoutFailures.Count == 0 ? "" : ": " + string.Join("; ", layoutFailures)));
            check(openingDraftWasClean, "Opening a populated DOCX synchronizes the ribbon without issuing an edit or creating a native draft");
            await Appearance("en", "light"); window.Width = 1850; window.Height = 980; shell.HideChatSidebar.Execute(null);
            shell.SelectedDocument = word; await flush();
            check(!word.HasLocalDraft && word.DraftGeneration == openingGeneration, captureMatrix
                ? "Width, chat, theme, language and ribbon layout changes preserve the opened Word document without edits"
                : "Opening other documents and returning to Word preserves its native draft generation");
            await RunWord();
            await RunSheets(); await RunSlides();
            shell.SelectedDocument = markdown; window.Width = 900; window.Height = 680; if (!shell.IsChatSidebarOpen) shell.ToggleChatSidebar.Execute(null);
            if (!shell.IsNavigationCollapsed) await shell.ToggleNavigationAsync(); await flush(); await SetHome("NawaMarkdownRibbon");
            await CheckAdaptiveSource(markdown, window, output, check, flush);
            await CheckCollapseAndFileMenu(markdown, pdf, runtime, shell, window, "NawaMarkdownRibbon", check, flush);
            await CheckPdfTools(pdf, shell, window, check, flush);
            check(!shell.HasError, "Office ribbon interactions finish without a shell error"); window.Close();

            async Task RunWord()
            {
                shell.SelectedDocument = word; await flush();
                await WordRibbonInteractionSmoke.RunAsync(word, window, check, flush);
                await RibbonPopupKeyboardSmoke.RunAsync(word, window, check, flush);
            }
            async Task RunSheets()
            {
                shell.SelectedDocument = sheets; await flush(); await SheetSlideRibbonSmoke.SheetsAsync(sheets, window, check, flush);
                await SpreadsheetEditorExperienceSmoke.RunAsync(sheets, window, check, flush);
                await SpreadsheetDrawingInteractionSmoke.RunAsync(sheets, window, output, check, flush);
            }
            async Task RunSlides()
            {
                shell.SelectedDocument = slides; await flush(); await SheetSlideRibbonSmoke.SlidesAsync(slides, window, check, flush);
                await SheetSlideRibbonSmoke.SlideWorkspaceAsync(slides, window, check, flush);
                await SlideEditorExperienceSmoke.RunAsync(slides, window, output, check, flush);
            }

            async Task<DocumentTabViewModel> New(string kind, string name)
            { var document = await shell.CreateDocumentAsync(kind, Path.Combine(directory, name)) ?? throw new InvalidOperationException("No " + kind + " session."); await flush(); return document; }
            async Task Appearance(string language, string theme)
            {
                await runtime.InvokeAsync("settings.update", new() { ["language"] = language, ["theme"] = theme }); await shell.RefreshPreferencesAsync();
                if (Application.Current is { } application) application.RequestedThemeVariant = theme == "dark" ? ThemeVariant.Dark : ThemeVariant.Light;
            }
            async Task SetHome(string ribbon) { ((TabControl)Named(window, ribbon)).SelectedIndex = 0; await flush(); }
        }
        catch { if (window is not null) Capture(window, output, "failure"); throw; }
        finally { try { Directory.Delete(directory, true); } catch (IOException) { } }
    }

    private static void CheckLayout(Window window, string ribbonName, string state, Action<bool, string> check)
    {
        var ribbon = (TabControl)Named(window, ribbonName); var host = Named(window, ribbonName + "Host");
        var header = Named(window, ribbonName + "TabStrip"); var quick = Named(window, "NawaDocumentQuickActions");
        var file = Named(window, "NawaDocumentFileMenu"); var main = Named(window, "NawaMainContent");
        var commands = Controls<ContentPresenter>(ribbon).Single(item => AutomationProperties.GetAutomationId(item) == ribbonName + "Commands");
        var tabTops = Controls<TabItem>(header).Where(tab => tab.IsEffectivelyVisible).Select(tab => Bounds(tab, window).Top).ToArray();
        var collapsed = ribbon.Classes.Contains("ribbon-collapsed"); var compact = ribbon.Classes.Contains("ribbon-compact");
        var commandHeight = collapsed ? 0 : compact ? 38 : 80;
        check(header.IsVisualAncestorOf(quick) && !Named(window, "NawaDocumentQuickAccess").IsEffectivelyVisible
            && !Named(window, "NawaExplorerAddressRow").IsEffectivelyVisible && !Named(window, "NawaExplorerCommandBar").IsEffectivelyVisible,
            state + ": Save, Undo, Redo and Print share the tab row with no duplicate document or folder toolbar");
        check(Math.Abs(host.Bounds.Height - (33 + commandHeight)) < 1 && (collapsed ? !commands.IsEffectivelyVisible : Math.Abs(commands.Bounds.Height - commandHeight) < 1)
            && Math.Abs(header.Bounds.Height - 32) < 1 && tabTops.Length > 1 && tabTops.Max() - tabTops.Min() < 1,
            state + ": the reference 32-pixel tabs and 80/38/0 command density preserve document space");
        check(header.IsVisualAncestorOf(file) && !quick.IsVisualAncestorOf(file) && Controls<Button>(window).Count(button => button.Name == "NawaDocumentFileMenu") == 1,
            state + ": the one live File menu leads the ribbon beside its quick actions and Home");
        var headerBounds = Bounds(header, window); var hostBounds = Bounds(host, window); var mainBounds = Bounds(main, window);
        check(headerBounds.Left >= mainBounds.Left - 1 && headerBounds.Right <= mainBounds.Right + 1 && hostBounds.Bottom < mainBounds.Bottom - 200,
            state + ": ribbon bounds fit the editor column and preserve a useful canvas");
        var visibleCommands = Controls<Button>(commands).Where(button => button.IsEffectivelyVisible && button.Bounds.Width > 0 && button.Bounds.Height > 0 && !button.GetVisualAncestors().OfType<ScrollBar>().Any()).ToArray();
        var scrollbars = Controls<ScrollBar>(commands).Where(bar => bar.IsEffectivelyVisible && bar.Bounds.Width > 0 && bar.Bounds.Height > 0).ToArray();
        check(scrollbars.All(bar => Bounds(bar, window).Top >= headerBounds.Bottom - 1 && Bounds(bar, window).Bottom <= hostBounds.Bottom + 1),
            state + ": overflow scrollbars stay within their ribbon band");
        foreach (var button in visibleCommands.Where(button => Bounds(button, window).Top < headerBounds.Bottom - 1 || Bounds(button, window).Bottom > hostBounds.Bottom + 1))
            Console.WriteLine($"RIBBON BOUNDS {state}: {button.GetType().Name} name={button.Name} label={Label(button)} classes={string.Join(',', button.Classes)} bounds={Bounds(button, window)} host={hostBounds} header={headerBounds} scrollbar={button.GetVisualAncestors().OfType<ScrollBar>().FirstOrDefault()?.Name}");
        check((collapsed ? visibleCommands.Length == 0 : visibleCommands.Length > 0) && visibleCommands.All(button => Bounds(button, window).Top >= headerBounds.Bottom - 1 && Bounds(button, window).Bottom <= hostBounds.Bottom + 1),
            state + ": command controls fit vertically inside the ribbon without clipping or overlaying the canvas");
        check(Controls<Button>(commands).All(button => !button.Classes.Contains("ribbon-group-menu"))
            && Controls<Control>(commands).All(control => !control.Classes.Contains("ribbon-group-caption")), state + ": command groups retain horizontal access without replacement group menus or caption rows");
        var quickBounds = Bounds(quick, window);
        check(Controls<Button>(quick).Count() == 4 && quickBounds.Top >= headerBounds.Top && quickBounds.Bottom <= headerBounds.Bottom,
            state + ": all four quick actions fit in the same tab row");
        if (ribbonName == "NawaSlidesRibbon")
        {
            var viewport = Named(window, "NawaSlideCanvasViewport");
            check(Bounds(viewport, window).Width > 180 && Bounds(viewport, window).Height > 180, state + ": the slide canvas remains usable beside its outline and chat");
        }
        if (ribbonName is "NawaMarkdownRibbon" or "NawaHtmlRibbon")
        {
            var modes = (TabControl)Named(window, "NawaSourceModes");
            check(!Controls<TabItem>(modes).Any(item => item.IsEffectivelyVisible), state + ": source modes use ribbon commands without a second tab-header row");
        }
    }

    private static async Task CheckAdaptiveSource(DocumentTabViewModel vm, Window window, string output, Action<bool, string> check, Func<Task> flush)
    {
        var view = Controls<SourceDocumentView>(window).Single(); var original = vm.Content;
        var ribbon = (TabControl)Named(window, "NawaMarkdownRibbon"); var band = (ScrollViewer)ribbon.SelectedContent!;
        await Reveal("Source"); PointerClick(NamedCommand("Source")); await flush();
        var source = (TextBox)Named(window, "NawaSourceEditor"); source.Focus(); await flush(); source.SelectionStart = 2; source.SelectionEnd = 11; await flush();
        check(band.Extent.Width > band.Viewport.Width && !Controls<Button>(view).Any(button => button.Classes.Contains("ribbon-group-menu")), "Narrow source ribbons keep the reference horizontal command band and expose real overflow scrolling");
        await Reveal("Bold");
        check(source.SelectionStart == 2 && source.SelectionEnd == 11, "The source selection remains intact before the ribbon formatting command");
        PointerClick(NamedCommand("Bold")); await flush();
        check(vm.Content != original && vm.Content.Contains("**Quarterly**", StringComparison.Ordinal), "A horizontally revealed native source command edits the retained text selection");
        await Reveal("Undo source"); var undo = NamedCommand("Undo source"); PointerClick(undo); await flush();
        check(vm.Content == original && band.Offset.X > 0, "The far-end source Undo command remains reachable and uses native history");
        Capture(window, output, "markdown-horizontal-ribbon"); HideFlyouts(view);
        await Reveal("Preview"); PointerClick(NamedCommand("Preview")); await flush();
        check(((TabControl)Named(window, "NawaSourceModes")).SelectedIndex == 1 && Controls<MarkdownPresenter>(view).Any(item => item.IsEffectivelyVisible), "Source mode buttons switch to the live native Markdown preview");
        await Reveal("Source"); PointerClick(NamedCommand("Source")); await flush(); HideFlyouts(view);

        Button NamedCommand(string label) => AllControls(view).OfType<Button>().First(button => Label(button) == label && button.IsEffectivelyVisible);
        async Task Reveal(string command)
        {
            HideFlyouts(view); await flush();
            var button = NamedCommand(command); button.BringIntoView(); await flush();
            var bounds = Bounds(button, window); var viewport = Bounds(band, window);
            check(bounds.Left >= viewport.Left - 1 && bounds.Right <= viewport.Right + 1, command + " is reachable inside the scrolled ribbon viewport");
        }
    }

    private static async Task CheckCollapseAndFileMenu(DocumentTabViewModel vm, DocumentTabViewModel other, NawaApplication runtime, ShellViewModel shell, Window window, string ribbon, Action<bool, string> check, Func<Task> flush)
    {
        var host = Named(window, ribbon + "Host"); var source = Named(window, "NawaSourceEditor"); var generation = vm.DraftGeneration; var content = vm.Content; source.Focus();
        var tabs = (TabControl)Named(window, ribbon);
        Press(window, Key.K, RawInputModifiers.Control | RawInputModifiers.Alt, PhysicalKey.K); await flush();
        check(tabs.Classes.Contains("ribbon-compact") && host.Bounds.Height is >= 70 and <= 72, "Ctrl+Alt+K reveals the reference 38-pixel compact band while retaining the selected tab");
        CheckLayout(window, ribbon, "Markdown compact", check); await Persisted("compact");
        shell.SelectedDocument = other; await flush(); shell.SelectedDocument = vm; await flush();
        tabs = (TabControl)Named(window, ribbon); host = Named(window, ribbon + "Host"); source = Named(window, "NawaSourceEditor");
        check(tabs.Classes.Contains("ribbon-compact") && host.Bounds.Height is >= 70 and <= 72, "Returning to the document restores the persisted compact ribbon density");
        source.Focus();
        Press(window, Key.F1, RawInputModifiers.Control, PhysicalKey.F1); await flush();
        check(host.Bounds.Height is >= 32 and <= 34 && source.Bounds.Height > 300, "Ctrl+F1 collapses the command band and gives its space back to the editor");
        await Persisted("collapsed");
        check(tabs.Items.OfType<TabItem>().Where(tab => tab.IsSelected).All(tab => tab.BorderBrush is Avalonia.Media.ISolidColorBrush brush && brush.Color.A == 0), "Collapsed ribbons remove the selected-tab underline just like the reference");
        PointerClick(tabs.Items.OfType<TabItem>().ElementAt(1)); await flush();
        check(host.Bounds.Height is >= 112 and <= 114 && !tabs.Classes.Contains("ribbon-compact"), "Clicking any collapsed tab restores the full 80-pixel band persistently");
        Press(window, Key.Escape, physical: PhysicalKey.Escape); await flush(); check(host.Bounds.Height is >= 112 and <= 114, "Escape after expanding a tab preserves the reference persistent expansion");
        PointerClick(source); await flush(); check(host.Bounds.Height is >= 112 and <= 114, "Returning to the document keeps the ribbon expanded"); await Persisted("full");
        PointerClick((TabItem)tabs.SelectedItem!); await flush();
        check(host.Bounds.Height is >= 32 and <= 34, "Clicking the selected tab collapses the ribbon as in Nawa-agent");
        source.Focus(); window.KeyPress(Key.K, RawInputModifiers.Control | RawInputModifiers.Alt, PhysicalKey.K, null); window.KeyPress(Key.K, RawInputModifiers.Control | RawInputModifiers.Alt, PhysicalKey.K, null); window.KeyRelease(Key.K, RawInputModifiers.Control | RawInputModifiers.Alt, PhysicalKey.K, null); await flush();
        check(tabs.Classes.Contains("ribbon-compact") && host.Bounds.Height is >= 70 and <= 72, "A held compact shortcut toggles once and reveals compact commands from collapsed state");
        PointerClick(Named(window, ribbon + "Compact")); await flush();
        check(host.Bounds.Height is >= 112 and <= 114 && !tabs.Classes.Contains("ribbon-compact"), "The compact toggle restores full density without hiding commands"); await Persisted("full");
        check(vm.Content == content && vm.DraftGeneration == generation, "Density changes and persistence do not edit the source or advance its draft generation");
        var file = (Button)Named(window, "NawaDocumentFileMenu"); PointerClick(file); await flush();
        var menu = (MenuFlyout)file.Flyout!;
        check(menu.IsOpen && menu.Items.OfType<MenuItem>().Any(item => item.Header?.ToString() == "Save as") && menu.Items.OfType<MenuItem>().Any(item => item.Name == "NawaDocumentFileConvert"),
            "The relocated File menu retains Save As and Convert/export actions at narrow widths"); menu.Hide();

        async Task Persisted(string expected)
        {
            await Wait(() => shell.Preferences.Text("ribbonDensity." + ribbon) == expected, flush);
            var settings = await runtime.InvokeAsync("settings.get", new());
            check(settings?["ribbonDensity." + ribbon]?.GetValue<string>() == expected, "Ribbon density '" + expected + " is persisted in application settings");
        }
    }

    private static async Task CheckPdfTools(DocumentTabViewModel vm, ShellViewModel shell, Window window, Action<bool, string> check, Func<Task> flush)
    {
        shell.SelectedDocument = vm; await flush(); var tabs = (TabControl)Named(window, "NawaPdfRibbon");
        PointerClick(tabs.Items.OfType<TabItem>().Single(item => item.Header?.ToString() == "Edit")); await flush();
        var toggle = (ToggleButton)Named(window, "pdf-object-edit"); PointerClick(toggle); await flush();
        var pane = Named(window, "NawaPdfTaskPane"); var workspace = Named(window, "NawaPdfWorkspace");
        check(pane.IsEffectivelyVisible && pane.Bounds.Height <= 222 && Bounds(pane, window).Bottom <= Bounds(workspace, window).Bottom + 1,
            "PDF object editing opens a bounded task pane below the canvas when the sidebar narrows the editor");
        PointerClick(Named(window, "NawaPdfCloseTools")); await flush(); check(!pane.IsVisible, "The PDF task pane closes without removing the document canvas");
        if (toggle.IsChecked == true) PointerClick(toggle); await flush();
    }

    private static async Task CheckFiles(NawaApplication runtime, ShellViewModel shell, Window window, string directory, string output, Action<bool, string> check, Func<Task> flush)
    {
        window.Width = 1366; window.Height = 768; if (shell.IsNavigationCollapsed) await shell.ToggleNavigationAsync();
        await runtime.InvokeAsync("workspaces.add", new() { ["path"] = directory }); await shell.RefreshWorkspacesAsync(); await shell.NavigateAsync("files");
        await shell.Files.NavigateToFolderAsync(directory); shell.Files.ViewMode = "details"; await flush();
        var row = Controls<Grid>(window).First(control => control.Name == "NawaExplorerFileRow" && control.DataContext is Nawa.Presentation.Models.FileItem { Kind: "markdown", IsDirectory: false });
        var checkbox = row.GetVisualDescendants().OfType<ExplorerSelectionBox>().Single();
        var glyph = checkbox.GetVisualDescendants().OfType<Border>().Single(control => control.Name == "NawaSourceCheckGlyph");
        var icon = row.GetVisualDescendants().OfType<Control>().Single(control => control.Name == "NawaExplorerFileIcon");
        check(row.Bounds.Height <= 29 && glyph.Bounds.Size == new Size(14, 14) && checkbox.Bounds.Size == new Size(24, 24) && icon.Bounds.Size == new Size(16, 16),
            "Explorer details use compact 30-pixel rows with small source boxes and native-sized file icons");
        var previous = shell.Files.SelectedEntry; var count = shell.Documents.Count; checkbox.Focus(); Press(window, Key.Space, physical: PhysicalKey.Space); await flush();
        check(checkbox.IsChecked == true && shell.Files.SelectedSourceCount == 1 && ReferenceEquals(previous, shell.Files.SelectedEntry) && shell.Documents.Count == count && shell.IsFilesPage,
            "Keyboard source selection is independent from opening files or selecting file operations");
        if (!OperatingSystem.IsWindows()) check(icon.Tag?.ToString() == "native-fallback", "Non-Windows platforms retain the native file-type fallback without invoking Windows shell APIs");
        var entry = (Nawa.Presentation.Models.FileItem)row.DataContext!; var state = shell.Files.SourceFor(entry);
        await shell.Files.IndexSelectedSources.ExecuteAsync();
        for (var attempt = 0; attempt < 100; attempt++)
        {
            await shell.Files.RefreshSourceStatusAsync(); await flush();
            if (state.SearchStatus == "indexed") break;
            if (state.SearchStatus == "failed") throw new InvalidOperationException("The real Markdown index fixture failed: " + state.SearchDetail);
        }
        check(state.SearchStatus == "indexed" && state.SearchIcon == "library", "The actual indexer and source-hash status make the selected Markdown file ready with a library status");
        var workspace = shell.Workspaces.Single(item => item.Path == directory);
        var hits = await runtime.InvokeAsync("knowledge.search", new() { ["workspaceId"] = workspace.Id, ["query"] = "Quarterly", ["paths"] = new JsonArray(entry.Path) });
        check(hits is JsonArray { Count: > 0 }, "The indexed fixture is searchable through the real local Knowledge service");
        var knowledge = Named(window, "NawaExplorerNavKnowledge");
        var libraryShape = knowledge.GetVisualDescendants().OfType<Avalonia.Controls.Shapes.Path>().Single(path => path.Data is not null).Data!;
        check(knowledge.IsEffectivelyVisible && row.GetVisualDescendants().OfType<Avalonia.Controls.Shapes.Path>().Any(path => path.Data is { } geometry && SameGlyph(geometry, libraryShape)),
            "The ready file status uses the same native library geometry as the visible Knowledge navigation item");
        Capture(window, output, "explorer-file-icons-checkboxes");
        static bool SameGlyph(Avalonia.Media.Geometry first, Avalonia.Media.Geometry second) => first.Bounds == second.Bounds &&
            Enumerable.Range(0, 25).All(x => Enumerable.Range(0, 25).All(y => first.FillContains(new Point(x, y)) == second.FillContains(new Point(x, y))));
    }

    private static IEnumerable<T> Controls<T>(Control root) where T : Control => root.GetVisualDescendants().OfType<T>();
    private static Control Named(Control root, string name) => Controls<Control>(root).Single(control => control.Name == name);
    private static Rect Bounds(Control control, Visual root)
    {
        var first = control.TranslatePoint(default, root) ?? throw new InvalidOperationException("Detached control: " + control.Name);
        var last = control.TranslatePoint(new Point(control.Bounds.Width, control.Bounds.Height), root) ?? throw new InvalidOperationException("Detached control: " + control.Name);
        return new(Math.Min(first.X, last.X), Math.Min(first.Y, last.Y), Math.Abs(last.X - first.X), Math.Abs(last.Y - first.Y));
    }
    private static string? Label(Control control) => AutomationProperties.GetName(control) ?? (control as ContentControl)?.Content?.ToString();
    private static IEnumerable<Control> AllControls(Control root)
    {
        var controls = Controls<Control>(root).ToList();
        foreach (var button in controls.OfType<Button>().ToArray()) if (button.Flyout is Flyout { Content: Control content }) controls.AddRange(Controls<Control>(content).Prepend(content));
        return controls.Distinct();
    }
    private static void HideFlyouts(Control root) { foreach (var button in AllControls(root).OfType<Button>()) button.Flyout?.Hide(); }
    private static void PointerClick(Control control)
    {
        var top = TopLevel.GetTopLevel(control) ?? throw new InvalidOperationException("Detached pointer target: " + control.Name);
        if (!control.IsEffectivelyVisible || !control.IsEffectivelyEnabled || control.Bounds.Width <= 0 || control.Bounds.Height <= 0) throw new InvalidOperationException("Unavailable pointer target: " + (control.Name ?? Label(control)));
        var point = control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), top) ?? throw new InvalidOperationException("Unarranged pointer target.");
        top.MouseMove(point); top.MouseDown(point, MouseButton.Left); top.MouseUp(point, MouseButton.Left);
    }
    private static void Press(Window window, Key key, RawInputModifiers modifiers = RawInputModifiers.None, PhysicalKey physical = default)
    { window.KeyPress(key, modifiers, physical, null); window.KeyRelease(key, modifiers, physical, null); }
    private static async Task Wait(Func<bool> condition, Func<Task> flush)
    { for (var attempt = 0; attempt < 150; attempt++) { await flush(); if (condition()) return; } throw new TimeoutException("The Office ribbon native state did not settle."); }
    private static void Capture(Window window, string output, string name)
    { using var frame = window.CaptureRenderedFrame() ?? throw new InvalidOperationException("No Office ribbon frame."); frame.Save(Path.Combine(output, "office-" + name + ".png"), Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default); }
}
