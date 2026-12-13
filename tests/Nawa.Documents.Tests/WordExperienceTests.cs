using ProEdit.Controls.Skia;
using ProEdit.Documents;
using ProEdit.Editing;
using ProEdit.Primitives;

namespace Nawa.Documents.Tests;

public sealed class WordExperienceTests
{
    [Theory]
    [InlineData("<p>日本語 العربية 🗂️</p>")]
    [InlineData("<table><tr><td><b>Bold</b></td></tr></table>")]
    public void WindowsHtmlClipboardUsesUtf8ByteOffsetsAndRoundTrips(string fragment)
    {
        var encoded = NativeWordExperience.WindowsClipboardHtml(fragment);
        Assert.StartsWith("Version:1.0\r\nStartHTML:", encoded);
        Assert.Equal(fragment, NativeWordExperience.ClipboardHtml(encoded));
        Assert.Contains(fragment, NativeWordExperience.ClipboardDocumentHtml(encoded));
        Assert.StartsWith("<html>", NativeWordExperience.ClipboardDocumentHtml(encoded));
    }

    [Fact]
    public async Task HtmlPasteRetainsRichRunsAndTablesAndRemainsOneUndoableEdit()
    {
        using var host = Host("Original"); var original = Text(host.Document);
        var content = NativeWordExperience.ImportClipboardHtml("<p><strong>Bold 日本語</strong> and <em>italic</em></p><table><tr><td>A</td><td>B</td></tr></table>");
        var imported = ClipboardDocumentConverter.ToDocument(content);
        Assert.Contains("Bold 日本語", Text(imported));
        Assert.Contains(imported.Blocks, b => b is TableBlock);
        Assert.Contains(NativeWordEditingActions.Paragraphs(imported).SelectMany(p => p.Inlines).OfType<RunInline>(), r => r.Style?.FontWeight == DocFontWeight.Bold);
        host.Services.GetRequired<IClipboardService>().SetContent(content);
        Assert.True(await host.CommandRouter.ExecuteAsync(EditorHomeCommandIds.Clipboard.PasteKeepSource));
        Assert.Contains("Bold 日本語", Text(host.Document));
        Assert.Contains(host.Document.Blocks, b => b is TableBlock);
        Assert.True(await host.CommandRouter.ExecuteAsync(EditorHomeCommandIds.Editing.Undo));
        Assert.Equal(original, Text(host.Document)); Assert.DoesNotContain(host.Document.Blocks, b => b is TableBlock);
    }

    [Fact]
    public void ClipboardHtmlDoesNotImportScriptsOrExternalImageResources()
    {
        var content = NativeWordExperience.ImportClipboardHtml("<p onclick='bad()'>Kept</p><script>discard</script><img src='file:///private/document.png'><iframe src='https://example.com'></iframe>");
        var document = ClipboardDocumentConverter.ToDocument(content);
        Assert.Contains("Kept", Text(document)); Assert.DoesNotContain("discard", Text(document));
        Assert.Empty(NativeWordEditingActions.Images(document));
    }

    [Theory]
    [InlineData("<p>Latin 日本語 العربية words</p>", "Latin 日本語 العربية words")]
    [InlineData("<p>Two   collapsed\n\tspaces</p>", "Two collapsed spaces")]
    [InlineData("<p><b>Bold 日本語</b> and <i>italic text</i></p>", "Bold 日本語 and italic text")]
    public void HtmlImportPreservesVisibleSpacesAcrossLanguageAndFormattingRuns(string html, string expected)
    {
        var imported = ClipboardDocumentConverter.ToDocument(NativeWordExperience.ImportClipboardHtml(html));
        Assert.Equal(expected, Text(imported));
        Assert.DoesNotContain("NawaClipboardSpace", Text(imported), StringComparison.Ordinal);
    }

    [Fact]
    public async Task PointFontSizeSurvivesNativeSaveAndReopen()
    {
        using var host = Host("Font size sample"); host.SelectAll();
        Assert.True(await host.CommandRouter.ExecuteAsync(EditorHomeCommandIds.Font.SizeSet, NativeWordExperience.PointsToDips(18)));
        var saved = NativeWordDocumentCodec.Load(NativeWordDocumentCodec.Save(host.Document));
        var run = NativeWordEditingActions.Paragraphs(saved).SelectMany(p => p.Inlines).OfType<RunInline>().First();
        Assert.Equal(18, NativeWordExperience.DipsToPoints(run.Style!.FontSize!.Value), 3);
    }

    [Fact]
    public async Task ListPresetsCreateRealNumberingAndUndoRestoresOriginalTextFormatting()
    {
        using var host = Host("One\nTwo"); host.SelectAll();
        NativeWordExperience.ApplyList(host, ListKind.Numbered, "%1)", ListNumberFormat.UpperLetter, start: 3);
        var definition = Assert.Single(host.Document.ListDefinitions).Value;
        Assert.Equal(ListNumberFormat.UpperLetter, definition.Levels[0].Format); Assert.Equal(3, definition.Levels[0].StartAt);
        Assert.All(host.Document.Blocks.OfType<ParagraphBlock>(), p => Assert.Equal(definition.Id, p.ListInfo?.ListId));
        var saved = NativeWordDocumentCodec.Load(NativeWordDocumentCodec.Save(host.Document)); Assert.NotEmpty(saved.ListDefinitions);
        Assert.True(await host.CommandRouter.ExecuteAsync(EditorHomeCommandIds.Editing.Undo)); Assert.All(host.Document.Blocks.OfType<ParagraphBlock>(), p => Assert.Null(p.ListInfo));
    }

    [Fact]
    public void RichStoryCloneRetainsRunsAndStylesWithoutMutatingOriginalHeader()
    {
        var document = new Document(); var paragraph = new ParagraphBlock();
        paragraph.Inlines.Add(new RunInline("Header 日本語", new TextStyleProperties { FontWeight = DocFontWeight.Bold, FontSize = 20 }));
        document.Header.Blocks.Add(paragraph); document.Header.IsDefined = true;
        var story = NativeWordExperience.CreateStoryDocument(document, document.Header.Blocks);
        var clone = Assert.IsType<ParagraphBlock>(Assert.Single(story.Blocks));
        Assert.Equal(DocFontWeight.Bold, Assert.IsType<RunInline>(Assert.Single(clone.Inlines)).Style!.FontWeight);
        clone.Inlines.Clear(); Assert.NotEmpty(paragraph.Inlines); Assert.True(document.Header.IsDefined);
        Assert.Empty(story.Header.Blocks);
    }

    [Fact]
    public void RichStoryResourceMergePreservesNotesCommentsAndCitationDefinitions()
    {
        var document = new Document(); var story = NativeWordExperience.CreateStoryDocument(document, []);
        story.Footnotes[7] = new FootnoteDefinition(7); story.Footnotes[7].Blocks.Add(new ParagraphBlock());
        story.Endnotes[8] = new EndnoteDefinition(8); story.Endnotes[8].Blocks.Add(new ParagraphBlock());
        story.Comments[9] = new CommentDefinition(9) { Author = "Editor", IsResolved = false };
        var comment = new ParagraphBlock(); comment.Inlines.Add(new RunInline("Review this header")); story.Comments[9].Blocks.Add(comment);
        story.CitationSources.Sources.Add(new CitationSource { Tag = "HeaderSource", SourceType = "Book" });
        NativeWordExperience.CopyStoryResources(story, document);
        Assert.Contains(7, document.Footnotes.Keys); Assert.Contains(8, document.Endnotes.Keys);
        Assert.Equal("Editor", document.Comments[9].Author); Assert.NotNull(document.CitationSources.FindByTag("HeaderSource"));
        story.Comments[9].Blocks.Clear(); Assert.NotEmpty(document.Comments[9].Blocks);
        Assert.Single(document.Footnotes[7].Blocks); Assert.Single(document.Endnotes[8].Blocks);
    }

    [Fact]
    public void PageGalleriesMatchReferenceOrderAndTwipDimensions()
    {
        Assert.Equal(new[] { "Letter", "Legal", "Executive", "A3", "A4", "A5", "B4 (JIS)", "B5 (JIS)", "Tabloid", "Statement", "Envelope #10", "Envelope DL", "Envelope C5" }, NativeWordPageLayout.Papers.Select(p => p.Name));
        Assert.Equal(new[] { "normal", "narrow", "moderate", "wide", "mirrored", "office2003" }, NativeWordPageLayout.MarginPresets.Select(p => p.Key));
        Assert.Equal(12240, NativeWordPageLayout.Papers[0].WidthTwips); Assert.Equal(15840, NativeWordPageLayout.Papers[0].HeightTwips);
        Assert.Equal(816, NativeWordPageLayout.TwipsToDips(12240)); Assert.True(NativeWordPageLayout.MarginPresets[4].Mirrored);
        Assert.Equal(1800, NativeWordPageLayout.MarginPresets[4].LeftTwips);
    }

    [Fact]
    public async Task PageSetupTargetsSelectedSectionAndRetainsOrientationAcrossPaperChanges()
    {
        using var host = Host("Section body");
        while (host.Document.Sections.Count < 2) host.Document.Sections.Add(new DocumentSection());
        host.Document.GetSection(0).Properties.PageWidth = 816; host.Document.GetSection(0).Properties.PageHeight = 1056;
        host.Document.GetSection(1).Properties.PageWidth = 816; host.Document.GetSection(1).Properties.PageHeight = 1056;
        NativeWordPageLayout.SetOrientation(host, 1, PageOrientation.Landscape);
        var a4 = NativeWordPageLayout.Papers.Single(p => p.Key == "a4");
        NativeWordPageLayout.SetPaper(host, 1, NativeWordPageLayout.TwipsToDips(a4.WidthTwips), NativeWordPageLayout.TwipsToDips(a4.HeightTwips));
        Assert.Equal(816, host.Document.GetSection(0).Properties.PageWidth);
        Assert.True(host.Document.GetSection(1).Properties.PageWidth > host.Document.GetSection(1).Properties.PageHeight);
        Assert.Equal(NativeWordPageLayout.TwipsToDips(a4.HeightTwips), host.Document.GetSection(1).Properties.PageWidth);
        await host.CommandRouter.ExecuteAsync(EditorHomeCommandIds.Editing.Undo);
        Assert.Equal(1056, host.Document.GetSection(1).Properties.PageWidth);
    }

    [Fact]
    public async Task ReferenceTablePresetAppliesPortableHeaderBandingAndHalfPointBorders()
    {
        using var host = Host("Table test");
        await host.CommandRouter.ExecuteAsync(EditorInsertCommandIds.Tables.InsertTable, new EditorTableInsertRequest(3, 2));
        var line = host.Layout.Lines.First(item => item.IsInTable);
        host.EditorSession.SetSelection(new(new(line.ParagraphIndex, 0), new(line.ParagraphIndex, 0)));
        NativeWordExperience.ApplyTablePreset(host, NativeWordExperience.TablePresets.Single(preset => preset.Name == "Blue Banded"));
        var saved = NativeWordDocumentCodec.Load(NativeWordDocumentCodec.Save(host.Document)); var table = saved.Blocks.OfType<TableBlock>().Single();
        Assert.Equal(OfficeThemePresets.Color("BDD7EE"), table.Rows[0].Cells[0].Properties.ShadingColor);
        Assert.Equal(OfficeThemePresets.Color("DDEBF7"), table.Rows[1].Cells[0].Properties.ShadingColor);
        Assert.Equal(OfficeThemePresets.Color("FFFFFF"), table.Rows[2].Cells[0].Properties.ShadingColor);
        Assert.Equal(.5, NativeWordExperience.DipsToPoints(table.Rows[0].Cells[0].Properties.Borders.Top!.Thickness), 2);
        await host.CommandRouter.ExecuteAsync(EditorHomeCommandIds.Editing.Undo);
        Assert.Null(host.Document.Blocks.OfType<TableBlock>().Single().Rows[0].Cells[0].Properties.ShadingColor);
    }
    private static ProEditDocumentHost Host(string text)
    {
        var document = new Document(); document.Blocks.Clear();
        foreach (var line in text.Split('\n')) { var p = new ParagraphBlock(); p.Inlines.Add(new RunInline(line)); document.Blocks.Add(p); }
        var host = new ProEditDocumentHost { IsReadOnly = false }; host.LoadDocument(document); NativeDocumentFonts.Apply(host); host.SetViewport(1100, 1400); return host;
    }
    private static string Text(Document document) => string.Join("\n", NativeWordEditingActions.Paragraphs(document).Select(p => string.Concat(p.Inlines.OfType<RunInline>().Select(r => r.GetText()))));
}
