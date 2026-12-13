using System.ComponentModel;
using System.Text.Json.Nodes;
using Nawa.Presentation.Services;

namespace Nawa.Presentation.ViewModels;

public sealed partial class DocumentTabViewModel
{
    public async Task ExportMailMergeAsync(byte[] template, JsonArray recipients, bool separateDocuments, long expectedRevision, long expectedDraftGeneration, CancellationToken cancellationToken = default)
    {
        void Current() { if (Revision != expectedRevision || DraftGeneration != expectedDraftGeneration || IsClosing) throw new InvalidOperationException(Text["documentChangedDuringClose"]); }
        Current(); var extension = separateDocuments ? "zip" : "docx";
        var destination = await Dialogs.SaveFileAsync(new(Text["saveAs"], System.IO.Path.GetFileNameWithoutExtension(Title) + "-merged." + extension, Filters: [new(extension.ToUpperInvariant(), [extension])]), cancellationToken);
        if (destination is null) return;
        var overwrite = File.Exists(destination);
        if (overwrite && !await Dialogs.ConfirmAsync(Text["saveAs"], Text["replaceExistingFile"] + "\n" + destination, cancellationToken)) return;
        Current();
        using var snapshotCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        void Changed(object? sender, PropertyChangedEventArgs args)
        { if (Revision != expectedRevision || DraftGeneration != expectedDraftGeneration || IsClosing) snapshotCancellation.Cancel(); }
        PropertyChanged += Changed;
        try
        {
            Current();
            await CallAsync("documents.mailmerge.export", new() { ["id"] = Id, ["path"] = destination, ["mode"] = separateDocuments ? "archive" : "combined", ["templateBase64"] = Convert.ToBase64String(template), ["records"] = recipients.DeepClone(), ["expectedRevision"] = expectedRevision, ["overwrite"] = overwrite }, snapshotCancellation.Token);
            Shell.Notice = Text["saved"] + " · " + destination;
        }
        finally { PropertyChanged -= Changed; }
    }
}
