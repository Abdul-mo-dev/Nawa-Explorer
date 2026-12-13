using Nawa.Presentation.Infrastructure;
using Nawa.Presentation.Localization;
using Nawa.Presentation.Services;
using Nawa.Presentation.ViewModels;

namespace Nawa.Presentation.Tests;

public sealed class DocumentRecoveryPresentationTests : IDisposable
{
    private readonly string folder = Path.Combine(Path.GetTempPath(), "nawa-ui-recovery-" + Guid.NewGuid().ToString("N"));
    public DocumentRecoveryPresentationTests() => Directory.CreateDirectory(folder);
    public void Dispose() => Directory.Delete(folder, true);
    private string Recovery => Path.Combine(folder, "recovery");
    private static async Task<ShellViewModel> ShellAsync(TestApi api, TestInteraction? interaction = null)
    { var shell = new ShellViewModel(api, interaction ?? new(), new ImmediateDispatcher()); await shell.InitializeAsync(); await shell.StartRecoveryAsync(false); Assert.False(shell.HasError, shell.Error); return shell; }

    [Fact]
    public async Task UnsavedTextAndFormFieldsRecoverWithoutApplyingThemDuringCheckpoint()
    {
        var path = Path.Combine(folder, "note.md"); await File.WriteAllTextAsync(path, "Saved text");
        await using (var api = new TestApi(Recovery))
        await using (var shell = await ShellAsync(api))
        {
            var document = await shell.OpenDocumentAsync(path); document.Content = "Unapplied 日本語 العربية"; document.SetEditorDraft("add-heading", "Pending form"); await shell.CheckpointDocumentsAsync();
            Assert.Equal("Saved text", await File.ReadAllTextAsync(path)); Assert.DoesNotContain(api.Calls, call => call.Method == "documents.execute"); Assert.True(document.HasLocalDraft);
        }
        await using var recoveredApi = new TestApi(Recovery); await using var recovered = await ShellAsync(recoveredApi);
        var entry = Assert.Single(recovered.Recovery.Entries); entry.Selected = true; await recovered.Recovery.RestoreSelected.ExecuteAsync();
        Assert.Equal("Unapplied 日本語 العربية", recovered.SelectedDocument!.Content); Assert.Equal("Pending form", recovered.SelectedDocument.GetEditorDraft("add-heading")); Assert.True(recovered.SelectedDocument.IsDirty); Assert.Equal("Saved text", await File.ReadAllTextAsync(path));
    }
    [Fact]
    public async Task UnsavedCellsAndSlideNotesSurviveSeparateSessionRecovery()
    {
        var sheetPath = Path.Combine(folder, "cells.xlsx"); var slidesPath = Path.Combine(folder, "notes.pptx"); string slideId;
        await using (var api = new TestApi(Recovery))
        await using (var shell = await ShellAsync(api))
        {
            var sheet = (await shell.CreateDocumentAsync("sheets", sheetPath))!; sheet.SetCellDraft(sheet.Worksheets[0].Id, "B4", "=SUM(A1:A3)");
            var slides = (await shell.CreateDocumentAsync("slides", slidesPath))!; slideId = slides.Structure["slides"]![0]!.Text("id"); slides.StageOperation("slides.notes." + slideId, "set_slide_notes", new() { ["slideId"] = slideId, ["text"] = "Notes not yet applied" });
            await shell.CheckpointDocumentsAsync(); Assert.DoesNotContain(api.Calls, call => call.Method == "documents.execute");
        }
        await using var secondApi = new TestApi(Recovery); await using var second = await ShellAsync(secondApi); Assert.Equal(2, second.Recovery.Entries.Count);
        foreach (var entry in second.Recovery.Entries) entry.Selected = true; await second.Recovery.RestoreSelected.ExecuteAsync();
        var recoveredSheet = second.Documents.Single(item => item.Kind == "sheets"); Assert.Equal("=SUM(A1:A3)", recoveredSheet.Worksheets[0].Cells.Single(cell => cell.Id == "B4").Text);
        var recoveredSlides = second.Documents.Single(item => item.Kind == "slides"); Assert.Equal("Notes not yet applied", recoveredSlides.PendingOperation("slides.notes." + slideId).Text("text"));
    }
    [Fact]
    public async Task NormalReviewedShutdownDiscardsCheckpointAndKeepsOriginalFile()
    {
        var path = Path.Combine(folder, "closed.txt"); await File.WriteAllTextAsync(path, "Original"); var interaction = new TestInteraction();
        await using var api = new TestApi(Recovery); await using var shell = await ShellAsync(api, interaction); var document = await shell.OpenDocumentAsync(path); document.Content = "Unwanted draft"; await shell.CheckpointDocumentsAsync();
        await shell.Recovery.RefreshAsync(); Assert.Single(shell.Recovery.Entries); interaction.Decisions.Enqueue(SaveChangesDecision.Discard); Assert.True(await shell.CanCloseAsync());
        await shell.Recovery.RefreshAsync(); Assert.Empty(shell.Recovery.Entries); Assert.Equal("Original", await File.ReadAllTextAsync(path));
    }
    [Fact]
    public async Task ChangedOriginalRestoresToSaveAsPickerInsteadOfOverwritingIt()
    {
        var path = Path.Combine(folder, "changed.md"); await File.WriteAllTextAsync(path, "Original");
        await using (var api = new TestApi(Recovery))
        await using (var shell = await ShellAsync(api)) { var doc = await shell.OpenDocumentAsync(path); doc.Content = "Recovered draft"; await shell.CheckpointDocumentsAsync(); }
        await File.WriteAllTextAsync(path, "External version"); var dialogs = new TestInteraction { SavePath = Path.Combine(folder, "copy.md") };
        await using var restoredApi = new TestApi(Recovery); await using var restored = await ShellAsync(restoredApi, dialogs); var entry = Assert.Single(restored.Recovery.Entries); Assert.True(entry.RequiresSaveAs); entry.Selected = true; await restored.Recovery.RestoreSelected.ExecuteAsync();
        Assert.True(await restored.SelectedDocument!.SaveAsync()); Assert.Equal("External version", await File.ReadAllTextAsync(path)); Assert.Equal("Recovered draft", await File.ReadAllTextAsync(dialogs.SavePath));
    }
    [Fact]
    public void RecoveryCopyHasCompleteSupportedLanguages()
    { foreach (var copy in RecoveryCopy.Entries) { Assert.Equal(3, copy.Value.Length); Assert.All(copy.Value, value => Assert.False(string.IsNullOrWhiteSpace(value), copy.Key)); } }
}
