using System.Text.Json.Nodes;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.VisualTree;
using Nawa.Core;
using Nawa.Desktop.Controls;
using Nawa.Desktop.Views;
using Nawa.Presentation.Localization;
using Nawa.Presentation.Models;
using Nawa.Presentation.ViewModels;

namespace Nawa.Desktop.Smoke;

/// <summary>Real pointer, keyboard, filesystem and layout checks for the native Explorer shell.</summary>
public static class ExplorerShellSmoke
{
    public static async Task CheckAsync(NawaApplication runtime, ShellViewModel shell, MainWindow window,
        string directory, string output, Action<bool, string> check, Func<Task> flush)
    {
        CheckGeometry(window, check, "desktop");
        check(window.GetVisualDescendants().OfType<NawaBrandMark>().Any(), "Explorer shell retains Nawa's own native brand geometry");
        check(Named(window, "NawaExplorerNavigation").GetVisualDescendants().OfType<TextBlock>()
            .Count(label => label.IsEffectivelyVisible && !string.IsNullOrWhiteSpace(label.Text)) >= 6,
            "Explorer navigation exposes readable destination names beside its icons");

        // These are local fixtures only. No model endpoint or connected account is contacted.
        await runtime.InvokeAsync("models.save", new() { ["id"] = "visual-fixture", ["name"] = "Local research model", ["model"] = "visual-fixture", ["baseUrl"] = "http://127.0.0.1:8080/v1", ["capabilities"] = new JsonArray("chat", "tools") });
        await shell.RefreshModelsAsync();
        var workspace = Path.Combine(directory, "Quarterly reports");
        var archive = Path.Combine(workspace, "Archive"); Directory.CreateDirectory(archive);
        var notes = Path.Combine(workspace, "notes.md");
        await File.WriteAllTextAsync(notes, "# Quarterly review\n\nRevenue and expenses.\n");
        await File.WriteAllTextAsync(Path.Combine(workspace, "research.txt"), "Local native UI fixture.\n");
        await File.WriteAllTextAsync(Path.Combine(workspace, "Quarterly budget.csv"), "Month,Revenue,Expenses\nOctober,1200,800\n");
        await File.WriteAllTextAsync(Path.Combine(workspace, "日本語メモ.txt"), "ネイティブのファイル表示を確認します。\n");
        await File.WriteAllTextAsync(Path.Combine(workspace, "ملخص الاجتماع.txt"), "ملفات محلية في واجهة نوى.\n");
        await File.WriteAllTextAsync(Path.Combine(archive, "previous.txt"), "Previous quarterly notes.\n");
        await runtime.InvokeAsync("workspaces.add", new() { ["path"] = workspace }); await shell.RefreshWorkspacesAsync();
        var reference = Path.Combine(directory, "Reference library"); Directory.CreateDirectory(reference);
        await File.WriteAllTextAsync(Path.Combine(reference, "handbook.md"), "# Reference library\n");
        await runtime.InvokeAsync("workspaces.add", new() { ["path"] = reference }); await shell.RefreshWorkspacesAsync();

        await CheckChatPreservationAsync(runtime, shell, window, output, check, flush);
        var chat = shell.Chat; chat.Draft = "Draft survives browsing files";
        Click(window, Named(window, "NawaExplorerNavHome"));
        await WaitForAsync(() => shell.IsFilesPage && shell.Files.IsHome, flush, "Home navigation");
        check(ReferenceEquals(shell.Chat, chat) && chat.Draft == "Draft survives browsing files" && ReferenceEquals(shell.CurrentPage, shell.Files),
            "File browser opens in the center while preserving the conversation and draft");
        check(shell.Files.PinnedFolders.Any(item => item.Path == workspace) && shell.Files.PinnedFolders.Any(item => item.Path == reference),
            "Home quick access uses real pinned workspaces");
        check(shell.Files.TreeRoots.Count >= 2 && shell.Files.TreeRoots.All(root => root.Children.Count > 0),
            "Workspace sources still contain actual local files");
        var source = shell.Files.TreeRoots.SelectMany(root => root.Children).First(node => node.Path == notes);
        var workspaceChat = shell.WorkspaceChatForCurrentFolder();
        source.IsIncluded = true; await flush(); check(workspaceChat.Attachments.Contains(notes) && !chat.Attachments.Contains(notes), "Including a file supplies only workspace next-message context");
        source.IsIncluded = false; await flush(); check(!workspaceChat.Attachments.Contains(notes), "Removing a file source clears its next-message context");
        Capture(window, output, "10-explorer-home-en-light");

        Click(window, Named(window, "NawaExplorerNavThisPc"));
        await WaitForAsync(() => shell.Files.IsThisPc && shell.Files.DisplayEntries.Count > 0, flush, "This PC drives");
        check(shell.Files.DisplayEntries.All(item => item.Kind == "drive" && Directory.Exists(item.Path)), "This PC lists real available drive roots");
        await NavigateAddressAsync(window, shell, workspace, flush);
        check(shell.Files.DisplayEntries.Count == 6 && shell.Files.DisplayEntries[0].IsDirectory, "Folder contents reflect disk with directories first");
        check(window.GetVisualDescendants().OfType<ExplorerFilesView>().Count() == 1, "One native file browser owns the center content surface");
        check(new[] { "name", "searchReadiness", "analysisReadiness", "modified", "type", "size" }.All(key => Named(window, "ExplorerSort" + key).IsEffectivelyVisible),
            "Details view presents name, search readiness, analysis readiness, modification, type and size");

        var documentsBeforeSelection = shell.Documents.Count;
        var row = FileRow(window, notes);
        var sourceCheck = row.GetVisualDescendants().OfType<CheckBox>().Single(box => box.Name == "NawaFileSourceCheck");
        var operationSelection = shell.Files.SelectedEntry;
        Click(window, sourceCheck); await flush();
        check(shell.IsFilesPage && shell.Documents.Count == documentsBeforeSelection && shell.WorkspaceChatForCurrentFolder().Attachments.Contains(notes), "Source checkbox remains usable without opening or selecting a file for operations");
        var checkboxGlyph = sourceCheck.GetVisualDescendants().OfType<Border>().Single(control => control.Name == "NawaSourceCheckGlyph");
        var fileIcon = row.GetVisualDescendants().OfType<Control>().Single(control => control.Name == "NawaExplorerFileIcon");
        check(checkboxGlyph.Bounds.Size == new Size(14, 14) && sourceCheck.Bounds.Size == new Size(24, 24) && fileIcon.Bounds.Size == new Size(16, 16), "Details rows use 14-pixel source artwork, accessible 24-pixel targets and 16-pixel file-type icons");
        sourceCheck.Focus(); Press(window, Key.Space, physical: PhysicalKey.Space); await flush();
        check(!shell.WorkspaceChatForCurrentFolder().Attachments.Contains(notes) && shell.IsFilesPage && shell.Documents.Count == documentsBeforeSelection && ReferenceEquals(operationSelection, shell.Files.SelectedEntry), "Space toggles the focused source checkbox without opening the file or changing the file-operation selection");
        Press(window, Key.Space, physical: PhysicalKey.Space); await flush();
        foreach (var file in shell.Files.Entries.Where(item => !item.IsDirectory)) shell.Files.SourceFor(file).IsIncluded = true;
        window.Width = 1366; window.Height = 768; await flush();
        check(Named(window, "NawaChatSources").Bounds.Height <= 91 && RectInWindow(Named(window, "NawaChatComposer"), window).Bottom <= window.Bounds.Height - 24,
            "Five selected folder sources remain bounded while the composer stays visible at 1366 by 768");
        Capture(window, output, "11-folder-sidebar-1366x768");
        foreach (var file in shell.Files.Entries.Where(item => !item.IsDirectory && item.Path != notes)) shell.Files.SourceFor(file).IsIncluded = false;
        window.Width = 1320; window.Height = 860; await flush();
        Click(window, row);
        await WaitForAsync(() => shell.IsDocumentPage && shell.SelectedDocument?.Path == notes, flush, "single-click file open");
        check(shell.SidebarChat?.Mode == "file" && Named(window, "NawaChatSidebar").IsVisible, "A single file click opens its native editor and file chat sidebar");
        var editorBounds = RectInWindow(Named(window, "NawaMainContent"), window); var chatBounds = RectInWindow(Named(window, "NawaChatSidebar"), window);
        check(editorBounds.Right <= chatBounds.Left + 1, "The resizable file chat occupies its own column without covering the editor");
        check(shell.WorkspaceChatForCurrentFolder().Attachments.Contains(notes), "Opening the editor preserves selected workspace sources");
        await shell.CloseDocumentAsync(shell.SelectedDocument!); await flush();
        shell.WorkspaceChatForCurrentFolder().Attachments.Remove(notes);
        SelectRow(window, FileRow(window, notes)); await flush();
        Click(window, Named(window, "NawaExplorerDetailsToggle"));
        await WaitForAsync(() => Named(window, "ExplorerDetailsPane").IsVisible && Named(window, "ExplorerDetailsPane").GetVisualDescendants().OfType<TextBlock>().Any(label => label.Text?.Contains("Revenue and expenses.", StringComparison.Ordinal) == true), flush, "text Details preview");
        check(shell.Files.DetailsVisible && shell.Documents.Count == documentsBeforeSelection, "Details renders the selected text preview without creating a document tab");
        check(Named(window, "ExplorerDetailsPane").GetVisualDescendants().OfType<SelectableTextBlock>().Any(label => label.Text == notes),
            "Details displays the actual selected file path");
        var detailsBounds = RectInWindow(Named(window, "ExplorerDetailsPane"), window);
        var fileBounds = RectInWindow(Named(window, "NawaExplorerFiles"), window);
        check(detailsBounds.Width >= 275 && detailsBounds.Left >= fileBounds.Left - 1 && detailsBounds.Right <= fileBounds.Right + 1,
            "Details is a bounded panel inside the file browser");
        Capture(window, output, "11-explorer-folder-details-en-light");

        Click(window, Named(window, "NawaExplorerDetailsToggle")); await flush();
        var modified = Named(window, "ExplorerSortmodified"); Click(window, modified); await flush();
        check(shell.Files.SortColumn == "modified" && !shell.Files.SortDescending && shell.Files.DisplayEntries[0].IsDirectory,
            "Clicking the date column selects ascending sort and keeps folders first");
        Click(window, modified); await flush();
        check(shell.Files.SortDescending && shell.Files.DisplayEntries[0].IsDirectory, "Clicking the same column reverses direction without mixing folders into files");
        Click(window, Named(window, "ExplorerSortname")); await flush();

        DoubleClick(window, FileRow(window, archive));
        await WaitForAsync(() => shell.Files.CurrentDirectoryPath == archive && shell.Files.DisplayEntries.Any(item => item.Name == "previous.txt"), flush, "folder double click");
        check(shell.Documents.Count == documentsBeforeSelection, "A real double click enters a folder without opening a document");
        Click(window, Named(window, "NawaExplorerBack")); await WaitForAsync(() => shell.Files.CurrentDirectoryPath == workspace, flush, "Back navigation");
        Click(window, Named(window, "NawaExplorerForward")); await WaitForAsync(() => shell.Files.CurrentDirectoryPath == archive, flush, "Forward navigation");
        Press(window, Key.Up, RawInputModifiers.Alt, PhysicalKey.ArrowUp); await WaitForAsync(() => shell.Files.CurrentDirectoryPath == workspace, flush, "Alt+Up parent navigation");
        check(shell.Files.CurrentDirectoryPath == workspace && shell.Files.Back.CanExecute(null), "Back, Forward and Alt+Up navigate real folder history");

        Named(window, "ExplorerFileList").Focus(); Press(window, Key.F, RawInputModifiers.Control, PhysicalKey.F); await flush();
        var search = (TextBox)Named(window, "NawaExplorerSearch");
        check(search.IsFocused, "Ctrl+F focuses the folder search field");
        window.KeyTextInput("notes"); Press(window, Key.Enter, physical: PhysicalKey.Enter);
        await WaitForAsync(() => shell.Files.IsSearchResults && shell.Files.DisplayEntries.Any(item => item.Path == notes), flush, "folder search results");
        check(shell.Files.DisplayEntries.All(item => item.Name.Contains("notes", StringComparison.OrdinalIgnoreCase)), "Search filters real names within the chosen folder");
        Press(window, Key.Escape, physical: PhysicalKey.Escape);
        await WaitForAsync(() => shell.Files.IsFileLocation && shell.Files.CurrentDirectoryPath == workspace && shell.Files.SearchQuery.Length == 0, flush, "clear search");
        check(shell.Files.DisplayEntries.Count == 6, "Escape clears search and restores the original folder contents");

        await CheckFolderTabsAsync(shell, window, workspace, reference, notes, check, flush);
        await CheckFileCommandsAsync(shell, window, workspace, archive, notes, check, flush);

        // Enter opens the same file the user selected; closing its tab returns to browsing.
        SelectRow(window, FileRow(window, notes)); Named(window, "ExplorerFileList").Focus(); Press(window, Key.Enter, physical: PhysicalKey.Enter);
        await WaitForAsync(() => shell.IsDocumentPage && shell.SelectedDocument?.Path == notes, flush, "open selected file");
        check(window.GetVisualDescendants().OfType<SourceDocumentView>().Any(), "Enter opens the selected Markdown file in its native editor");
        Press(window, Key.W, RawInputModifiers.Control, PhysicalKey.W);
        await WaitForAsync(() => shell.IsFilesPage && shell.Documents.Count == documentsBeforeSelection, flush, "close native document tab");
        check(File.Exists(notes), "Closing a document tab leaves its file and folder tab intact");

        await CaptureLanguageThemeMatrixAsync(runtime, shell, window, workspace, notes, output, check, flush);

        await shell.NavigateAsync("agent"); await flush();
        check(ReferenceEquals(shell.Chat, chat) && chat.Draft == "Draft survives browsing files", "Returning from folder tabs restores the unchanged chat draft");
        foreach (var title in new[] { "Prepare the customer update", "Find supporting documents" })
            await runtime.InvokeAsync("conversations.create", new() { ["title"] = title, ["mode"] = "agent" });
        var previousBounds = RectInWindow(Named(window, "NawaMainContent"), window);
        await shell.NavigateAsync("history"); await flush();
        check(shell.IsHistoryOpen && ReferenceEquals(shell.CurrentPage, chat), "History still opens over the current conversation");
        check(RectInWindow(Named(window, "NawaMainContent"), window) == previousBounds, "History does not resize or move the underlying content");
        check(Named(window, "NawaHistoryPanel").IsVisible, "Saved conversation history is visibly rendered");
        check(Math.Abs(Named(window, "NawaHistoryPanel").Bounds.Height - Named(window, "NawaWorkspaceSurface").Bounds.Height) < 3, "History uses the full content-panel height");
        Capture(window, output, "14-explorer-chat-history"); await shell.NavigateAsync("history");

        await runtime.InvokeAsync("settings.update", new() { ["pattern"] = "none" }); await shell.RefreshPreferencesAsync(); await flush();
        check(window.GetVisualDescendants().OfType<NawaPattern>().All(pattern => !pattern.IsVisible || pattern.Pattern == "none"), "Pattern setting still removes chat ornaments");
        await runtime.InvokeAsync("settings.update", new() { ["pattern"] = "arabesque" }); await shell.RefreshPreferencesAsync();
        chat.Draft = ""; await flush();
        Click(window, Named(window, "NawaNavigationCollapse")); await WaitForAsync(() => shell.IsNavigationCollapsed, flush, "collapse navigation");
        check(Named(window, "NawaExplorerNavigation").Bounds.Width <= 54 && Named(window, "NawaExplorerNavAgent").IsVisible, "Collapsed navigation retains an accessible thin icon rail");
        await shell.RefreshPreferencesAsync(); check(shell.IsNavigationCollapsed, "Collapsed navigation preference persists");
        Capture(window, output, "15-icon-rail");
        Click(window, Named(window, "NawaNavigationCollapse")); await WaitForAsync(() => !shell.IsNavigationCollapsed, flush, "expand navigation");
        check(!shell.HasError, "Explorer interactions complete without a shell error");
    }

    private static async Task CheckChatPreservationAsync(NawaApplication runtime, ShellViewModel shell, MainWindow window,
        string output, Action<bool, string> check, Func<Task> flush)
    {
        await shell.NavigateAsync("agent"); shell.Chat.Draft = "General draft stays here"; var general = shell.Chat;
        shell.SwitchChatMode("workspace"); shell.Chat.Draft = "Workspace draft stays here"; var scoped = shell.Chat;
        shell.SwitchChatMode("agent");
        check(ReferenceEquals(shell.Chat, general) && shell.Chat.Draft == "General draft stays here", "General mode restores its own draft and session");
        await flush();
        check(Named(window, "NawaChatComposer").Bounds.Width > 500 && Named(window, "NawaChatComposer").Bounds.Width <= 801, "General Agent uses the main-panel bounded composer");
        shell.SwitchChatMode("workspace");
        check(ReferenceEquals(shell.Chat, scoped) && shell.Chat.Draft == "Workspace draft stays here", "Workspace mode restores its own draft and session");
        check(!ReferenceEquals(general, scoped), "Chat modes retain independent conversations");
        var conversation = await runtime.InvokeAsync("conversations.create", new() { ["title"] = "Quarterly revenue and expense review", ["mode"] = "workspace", ["workspaceId"] = shell.SelectedWorkspace?.Id });
        await shell.OpenConversationAsync(conversation!["id"]!.GetValue<string>()); shell.Chat.Draft = "";
        shell.Chat.Messages.Add(new("visual-user", "user", "Summarize the quarterly report."));
        shell.Chat.Messages.Add(new("visual-assistant", "assistant", "The report compares **revenue and expenses**. The selected files are available as context for your next message.\n\nI can help review the figures, find supporting documents, or prepare a summary."));
        shell.Chat.Activity.Add(new(new JsonObject { ["id"] = "visual-read", ["tool"] = "documents.read", ["status"] = "completed", ["result"] = new JsonObject { ["summary"] = "Read the local review document." } }));
        await flush();
        var composer = Named(window, "NawaChatComposer");
        check(shell.IsFilesPage && ReferenceEquals(shell.SidebarChat, shell.Chat) && composer.Bounds.Width >= 250 && composer.Bounds.Width <= 600, "Workspace chat keeps a usable composer beside the file browser");
        check(RectInWindow(Named(window, "NawaChatModelPicker"), window).Bottom <= RectInWindow(composer, window).Top + 2, "The model selector remains above the composer");
        check(window.GetVisualDescendants().OfType<Control>().Count(control => control.Name == "NawaToolActivity" && control.IsVisible) == 1, "Tool activity remains one expandable group");
        Capture(window, output, "09-explorer-chat-en");
        await shell.NavigateAsync("agent"); await flush();
    }

    private static async Task CheckFolderTabsAsync(ShellViewModel shell, MainWindow window, string workspace,
        string reference, string notes, Action<bool, string> check, Func<Task> flush)
    {
        SelectRow(window, FileRow(window, notes));
        Click(window, StatusViewButton(window, shell.Files, "icons")); await flush();
        var original = shell.SelectedFileTab ?? throw new InvalidOperationException("No folder tab is selected.");
        var originalState = shell.Files.CaptureNavigationState(); var count = shell.FileTabs.Count;
        Named(window, "ExplorerFileList").Focus(); Press(window, Key.T, RawInputModifiers.Control, PhysicalKey.T);
        await WaitForAsync(() => shell.FileTabs.Count == count + 1 && shell.Files.IsHome, flush, "new folder tab");
        var added = shell.SelectedFileTab;
        check(added is not null && added != original, "Ctrl+T creates and selects an independent Home tab");
        await NavigateAddressAsync(window, shell, reference, flush);
        Click(window, FolderTab(window, shell, original));
        await WaitForAsync(() => shell.SelectedFileTab == original && shell.Files.CurrentDirectoryPath == workspace, flush, "switch folder tab");
        check(shell.Files.ViewMode == "icons" && shell.Files.SelectedEntry?.Path == notes && shell.Files.CaptureNavigationState().Back.SequenceEqual(originalState.Back),
            "Clicking a folder tab restores its location, view, selection and independent Back history");
        Named(window, "ExplorerFileList").Focus(); Press(window, Key.Tab, RawInputModifiers.Control, PhysicalKey.Tab);
        await WaitForAsync(() => shell.SelectedFileTab == added && shell.Files.CurrentDirectoryPath == reference, flush, "cycle folder tabs");
        check(shell.Files.ViewMode == "details", "Ctrl+Tab restores the other folder tab's own view mode");
        Named(window, "ExplorerFileList").Focus(); Press(window, Key.W, RawInputModifiers.Control, PhysicalKey.W);
        await WaitForAsync(() => shell.FileTabs.Count == count && shell.SelectedFileTab == original && shell.Files.CurrentDirectoryPath == workspace, flush, "close folder tab");
        check(window.IsVisible && shell.Files.SelectedEntry?.Path == notes, "Ctrl+W closes only the active folder tab and preserves the remaining selection");
        Click(window, StatusViewButton(window, shell.Files, "details")); await flush();
    }

    private static async Task CheckFileCommandsAsync(ShellViewModel shell, MainWindow window, string workspace,
        string archive, string notes, Action<bool, string> check, Func<Task> flush)
    {
        var fresh = Path.Combine(workspace, "fresh.txt"); await File.WriteAllTextAsync(fresh, "Created outside the Explorer view.\n");
        Named(window, "ExplorerFileList").Focus(); Press(window, Key.F5, physical: PhysicalKey.F5);
        await WaitForAsync(() => shell.Files.DisplayEntries.Any(item => item.Path == fresh), flush, "refresh folder");
        check(shell.Files.DisplayEntries.Any(item => item.Path == fresh), "F5 discovers a real file created after the previous directory listing");

        SelectRow(window, FileRow(window, notes)); Named(window, "ExplorerFileList").Focus(); Press(window, Key.C, RawInputModifiers.Control, PhysicalKey.C); await flush();
        check(shell.Files.TransferSourcePath == notes, "Ctrl+C captures the actual selected file for a Nawa transfer");
        await NavigateAddressAsync(window, shell, archive, flush);
        var fileListFocused = Named(window, "ExplorerFileList").Focus();
        Console.WriteLine($"PASTE CONTEXT focus={fileListFocused} source={shell.Files.TransferSourcePath} location={shell.Files.CurrentDirectoryPath} available={shell.Files.PasteSelection.CanExecute(null)} selected={shell.Files.SelectedEntry?.Path}");
        Press(window, Key.V, RawInputModifiers.Control, PhysicalKey.V); await flush();
        if (shell.HasError) throw new InvalidOperationException("Paste failed: " + shell.Error);
        var copied = Path.Combine(archive, "notes.md");
        await WaitForAsync(() => File.Exists(copied) && shell.Files.DisplayEntries.Any(item => item.Path == copied), flush, "paste copied file");
        check(await File.ReadAllTextAsync(copied) == await File.ReadAllTextAsync(notes), "Ctrl+C and Ctrl+V copy the selected file bytes through Nawa's internal file clipboard");
        await NavigateAddressAsync(window, shell, workspace, flush);

        Named(window, "ExplorerFileList").Focus(); Press(window, Key.N, RawInputModifiers.Control | RawInputModifiers.Shift, PhysicalKey.N);
        await WaitForAsync(() => window.OwnedWindows.Any(child => child.Name == "ExplorerNewFolderDialog"), flush, "New folder dialog");
        var dialog = window.OwnedWindows.Single(child => child.Name == "ExplorerNewFolderDialog");
        var input = (TextBox)Named(dialog, "ExplorerNewFolderName"); input.Focus(); input.SelectAll(); dialog.KeyTextInput("Smoke created");
        Click(dialog, Named(dialog, "ExplorerNameAccept"));
        var created = Path.Combine(workspace, "Smoke created");
        await WaitForAsync(() => Directory.Exists(created) && shell.Files.DisplayEntries.Any(item => item.Path == created), flush, "create folder");
        check(Directory.Exists(created), "Ctrl+Shift+N creates a real folder through a separate native naming dialog");

        Click(window, FileRow(window, created)); Named(window, "ExplorerFileList").Focus(); Press(window, Key.F2, physical: PhysicalKey.F2);
        await WaitForAsync(() => window.OwnedWindows.Any(child => child.Name == "ExplorerRenameDialog"), flush, "Rename dialog");
        dialog = window.OwnedWindows.Single(child => child.Name == "ExplorerRenameDialog");
        input = (TextBox)Named(dialog, "ExplorerRenameName"); input.Focus(); input.SelectAll(); dialog.KeyTextInput("Smoke renamed");
        Click(dialog, Named(dialog, "ExplorerNameAccept"));
        var renamed = Path.Combine(workspace, "Smoke renamed");
        await WaitForAsync(() => Directory.Exists(renamed) && !Directory.Exists(created) && shell.Files.DisplayEntries.Any(item => item.Path == renamed), flush, "rename folder");
        check(!Directory.Exists(created), "F2 renames the chosen folder on disk and refreshes the listing");
        Click(window, FileRow(window, renamed)); Named(window, "ExplorerFileList").Focus(); Press(window, Key.Delete, physical: PhysicalKey.Delete);
        await WaitForAsync(() => !Directory.Exists(renamed) && shell.Files.DisplayEntries.All(item => item.Path != renamed), flush, "delete selected folder");
        check(shell.Files.RestoreLastDeleted.CanExecute(null) && Directory.Exists(workspace), "Delete removes only the selection and exposes recoverable Nawa trash");
    }

    private static async Task CaptureLanguageThemeMatrixAsync(NawaApplication runtime, ShellViewModel shell,
        MainWindow window, string workspace, string notes, string output, Action<bool, string> check, Func<Task> flush)
    {
        foreach (var language in new[] { "en", "ja", "ar" })
        foreach (var theme in new[] { "light", "dark" })
        {
            window.Width = 1320; window.Height = 860;
            await runtime.InvokeAsync("settings.update", new() { ["language"] = language, ["theme"] = theme });
            await shell.RefreshPreferencesAsync();
            if (Application.Current is { } application) application.RequestedThemeVariant = theme == "dark" ? ThemeVariant.Dark : ThemeVariant.Light;
            await shell.Files.NavigateToFolderAsync(workspace); shell.Files.ViewMode = "details"; shell.Files.DetailsVisible = false; await flush();
            SelectRow(window, FileRow(window, notes)); Click(window, Named(window, "NawaExplorerDetailsToggle")); await flush();
            Capture(window, output, $"12-explorer-details-{language}-{theme}");
            CheckGeometry(window, check, language + " " + theme);
            check((window.FlowDirection == FlowDirection.RightToLeft) == (language == "ar"), $"Explorer {language} {theme} uses the expected reading direction");
            check(AutomationProperties.GetName(Named(window, "NawaExplorerNavHome")) == ExplorerCopy.Get(shell.Text, "home"), $"Explorer {language} navigation updates its visible/accessibility wording");
            check(RectInWindow(Named(window, "NawaHeaderBrand"), window).Left < 20, $"Explorer {language} keeps the native title-bar brand at the physical left");

            Click(window, Named(window, "NawaExplorerDetailsToggle")); Click(window, StatusViewButton(window, shell.Files, "icons")); await flush();
            check(shell.Files.IsIconsView && Named(window, "ExplorerFileList").GetVisualDescendants().OfType<WrapPanel>().Any(), $"Explorer {language} {theme} Large icons uses a native wrapping file grid");
            Capture(window, output, $"12-explorer-icons-{language}-{theme}");

            window.Width = 780; window.Height = 600; await flush();
            CheckGeometry(window, check, language + " " + theme + " compact");
            var navigation = Named(window, "NawaExplorerNavigation");
            check(navigation.Bounds.Width >= 180 && navigation.Bounds.Width <= 201 && Named(window, "NawaWorkspaceSurface").Bounds.Width >= 560 && Named(window, "NawaMainContent").Bounds.Width >= 180 && Named(window, "NawaChatSidebar").Bounds.Width >= 280,
                $"Explorer {language} {theme} compact navigation leaves a separate usable file viewport");
            Capture(window, output, $"13-explorer-compact-{language}-{theme}");
        }
        window.Width = 1320; window.Height = 860;
        await runtime.InvokeAsync("settings.update", new() { ["language"] = "en", ["theme"] = "light" }); await shell.RefreshPreferencesAsync();
        if (Application.Current is { } lightApplication) lightApplication.RequestedThemeVariant = ThemeVariant.Light;
        shell.Files.ViewMode = "details"; shell.Files.DetailsVisible = false; await flush();
    }

    private static void CheckGeometry(MainWindow window, Action<bool, string> check, string state)
    {
        var title = RectInWindow(Named(window, "NawaExplorerTitleBar"), window);
        var address = RectInWindow(Named(window, "NawaExplorerAddressRow"), window);
        var command = RectInWindow(Named(window, "NawaExplorerCommandBar"), window);
        var navigation = RectInWindow(Named(window, "NawaExplorerNavigation"), window);
        var content = RectInWindow(Named(window, "NawaMainContent"), window);
        var status = RectInWindow(Named(window, "NawaExplorerStatusBar"), window);
        check(title.Height >= 34 && title.Bottom <= address.Top + 1 && address.Bottom <= command.Top + 1 && command.Bottom <= content.Top + 1 && content.Bottom <= status.Top + 1,
            $"Explorer {state} orders tabs, address/search, commands, contents and status without overlap");
        check(HorizontalOverlap(navigation, content) <= 1 && Math.Abs(navigation.Top - content.Top) <= 1 && content.Width >= 180,
            $"Explorer {state} keeps the navigation pane beside the file/document viewport");
        check(HorizontalOverlap(RectInWindow(Named(window, "NawaExplorerBreadcrumbs"), window), RectInWindow(Named(window, "NawaExplorerSearch"), window)) <= 1,
            $"Explorer {state} keeps address and search fields separate");
        check(status.Height >= 20 && status.Bottom <= window.ClientSize.Height + 1 && content.Left >= -1 && content.Right <= window.ClientSize.Width + 1,
            $"Explorer {state} bounds its contents and status to the native window");
    }

    private static async Task NavigateAddressAsync(MainWindow window, ShellViewModel shell, string path, Func<Task> flush)
    {
        Named(window, "ExplorerFileList").Focus(); Press(window, Key.L, RawInputModifiers.Control, PhysicalKey.L); await flush();
        var input = (TextBox)Named(window, "NawaExplorerAddress");
        if (!input.IsVisible || !input.IsFocused) throw new InvalidOperationException("Ctrl+L did not focus the native address editor.");
        input.SelectAll(); window.KeyTextInput(path); Press(window, Key.Enter, physical: PhysicalKey.Enter);
        await WaitForAsync(() => shell.Files.CurrentDirectoryPath == path && !input.IsVisible, flush, "address navigation to " + path);
    }

    private static Button FolderTab(Window window, ShellViewModel shell, FileLocationTabViewModel tab) => window.GetVisualDescendants().OfType<Button>()
        .Single(button => ReferenceEquals(button.Command, shell.SelectFileTab) && ReferenceEquals(button.CommandParameter, tab));
    private static Button StatusViewButton(Window window, FilesViewModel files, string mode) => Named(window, "NawaExplorerStatusBar").GetVisualDescendants().OfType<Button>()
        .Single(button => ReferenceEquals(button.Command, files.SetViewMode) && Equals(button.CommandParameter, mode));
    private static ListBoxItem FileRow(Window window, string path) => Named(window, "ExplorerFileList").GetVisualDescendants().OfType<ListBoxItem>()
        .FirstOrDefault(item => item.DataContext is FileItem file && file.Path == path) ?? throw new InvalidOperationException("The native file row is missing: " + path);
    private static Control Named(Window window, string name) => window.GetVisualDescendants().OfType<Control>().FirstOrDefault(control => control.Name == name)
        ?? throw new InvalidOperationException("The native surface is missing: " + name);
    private static Rect RectInWindow(Control control, Window window)
    {
        var start = control.TranslatePoint(default, window) ?? throw new InvalidOperationException("Detached control: " + control.Name);
        var end = control.TranslatePoint(new Point(control.Bounds.Width, control.Bounds.Height), window) ?? throw new InvalidOperationException("Detached control: " + control.Name);
        // RTL introduces a horizontal reflection. Compare the physical bounds,
        // not an origin plus an untransformed positive logical width.
        return new Rect(Math.Min(start.X, end.X), Math.Min(start.Y, end.Y), Math.Abs(end.X - start.X), Math.Abs(end.Y - start.Y));
    }
    private static double HorizontalOverlap(Rect a, Rect b) => Math.Max(0, Math.Min(a.Right, b.Right) - Math.Max(a.Left, b.Left));
    private static Point ClickPoint(Window window, Control control)
    {
        if (!control.IsEffectivelyVisible || !control.IsEffectivelyEnabled || control.Bounds.Width <= 0 || control.Bounds.Height <= 0)
            throw new InvalidOperationException("The native click target is unavailable: " + control.Name);
        return control.TranslatePoint(new Point(Math.Min(control.Bounds.Width / 2, 80), control.Bounds.Height / 2), window)
            ?? throw new InvalidOperationException("The native click target is detached: " + control.Name);
    }
    private static void Click(Window window, Control control)
    {
        var point = ClickPoint(window, control); window.MouseMove(point); window.MouseDown(point, MouseButton.Left); window.MouseUp(point, MouseButton.Left);
    }
    private static void SelectRow(Window window, Control control)
    {
        var point = ClickPoint(window, control); window.MouseMove(point);
        window.MouseDown(point, MouseButton.Left, RawInputModifiers.Shift);
        window.MouseUp(point, MouseButton.Left, RawInputModifiers.Shift);
    }
    private static void DoubleClick(Window window, Control control)
    {
        var point = ClickPoint(window, control); window.MouseMove(point);
        window.MouseDown(point, MouseButton.Left); window.MouseUp(point, MouseButton.Left);
        window.MouseDown(point, MouseButton.Left); window.MouseUp(point, MouseButton.Left);
    }
    private static void Press(Window window, Key key, RawInputModifiers modifiers = RawInputModifiers.None, PhysicalKey physical = default)
    { window.KeyPress(key, modifiers, physical, null); window.KeyRelease(key, modifiers, physical, null); }
    private static async Task WaitForAsync(Func<bool> predicate, Func<Task> flush, string operation)
    {
        for (var attempt = 0; attempt < 120; attempt++) { await flush(); if (predicate()) return; }
        throw new TimeoutException("The native Explorer interaction did not finish: " + operation);
    }
    private static void Capture(Window window, string output, string name)
    {
        using var frame = window.CaptureRenderedFrame() ?? throw new InvalidOperationException("No native Explorer frame was captured.");
        frame.Save(Path.Combine(output, name + ".png"), Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
    }
}
