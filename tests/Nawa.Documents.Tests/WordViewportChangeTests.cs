using ProEdit.Controls.Skia;
using ProEdit.Documents;
using ProEdit.Editing;

namespace Nawa.Documents.Tests;

public sealed class WordViewportChangeTests
{
    [Fact]
    public async Task ViewportReflowKeepsEditVersionAndDirtyPagesWhileFormattingAndUndoRemainContentChanges()
    {
        using var host = Host(); var session = host.EditorSession;
        var version = session.DirtyVersion; var notifications = 0; var contentChanges = 0;
        session.Changed += (_, _) => { notifications++; if (((IEditorChangeInfo)session).LastChangeKind == EditorChangeKind.Content) contentChanges++; };
        foreach (var (width, height) in new[] { (640f, 480f), (1200f, 850f), (480f, 700f) })
        {
            host.SetViewport(width, height);
            Assert.Equal(version, session.DirtyVersion);
            Assert.Equal(EditorChangeKind.Selection, ((IEditorChangeInfo)session).LastChangeKind);
            Assert.Equal(Enumerable.Range(0, host.Layout.Pages.Count), session.DirtyPages);
            Assert.Equal("Visible document text 日本語 العربية", Text(host));
        }
        Assert.True(notifications >= 3); Assert.Equal(0, contentChanges);
        session.SetSelection(new(new(0, 0), new(0, 7))); version = session.DirtyVersion;
        Assert.True(await host.CommandRouter.ExecuteAsync(EditorHomeCommandIds.Font.BoldToggle));
        Assert.True(session.DirtyVersion > version); Assert.True(contentChanges > 0);
        Assert.True(host.Services.GetRequired<IFormattingState>().GetSnapshot().Bold.Value);
        version = session.DirtyVersion;
        Assert.True(await host.CommandRouter.ExecuteAsync(EditorHomeCommandIds.Editing.Undo));
        Assert.True(session.DirtyVersion > version); Assert.False(host.Services.GetRequired<IFormattingState>().GetSnapshot().Bold.Value);
        Assert.True(await host.CommandRouter.ExecuteAsync(EditorHomeCommandIds.Editing.Redo));
        Assert.True(host.Services.GetRequired<IFormattingState>().GetSnapshot().Bold.Value);
    }

    [Fact]
    public async Task RealEditFromViewportNotificationIsVersionedAndUndoable()
    {
        using var host = Host(); var session = host.EditorSession; var original = Text(host); var version = session.DirtyVersion;
        var invoked = false; var contentChange = false;
        session.Changed += (_, _) =>
        {
            if (((IEditorChangeInfo)session).LastChangeKind == EditorChangeKind.Content) { contentChange = true; return; }
            if (invoked) return;
            invoked = true; host.InsertText("Edited ");
        };
        host.SetViewport(650, 420);
        Assert.True(invoked); Assert.True(contentChange); Assert.True(session.DirtyVersion > version);
        Assert.Equal("Edited " + original, Text(host));
        Assert.True(await host.CommandRouter.ExecuteAsync(EditorHomeCommandIds.Editing.Undo));
        Assert.Equal(original, Text(host));
    }

    private static ProEditDocumentHost Host()
    {
        var document = new Document(); document.Blocks.Clear();
        var paragraph = new ParagraphBlock(); paragraph.Inlines.Add(new RunInline("Visible document text 日本語 العربية")); document.Blocks.Add(paragraph);
        var host = new ProEditDocumentHost { IsReadOnly = false }; host.LoadDocument(document); NativeDocumentFonts.Apply(host); host.SetViewport(1100, 1400); return host;
    }
    private static string Text(ProEditDocumentHost host) => string.Concat(host.Document.Blocks.OfType<ParagraphBlock>().SelectMany(paragraph => paragraph.Inlines).OfType<RunInline>().Select(run => run.Text.GetText()));
}
