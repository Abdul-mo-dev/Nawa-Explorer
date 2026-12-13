using System.Text;
using UglyToad.PdfPig.Content;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.DocumentLayoutAnalysis.TextExtractor;

namespace Nawa.Documents;

/// <summary>Readable content-order text measured in the page's unrotated coordinate axes.</summary>
internal static class PdfTextExtraction
{
    internal static string Read(Page page)
    {
        var rotation = page.Rotation.Value;
        if (rotation == 0) return ContentOrderTextExtractor.GetText(page);
        // PdfPig's horizontal extractor compares display Y for line breaks and X
        // for spaces. A /Rotate of 90 or 270 changes those axes, not the words.
        // Transform only the measurements: leave glyphs, ActualText, source order,
        // page metadata and original PDF bytes exactly as supplied by the parser.
        (double X, double Y) Logical(PdfPoint point) => rotation switch
        {
            90 => (-point.Y, point.X),
            180 => (-point.X, -point.Y),
            270 => (point.Y, -point.X),
            _ => (point.X, point.Y)
        };
        var output = new StringBuilder(); Letter? previous = null; Letter? previousText = null;
        foreach (var letter in page.Letters)
        {
            if (string.IsNullOrEmpty(letter.Value)) continue;
            var whitespace = string.IsNullOrWhiteSpace(letter.Value);
            var start = Logical(letter.StartBaseLine);
            var lineBreak = previousText is not null && Math.Abs(start.Y - Logical(previousText.StartBaseLine).Y) > Math.Max(1, Math.Min(Math.Abs(previousText.PointSize), Math.Abs(letter.PointSize)) * .9);
            if (whitespace)
            {
                if (!lineBreak && output.Length > 0 && !char.IsWhiteSpace(output[^1])) output.Append(' ');
                previous = letter; continue;
            }
            if (lineBreak)
            {
                while (output.Length > 0 && output[^1] == ' ') output.Length--;
                if (output.Length > 0 && output[^1] != '\n') output.Append('\n');
            }
            else if (previous is not null && output.Length > 0 && !char.IsWhiteSpace(output[^1]))
            {
                var end = Logical(previous.EndBaseLine);
                var minimumGap = Math.Max(.5, Math.Min(Math.Abs(previous.PointSize), Math.Abs(letter.PointSize)) * .2);
                if (start.X - end.X > minimumGap) output.Append(' ');
            }
            output.Append(letter.Value); previous = previousText = letter;
        }
        return output.ToString();
    }
}
