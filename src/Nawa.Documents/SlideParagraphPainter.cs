using System.Globalization;
using ProEdit.Documents;
using ProEdit.Layout;
using ProEdit.Rendering.Skia;
using SkiaSharp;
using SkiaSharp.HarfBuzz;

namespace Nawa.Documents;

/// <summary>Draws slide layout lines with script/font fallback and full visual bidi ordering.</summary>
internal static class SlideParagraphPainter
{
    private sealed record Piece(string Text, TextStyle Style, SKTypeface Typeface, int Level, float Advance, float BaselineOffset);

    internal static void Draw(SKCanvas canvas, Document document, DocumentLayout layout, ISkiaTypefaceFallbackResolver fonts)
    {
        var shapers = new Dictionary<SKTypeface, SKShaper>();
        SKShaper Shaper(SKTypeface face)
        {
            if (!shapers.TryGetValue(face, out var shaper)) shapers.Add(face, shaper = new SKShaper(face));
            return shaper;
        }
        try
        {
            foreach (var line in layout.Lines)
            {
                var levels = TextBidi.GetBidiSpans(line.TextSpan, line.IsRtl); var pieces = new List<Piece>(); var offset = 0;
                foreach (var run in line.Runs.OrderBy(run => run.X))
                {
                    var runEnd = offset + run.Length;
                    if (run.IsTab)
                    {
                        pieces.Add(new("", run.Style, fonts.ResolveTypeface(run.Style), levels.FirstOrDefault(span => span.Start <= offset && span.Start + span.Length > offset).Level, run.Width, run.BaselineOffset));
                    }
                    else
                    {
                        var first = pieces.Count;
                        foreach (var level in levels)
                        {
                            var start = Math.Max(offset, level.Start); var end = Math.Min(runEnd, level.Start + level.Length);
                            if (end <= start) continue;
                            var text = run.Text.Substring(start - offset, end - start);
                            foreach (var (value, face) in FontRuns(text, run.Style, fonts))
                            {
                                using var font = new SKFont(face, run.Style.FontSize);
                                var advance = Math.Abs(Shaper(face).Shape(value, font).Width);
                                pieces.Add(new(value, run.Style, face, level.Level, advance, run.BaselineOffset));
                            }
                        }
                        // ProEdit expands separate whitespace/CJK runs for justification.
                        // Keep those advances without stretching the glyph outlines.
                        if (pieces.Count == first + 1 && (run.Text.Length == 1 || string.IsNullOrWhiteSpace(run.Text)))
                            pieces[first] = pieces[first] with { Advance = run.Width };
                    }
                    offset = runEnd;
                }
                // Unicode L2 includes the lowest odd level even when the paragraph's
                // base direction is RTL. Stop at zero so an RTL sentence reverses its
                // visual runs while each embedded English run remains left-to-right.
                TextBidi.ReorderByLevels(pieces, piece => piece.Level, 0);
                var x = line.X; var actualWidth = pieces.Sum(piece => piece.Advance);
                var alignment = document.GetParagraph(line.ParagraphIndex).Properties.Alignment;
                if (alignment == ParagraphAlignment.Center) x += (line.Width - actualWidth) / 2;
                else if (alignment == ParagraphAlignment.Right) x += line.Width - actualWidth;
                foreach (var piece in pieces)
                {
                    if (piece.Text.Length > 0)
                    {
                        using var font = new SKFont(piece.Typeface, piece.Style.FontSize);
                        var color = piece.Style.Color;
                        using var paint = new SKPaint { IsAntialias = true, Color = new SKColor(color.R, color.G, color.B, color.A) };
                        var baseline = line.Y + line.Ascent - piece.BaselineOffset;
                        if (piece.Style.HighlightColor is { } highlight)
                        {
                            using var marker = new SKPaint { Color = new SKColor(highlight.R, highlight.G, highlight.B, highlight.A) };
                            canvas.DrawRect(x, line.Y, piece.Advance, line.LineHeight, marker);
                        }
                        canvas.DrawShapedText(Shaper(piece.Typeface), piece.Text, x, baseline, SKTextAlign.Left, font, paint);
                        if (piece.Style.Underline)
                        {
                            paint.StrokeWidth = Math.Max(1, font.Size / 18);
                            canvas.DrawLine(x, baseline + Math.Max(1.5f, font.Size / 12), x + piece.Advance, baseline + Math.Max(1.5f, font.Size / 12), paint);
                        }
                        if (piece.Style.Strikethrough)
                        {
                            paint.StrokeWidth = Math.Max(1, font.Size / 18); canvas.DrawLine(x, baseline - font.Size * .3f, x + piece.Advance, baseline - font.Size * .3f, paint);
                        }
                    }
                    x += piece.Advance;
                }
            }
        }
        finally { foreach (var shaper in shapers.Values) shaper.Dispose(); }
    }

    private static IEnumerable<(string Text, SKTypeface Typeface)> FontRuns(string text, TextStyle style, ISkiaTypefaceFallbackResolver fonts)
    {
        var primary = fonts.ResolveTypeface(style);
        if (primary.ContainsGlyphs(text)) { yield return (text, primary); yield break; }
        var elements = StringInfo.GetTextElementEnumerator(text); SKTypeface? current = null; var start = 0; var length = 0;
        while (elements.MoveNext())
        {
            var element = elements.GetTextElement();
            var face = primary.ContainsGlyphs(element) ? primary : fonts.ResolveFallbackTypeface(style, element.AsSpan()) ?? primary;
            if (current is not null && !ReferenceEquals(current, face))
            {
                yield return (text.Substring(start, length), current);
                start = elements.ElementIndex; length = 0;
            }
            current = face; length += element.Length;
        }
        if (current is not null) yield return (text.Substring(start, length), current);
    }
}
