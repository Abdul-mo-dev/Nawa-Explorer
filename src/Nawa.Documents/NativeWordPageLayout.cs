using ProEdit.Controls.Skia;
using ProEdit.Documents;

namespace Nawa.Documents;

/// <summary>Word page galleries use the same portrait twip values and ordering as Nawa Agent.</summary>
public static class NativeWordPageLayout
{
    public sealed record Paper(string Key, string Name, int WidthTwips, int HeightTwips);
    public sealed record Margins(string Key, string Name, int TopTwips, int RightTwips, int BottomTwips, int LeftTwips, bool Mirrored = false);
    public static IReadOnlyList<Paper> Papers { get; } = [
        new("letter", "Letter", 12240, 15840), new("legal", "Legal", 12240, 20160), new("executive", "Executive", 10440, 15120),
        new("a3", "A3", 16838, 23811), new("a4", "A4", 11906, 16838), new("a5", "A5", 8391, 11906),
        new("b4", "B4 (JIS)", 14572, 20639), new("b5", "B5 (JIS)", 10319, 14572), new("tabloid", "Tabloid", 15840, 24480),
        new("statement", "Statement", 7920, 12240), new("env10", "Envelope #10", 5940, 13680), new("envdl", "Envelope DL", 6237, 12474), new("envc5", "Envelope C5", 9185, 12983)];
    public static IReadOnlyList<Margins> MarginPresets { get; } = [
        new("normal", "Normal", 1440, 1440, 1440, 1440), new("narrow", "Narrow", 720, 720, 720, 720),
        new("moderate", "Moderate", 1440, 1080, 1440, 1080), new("wide", "Wide", 1440, 2880, 1440, 2880),
        new("mirrored", "Mirrored", 1440, 1440, 1440, 1800, true), new("office2003", "Office 2003 Default", 1440, 1800, 1440, 1800)];
    public static float TwipsToDips(int twips) => twips / 15f;
    public static int ActiveSection(ProEditDocumentHost host) => host.Layout.ParagraphSectionIndices.TryGetValue(host.EditorSession.Caret.ParagraphIndex, out var index) ? index : 0;
    public static void SetPaper(ProEditDocumentHost host, int section, float width, float height, bool allSections = false)
    {
        if (!float.IsFinite(width) || !float.IsFinite(height) || width is < 96 or > 2112 || height is < 96 or > 2112) throw new ArgumentOutOfRangeException(nameof(width), "Page dimensions must be between 1 and 22 inches.");
        NativeWordEditingActions.Run(host, session =>
        {
            IEnumerable<int> indices = allSections ? Enumerable.Range(0, session.Document.SectionCount) : [Math.Clamp(section, 0, session.Document.SectionCount - 1)];
            foreach (var index in indices)
            {
                var p = session.Document.GetSection(index).Properties;
                var landscape = p.Orientation == PageOrientation.Landscape || p.Orientation is null && p.PageWidth > p.PageHeight;
                p.PageWidth = landscape ? Math.Max(width, height) : Math.Min(width, height);
                p.PageHeight = landscape ? Math.Min(width, height) : Math.Max(width, height);
            }
        });
    }
    public static void SetMargins(ProEditDocumentHost host, int section, float top, float right, float bottom, float left, bool mirrored)
    {
        if (new[] { top, right, bottom, left }.Any(value => !float.IsFinite(value) || value < 0)) throw new ArgumentOutOfRangeException(nameof(top));
        NativeWordEditingActions.Run(host, session =>
        {
            var p = session.Document.GetSection(Math.Clamp(section, 0, session.Document.SectionCount - 1)).Properties;
            if (left + right >= (p.PageWidth ?? 816) - 12 || top + bottom >= (p.PageHeight ?? 1056) - 12) throw new ArgumentException("Margins must leave space for document content.");
            p.MarginTop = top; p.MarginRight = right; p.MarginBottom = bottom; p.MarginLeft = left; session.Document.MirrorMargins = mirrored;
        });
    }
    public static void SetOrientation(ProEditDocumentHost host, int section, PageOrientation orientation)
    {
        NativeWordEditingActions.Run(host, session =>
        {
            var p = session.Document.GetSection(Math.Clamp(section, 0, session.Document.SectionCount - 1)).Properties;
            var width = p.PageWidth ?? 816; var height = p.PageHeight ?? 1056; p.Orientation = orientation;
            p.PageWidth = orientation == PageOrientation.Landscape ? Math.Max(width, height) : Math.Min(width, height);
            p.PageHeight = orientation == PageOrientation.Landscape ? Math.Min(width, height) : Math.Max(width, height);
        });
    }
    public static void SetColumns(ProEditDocumentHost host, int section, int count, float gap, bool separator)
    {
        if (count is < 1 or > 12 || !float.IsFinite(gap) || gap < 0) throw new ArgumentOutOfRangeException(nameof(count));
        NativeWordEditingActions.Run(host, session =>
        {
            var p = session.Document.GetSection(Math.Clamp(section, 0, session.Document.SectionCount - 1)).Properties;
            if ((count - 1) * gap + count * 12 >= (p.PageWidth ?? 816) - (p.MarginLeft ?? 96) - (p.MarginRight ?? 96)) throw new ArgumentException("Columns and spacing must fit within the page margins.");
            p.ColumnCount = count; p.ColumnGap = gap; p.ColumnSeparator = separator; p.ColumnEqualWidth = true; p.ColumnWidths.Clear(); p.ColumnGaps.Clear();
        });
    }
}
