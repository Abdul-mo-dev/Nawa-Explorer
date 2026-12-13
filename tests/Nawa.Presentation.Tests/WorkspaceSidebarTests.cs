using System.Text.Json.Nodes;
using Nawa.Presentation.Infrastructure;
using Nawa.Presentation.Models;
using Nawa.Presentation.ViewModels;

namespace Nawa.Presentation.Tests;

public sealed class WorkspaceSidebarTests
{
    [Fact]
    public async Task SettingsOccupyMainContentAndPreserveDraftsAcrossOtherPages()
    {
        await using var fixture = await Fixture.CreateAsync();
        await fixture.Shell.OpenSettingsAsync();
        Assert.Same(fixture.Shell.Settings, fixture.Shell.CurrentPage);
        fixture.Shell.Settings.General.AgentInstructions = "Keep this unsaved";
        await fixture.Shell.NavigateAsync("agent"); await fixture.Shell.OpenSettingsAsync("models");
        await fixture.Shell.Settings.SelectSectionAsync("general");
        Assert.Equal("Keep this unsaved", fixture.Shell.Settings.General.AgentInstructions);
        Assert.True(fixture.Shell.Settings.General.HasUnsavedChanges);
    }
    [Fact]
    public async Task FileChatRetainsEditorAndOwnDraftWhenGeneralChatIsReopened()
    {
        await using var fixture = await Fixture.CreateAsync();
        var agent = fixture.Shell.Chat; agent.Draft = "General draft";
        var path = fixture.File("report.md"); await File.WriteAllTextAsync(path, "# Report");
        var document = await fixture.Shell.OpenDocumentAsync(path);
        var file = fixture.Shell.SidebarChat!; file.Draft = "Question about this file";
        Assert.Same(document, fixture.Shell.CurrentPage); Assert.Equal("file", file.Mode);
        await document.OpenFileChat.ExecuteAsync(); Assert.Same(file, fixture.Shell.SidebarChat);
        await fixture.Shell.NavigateAsync("agent");
        Assert.Same(agent, fixture.Shell.CurrentPage); Assert.Equal("General draft", agent.Draft);
        fixture.Shell.SelectedDocument = document;
        Assert.Equal("Question about this file", fixture.Shell.SidebarChat!.Draft);
        Assert.Same(document, fixture.Shell.CurrentPage);
    }
    [Fact]
    public async Task UnsavedSourceDocumentsKeepSeparateFileChatsWithoutClaimingFileSources()
    {
        await using var fixture = await Fixture.CreateAsync();
        await fixture.Shell.Files.NavigateToFolderAsync(fixture.Directory);
        var first = await fixture.Shell.OpenSourceDraftAsync("html", "<h1>First response</h1>", "First response.html");
        var firstChat = fixture.Shell.FileChatFor(first); firstChat.Draft = "First question";
        var second = await fixture.Shell.OpenSourceDraftAsync("html", "<h1>Second response</h1>", "Second response.html");
        var secondChat = fixture.Shell.FileChatFor(second); secondChat.Draft = "Second question";
        Assert.NotEqual(first.Id, second.Id); Assert.NotSame(firstChat, secondChat);
        Assert.Empty(first.Path); Assert.Empty(second.Path); Assert.True(first.IsDirty); Assert.True(second.IsDirty);
        Assert.Equal("First response.html", first.Title); Assert.Equal("<h1>Second response</h1>", second.Content);
        Assert.Equal(first.Id, firstChat.DocumentId); Assert.Equal(second.Id, secondChat.DocumentId);
        Assert.Empty(firstChat.FilePath); Assert.Empty(secondChat.FilePath); Assert.Empty(firstChat.Attachments); Assert.Empty(secondChat.Attachments);
        Assert.Equal(fixture.Directory, firstChat.WorkingDirectory); Assert.Equal(0, fixture.Shell.Files.SelectedSourceCount);
        fixture.Shell.SelectChat(firstChat);
        Assert.Same(first, fixture.Shell.SelectedDocument); Assert.Same(firstChat, fixture.Shell.SidebarChat);
        var replacement = fixture.Shell.NewConversationFor(secondChat);
        Assert.Same(second, fixture.Shell.SelectedDocument); Assert.NotSame(firstChat, replacement); Assert.NotSame(secondChat, replacement);
        Assert.Equal(second.Id, replacement.DocumentId); Assert.Equal("First question", firstChat.Draft); Assert.Equal("Second question", secondChat.Draft);
        Assert.Empty(Directory.EnumerateFileSystemEntries(fixture.Directory));
        Assert.DoesNotContain(fixture.Api.Calls, call => call.Method == "documents.new");
        fixture.Dialogs.SavePath = fixture.File("Saved response.html");
        Assert.True(await first.SaveAsync());
        Assert.Equal(fixture.Dialogs.SavePath, first.Path); Assert.Same(firstChat, fixture.Shell.FileChatFor(first));
        Assert.Equal(first.Path, firstChat.FilePath); Assert.Equal("First question", firstChat.Draft);
    }
    [Fact]
    public async Task EditorAutoSaveWaitsForIdleAndSelectionChatDoesNotReplaceWholeFileScope()
    {
        await using var fixture = await Fixture.CreateAsync();
        var path = fixture.File("autosave.md"); await File.WriteAllTextAsync(path, "# Before");
        var document = await fixture.Shell.OpenDocumentAsync(path); document.Content = "# After";
        await document.SetAutoSaveEnabledAsync(true);
        var now = DateTimeOffset.UtcNow;
        Assert.False(await document.AutoSaveIfDueAsync(now));
        Assert.False(await document.AutoSaveIfDueAsync(now.AddSeconds(1)));
        Assert.True(await document.AutoSaveIfDueAsync(now.AddMinutes(2)));
        Assert.False(document.HasLocalDraft);
        var scoped = fixture.Shell.ShowFileChat(document, true);
        scoped.SetCapturedSelection(new() { ["documentId"] = document.Id, ["kind"] = "markdown", ["revision"] = document.Revision, ["draftGeneration"] = document.DraftGeneration, ["scope"] = "text", ["start"] = 0, ["length"] = 3, ["text"] = "# A" });
        scoped.Draft = "Preserve my selection question";
        await document.OpenFileChat.ExecuteAsync();
        Assert.NotSame(scoped, fixture.Shell.SidebarChat); Assert.False(fixture.Shell.SidebarChat!.IsSelectionOnly);
        Assert.Equal("Preserve my selection question", scoped.Draft);
    }
    [Fact]
    public async Task MarkdownLinksUseTheClosestRegisteredDirectoryIncludingFilesystemRoots()
    {
        await using var fixture = await Fixture.CreateAsync();
        var path = fixture.File("nested/report.md");
        var document = new DocumentTabViewModel(fixture.Shell, new() { ["id"] = "link-context", ["path"] = path, ["kind"] = "markdown" });
        Assert.Equal(Path.GetDirectoryName(path), document.MarkdownWorkspaceRoot);
        var filesystemRoot = Path.GetPathRoot(fixture.Directory)!;
        fixture.Shell.Workspaces.Add(new("filesystem", "Filesystem", filesystemRoot));
        Assert.Equal(filesystemRoot, document.MarkdownWorkspaceRoot);
        fixture.Shell.Workspaces.Add(new("project", "Project", fixture.Directory));
        Assert.Equal(fixture.Directory, document.MarkdownWorkspaceRoot);
        fixture.Shell.Workspaces.Add(new("nested", "Nested", fixture.File("nested")));
        Assert.Equal(fixture.File("nested"), document.MarkdownWorkspaceRoot);
        var sibling = new DocumentTabViewModel(fixture.Shell, new() { ["id"] = "sibling-context", ["path"] = fixture.File("nested-other/report.md"), ["kind"] = "markdown" });
        Assert.Equal(fixture.Directory, sibling.MarkdownWorkspaceRoot);
    }
    [Fact]
    public async Task SourceCheckboxDoesNotSelectOpenOrReplaceFileOperationTarget()
    {
        await using var fixture = await Fixture.CreateAsync();
        var root = new WorkspaceItem("root", "Root", fixture.Directory); fixture.Shell.Workspaces.Add(root);
        fixture.Shell.SelectBrowseWorkspace(root);
        var a = new FileItem("a.csv", fixture.File("a.csv"), false, "sheets", 10, "");
        var b = new FileItem("b.txt", fixture.File("b.txt"), false, "text", 10, "");
        fixture.Shell.Files.SelectedEntry = b;
        var workspace = fixture.Shell.WorkspaceChatForCurrentFolder();
        fixture.Shell.Files.SourceFor(a).IsIncluded = true;
        Assert.Same(b, fixture.Shell.Files.SelectedEntry); Assert.Empty(fixture.Shell.Documents);
        Assert.Equal(new[] { a.Path }, workspace.Attachments); Assert.Equal(1, fixture.Shell.Files.SelectedSourceCount);
        fixture.Shell.Files.SourceFor(a).IsIncluded = false; Assert.Empty(workspace.Attachments);
    }
    [Fact]
    public async Task SidebarWidthAndNavigationCollapsePersistWithoutChangingChatScope()
    {
        await using var fixture = await Fixture.CreateAsync(); var chat = fixture.Shell.Chat;
        chat.Draft = "Stay here";
        await fixture.Shell.ToggleNavigationAsync(); await fixture.Shell.SaveChatSidebarWidthAsync(480);
        await fixture.Shell.RefreshPreferencesAsync();
        Assert.True(fixture.Shell.IsNavigationCollapsed); Assert.Equal(480, fixture.Shell.ChatSidebarWidth);
        Assert.Same(chat, fixture.Shell.Chat); Assert.Equal("Stay here", chat.Draft);
    }
    [Fact]
    public async Task UnsentDraftRestoresModelSourcesAndModeAfterNewShell()
    {
        await using var api = new TestApi(); var interaction = new TestInteraction();
        string id;
        await using (var shell = new ShellViewModel(api, interaction, new ImmediateDispatcher()))
        {
            await shell.InitializeAsync(); var chat = shell.CreateChat("workspace", "root");
            chat.Draft = "Unsent 日本語 العربية"; chat.ModelId = "chat"; chat.Attachments.Add("/tmp/selected.csv"); chat.Reasoning = "high";
            await chat.FlushDraftAsync(); id = chat.DraftId;
        }
        await using var restored = new ShellViewModel(api, interaction, new ImmediateDispatcher()); await restored.InitializeAsync();
        var result = restored.ChatSessions.Single(session => session.DraftId == id);
        Assert.Equal("Unsent 日本語 العربية", result.Draft); Assert.Equal("workspace", result.Mode); Assert.Equal("chat", result.ModelId); Assert.Equal("high", result.Reasoning);
        Assert.Equal(new[] { "/tmp/selected.csv" }, result.Attachments);
    }
    [Fact]
    public async Task LoadingRestoredHistoryKeepsComposerEditsMadeDuringTheRequest()
    {
        await using var fixture = await Fixture.CreateAsync();
        var id = fixture.Api.AddConversation("agent", new() { ["agentOptions"] = new JsonObject { ["reasoning"] = "low" } });
        var saved = (await fixture.Api.InvokeAsync("drafts.save", new() { ["id"] = "resume-me", ["expectedRevision"] = 0, ["state"] = new JsonObject { ["conversationId"] = id, ["mode"] = "agent", ["text"] = "Saved text", ["modelId"] = "old-model", ["options"] = new JsonObject { ["reasoning"] = "medium" } } }))!.AsObject();
        var chat = new ChatSessionViewModel(fixture.Shell); chat.RestoreDraft(saved); fixture.Shell.ChatSessions.Add(chat);
        var requested = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        fixture.Api.BeforeCall = async (method, _) => { if (method == "conversations.get") { requested.TrySetResult(); await release.Task; } };
        var loading = chat.EnsureRestoredHistoryAsync(); await requested.Task;
        chat.Draft = "New typing during load"; chat.ModelId = "chat"; chat.Reasoning = "high"; chat.WorkingDirectory = fixture.Directory; chat.Attachments.Add(fixture.File("next.csv"));
        release.SetResult(); await loading;
        Assert.Equal("New typing during load", chat.Draft); Assert.Equal("chat", chat.ModelId); Assert.Equal("high", chat.Reasoning);
        Assert.Equal(fixture.Directory, chat.WorkingDirectory); Assert.Equal(new[] { fixture.File("next.csv") }, chat.Attachments);
    }
    [Fact]
    public async Task HistoryShowsFreshDraftAndDeletionCannotBeUndoneByLateAutosave()
    {
        await using var fixture = await Fixture.CreateAsync(); var chat = fixture.Shell.Chat;
        chat.Draft = "Draft visible immediately"; await fixture.Shell.History.LoadAsync();
        var item = Assert.Single(fixture.Shell.History.Items); Assert.Equal(chat.DraftId, item.Data.Text("draftId"));
        fixture.Shell.History.Selected = item; await fixture.Shell.History.Delete.ExecuteAsync();
        chat.Draft = "Late editor callback"; await chat.FlushDraftAsync();
        Assert.DoesNotContain(chat, fixture.Shell.ChatSessions);
        Assert.Empty((await fixture.Api.InvokeAsync("drafts.list")).Objects());
        Assert.Empty(fixture.Shell.History.Items);
    }
    [Fact]
    public async Task SourceReadinessUsesBackendStateAndServicesFailIndependently()
    {
        await using var fixture = await Fixture.CreateAsync();
        fixture.Shell.Workspaces.Add(new("root", "Root", fixture.Directory));
        var table = new FileItem("data.csv", fixture.File("data.csv"), false, "sheets", 10, "");
        fixture.Shell.Files.Entries.Add(table);
        var state = fixture.Shell.Files.SourceFor(table);
        await fixture.Shell.Files.RefreshSourceStatusAsync();
        Assert.Equal("not-indexed", state.SearchStatus); Assert.Equal("not-prepared", state.AnalysisStatus);
        fixture.Api.KnowledgeSources.Add(new JsonObject { ["workspaceId"] = "root", ["path"] = table.Path, ["status"] = "indexed", ["sourceHash"] = "snapshot", ["metadata"] = new JsonObject { ["warnings"] = new JsonArray("One image could not be extracted") } });
        fixture.Api.AnalyticsSources.Add(new JsonObject { ["path"] = table.Path, ["name"] = "data", ["status"] = "changed", ["rows"] = 5 });
        await fixture.Shell.Files.RefreshSourceStatusAsync();
        Assert.Equal("indexed", state.SearchStatus); Assert.Contains("image", state.SearchDetail); Assert.Equal("library", state.SearchIcon); Assert.True(state.HasIndexAdvisory);
        Assert.Equal("changed", state.AnalysisStatus);
        fixture.Api.BeforeCall = (method, _) => method == "knowledge.status" ? Task.FromException(new IOException("Index unavailable")) : Task.CompletedTask;
        await fixture.Shell.Files.RefreshSourceStatusAsync();
        Assert.Equal("unknown", state.SearchStatus); Assert.Contains("Index unavailable", state.SearchDetail); Assert.Equal("changed", state.AnalysisStatus);
    }
    [Fact]
    public async Task OpeningWorkspaceHistoryKeepsItsScopeUntilFolderNavigation()
    {
        await using var fixture = await Fixture.CreateAsync();
        var a = new WorkspaceItem("a", "A", fixture.Directory); var b = new WorkspaceItem("b", "B", fixture.File("other"));
        fixture.Shell.Workspaces.Add(a); fixture.Shell.Workspaces.Add(b);
        Directory.CreateDirectory(b.Path); Directory.CreateDirectory(fixture.File("subfolder"));
        await fixture.Shell.Files.NavigateToFolderAsync(a.Path);
        var first = fixture.Shell.WorkspaceChatForCurrentFolder(); first.Draft = "A draft";
        var selected = fixture.Shell.CreateChat("workspace", b.Id); selected.Draft = "B history draft";
        Assert.Same(selected, fixture.Shell.SidebarChat); Assert.Equal(b.Path, selected.WorkingDirectory);
        await fixture.Shell.Files.NavigateToFolderAsync(fixture.File("subfolder"));
        var child = fixture.Shell.SidebarChat!; Assert.NotSame(first, child); Assert.NotSame(selected, child); Assert.Equal(fixture.File("subfolder"), child.WorkingDirectory);
        child.Draft = "Child folder draft";
        await fixture.Shell.Files.NavigateToFolderAsync(a.Path);
        Assert.Same(first, fixture.Shell.SidebarChat); Assert.Equal("A draft", first.Draft); Assert.Equal("B history draft", selected.Draft);
        await fixture.Shell.Files.NavigateToFolderAsync(fixture.File("subfolder"));
        Assert.Same(child, fixture.Shell.SidebarChat); Assert.Equal("Child folder draft", child.Draft);
        fixture.Shell.SwitchChatMode("agent", first); Assert.Equal("agent", fixture.Shell.SelectedPageKey);
    }
    [Fact]
    public async Task OpenedUnregisteredFolderCanSendItsSelectedFilesWithoutPinning()
    {
        await using var fixture = await Fixture.CreateAsync();
        var directory = fixture.File("unregistered"); Directory.CreateDirectory(directory);
        var file = Path.Combine(directory, "note.txt"); await File.WriteAllTextAsync(file, "Selected context");
        await fixture.Shell.Files.NavigateToFolderAsync(directory);
        var chat = fixture.Shell.WorkspaceChatForCurrentFolder(); chat.ModelId = "chat"; chat.Draft = "Read this selected source";
        fixture.Shell.Files.SourceFor(new("note.txt", file, false, "text", 16, "")).IsIncluded = true;
        Assert.Empty(chat.WorkspaceId); Assert.Equal(directory, chat.WorkingDirectory);
        await chat.SendAsync();
        var sent = fixture.Api.Calls.Single(call => call.Method == "chat.send").Arguments;
        Assert.Equal(directory, sent.Text("workspacePath")); Assert.Null(sent["workspaceId"]);
        Assert.Equal(file, sent["attachments"]![0]!.Text("path")); Assert.Empty(chat.Attachments);
    }
    [Fact]
    public async Task HistoricalFolderWithoutADraftRestoresItsLastActualWorkingDirectory()
    {
        await using var fixture = await Fixture.CreateAsync();
        fixture.Shell.Workspaces.Add(new("root", "Root", fixture.Directory));
        var directory = fixture.File("previous-subfolder"); Directory.CreateDirectory(directory);
        var id = fixture.Api.AddConversation("workspace");
        await fixture.Api.InvokeAsync("conversations.update", new() { ["id"] = id, ["patch"] = new JsonObject
        {
            ["workspaceId"] = "root", ["messages"] = new JsonArray(new JsonObject { ["id"] = "previous-request", ["role"] = "user", ["content"] = "Previous question",
                ["metadata"] = new JsonObject { ["modelId"] = "chat", ["workspacePath"] = directory, ["taskContext"] = new JsonObject { ["cwd"] = directory } } })
        } });
        await fixture.Shell.OpenConversationAsync(id);
        Assert.Equal(directory, fixture.Shell.SidebarChat!.WorkingDirectory);
        Assert.Equal("chat", fixture.Shell.SidebarChat.ModelId);
        await fixture.Shell.History.LoadAsync();
        Assert.Contains(directory, fixture.Shell.History.Details(Assert.Single(fixture.Shell.History.Items)));
    }
    [Fact]
    public async Task LocalAndRemoteModelDraftsKeepIndependentDirtyState()
    {
        await using var fixture = await Fixture.CreateAsync(); var models = fixture.Shell.Settings.Models;
        await fixture.Shell.OpenSettingsAsync("models"); await models.AddModel.ExecuteAsync();
        await models.LocalManager.AddProfile.ExecuteAsync(); models.LocalManager.Name = "Local draft";
        Assert.True(models.HasUnsavedChanges); Assert.True(fixture.Shell.Settings.HasUnsavedChanges);
        models.Name = "Remote draft"; await models.LocalManager.DiscardAsync();
        Assert.True(models.HasUnsavedChanges); Assert.False(models.LocalManager.HasUnsavedChanges);
        await models.DiscardAsync(); Assert.False(models.HasUnsavedChanges); Assert.False(fixture.Shell.Settings.HasUnsavedChanges);
    }
}
