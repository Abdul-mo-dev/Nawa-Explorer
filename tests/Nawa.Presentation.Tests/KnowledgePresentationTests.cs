using System.Text.Json.Nodes;
using Nawa.Core.Contracts;
using Nawa.Presentation.Infrastructure;
using Nawa.Presentation.Localization;
using Nawa.Presentation.Models;

namespace Nawa.Presentation.Tests;

public sealed class KnowledgePresentationTests
{
    [Fact]
    public async Task SelectedFileIndexAndSearchUseExactKnowledgeSelectionWithoutChangingChatAttachments()
    {
        await using var fixture = await Fixture.CreateAsync(); var first = fixture.File("first.txt"); var second = fixture.File("second.txt");
        fixture.Api.KnowledgeSources.Add(Source(first)); fixture.Api.KnowledgeSources.Add(Source(second));
        var vm = fixture.Shell.Knowledge; vm.SelectedWorkspace = new WorkspaceItem("workspace", "Workspace", System.IO.Path.GetDirectoryName(first)!); await vm.LoadAsync();
        vm.Sources[1].Selected = true; await vm.IndexSelected.ExecuteAsync();
        var request = fixture.Api.Calls.Last(call => call.Method == "knowledge.index").Arguments;
        Assert.Equal("workspace", request.Text("workspaceId")); Assert.Equal([second], request["paths"].Strings());
        vm.SearchSelected = true; vm.Query = "nebula"; await vm.Search.ExecuteAsync();
        Assert.Equal([second], fixture.Api.Calls.Last(call => call.Method == "knowledge.search").Arguments["paths"].Strings());
        Assert.Empty(fixture.Shell.Chat.Attachments);
        await vm.ApplyEventAsync(new NawaEvent("knowledge.progress", new JsonObject { ["workspaceId"] = "workspace", ["completed"] = 7, ["total"] = 12, ["path"] = second }));
        Assert.Contains("7", vm.Progress); Assert.Contains("12", vm.Progress);
    }
    [Fact]
    public async Task WorkspaceChangeClearsSelectionAndResultVerificationShowsChangedEvidence()
    {
        await using var fixture = await Fixture.CreateAsync(); var path = fixture.File("note.txt"); fixture.Api.KnowledgeSources.Add(Source(path));
        fixture.Api.KnowledgeHits.Add(new JsonObject { ["workspaceId"] = "workspace", ["path"] = path, ["sourceHash"] = "hash", ["profile"] = "profile", ["text"] = "nebula", ["citation"] = new JsonObject { ["pageNumber"] = 4, ["type"] = "ocr" } });
        var vm = fixture.Shell.Knowledge; vm.SelectedWorkspace = new("workspace", "Workspace", System.IO.Path.GetDirectoryName(path)!); await vm.LoadAsync(); vm.Sources[0].Selected = true; vm.Query = "nebula"; await vm.Search.ExecuteAsync();
        var hit = Assert.Single(vm.Results); Assert.Contains("4", hit.Citation); Assert.Contains("OCR", hit.Citation);
        fixture.Api.KnowledgeSources[0]!["status"] = "changed"; await vm.VerifyResult.ExecuteAsync(hit); Assert.Equal(fixture.Shell.Text["knowledgeChanged"], hit.Verification);
        vm.SelectedWorkspace = new("other", "Other", fixture.File("other")); Assert.Empty(vm.Results); Assert.False(vm.IndexSelected.CanExecute(null));
    }
    [Fact]
    public async Task BackendSettingsSaveProtectedKeyThroughDedicatedApiAndClearDraftAfterTest()
    {
        await using var fixture = await Fixture.CreateAsync(); var vm = fixture.Shell.Settings.Knowledge; await vm.LoadAsync();
        vm.Backend = "myagent"; vm.ServerUrl = "https://knowledge.example"; vm.AllowRemote = true; vm.ApiKey = "secret-key"; vm.OcrLanguage = "ja"; await vm.TestConnection.ExecuteAsync();
        Assert.Contains(fixture.Api.Calls, call => call.Method == "knowledge.configure" && call.Arguments.Text("apiKey") == "secret-key");
        Assert.DoesNotContain(fixture.Api.Calls.Where(call => call.Method == "settings.update"), call => call.Arguments.ToJsonString().Contains("secret-key", StringComparison.Ordinal));
        Assert.Empty(vm.ApiKey); Assert.True(vm.HasKey); Assert.False(vm.HasUnsavedChanges); Assert.Contains("2", vm.ConnectionStatus);
    }
    [Fact]
    public void KnowledgeCopyHasCompleteLanguageVariants()
    {
        foreach (var copy in KnowledgeCopy.Entries) { Assert.Equal(3, copy.Value.Length); Assert.All(copy.Value, value => Assert.False(string.IsNullOrWhiteSpace(value), copy.Key)); }
    }
    private static JsonObject Source(string path) => new() { ["workspaceId"] = "workspace", ["path"] = path, ["status"] = "indexed", ["chunks"] = 2, ["canOpen"] = true, ["sourceHash"] = "hash" };
}
