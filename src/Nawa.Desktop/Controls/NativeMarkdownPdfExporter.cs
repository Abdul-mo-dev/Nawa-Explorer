using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Controls.Documents;
using Avalonia.Skia.Helpers;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MarkView.Avalonia;
using MarkView.Avalonia.Rendering.Inlines;
using SkiaSharp;

namespace Nawa.Desktop.Controls;

/// <summary>
/// Paginates the real native Markdown presenter, including math, diagrams and local images.
/// Replays the actual native glyphs and vector drawing commands into PDF. Only source
/// raster images and controls that intrinsically rasterize remain images; text is selectable.
/// </summary>
public static class NativeMarkdownPdfExporter
{
    private const double PageWidth = 793.7066667, PageHeight = 1122.52, Margin = 40;
    private const int MaximumPages = 100, MaximumBytes = 64 * 1024 * 1024;

    public static async Task<byte[]> ExportAsync(string source, Uri? documentUri, bool allowRemoteImages, Window? owner = null, CancellationToken cancellationToken = default)
    {
        Dispatcher.UIThread.VerifyAccess();
        if (source.Length > 2_000_000) throw new InvalidDataException("Markdown visual PDF export is limited to two million source characters.");
        cancellationToken.ThrowIfCancellationRequested();
        var presenter = new MarkdownPresenter { Text = source, DocumentBaseUri = documentUri, AllowRemoteImages = allowRemoteImages, Width = PageWidth - 2 * Margin, Foreground = Brushes.Black };
        if (presenter.Content is MarkdownViewer viewer)
        {
            // Export needs the complete final document, including images outside the first viewport.
            // This viewer receives one Markdown value and never enters a BeginStreaming session.
            viewer.IsLazyRenderingEnabled = false; viewer.IsVirtualizationEnabled = false;
            viewer.ShowCodeBlockCopyButton = false;
        }
        var viewport = new Canvas { ClipToBounds = true, VerticalAlignment = VerticalAlignment.Top, Width = PageWidth - 2 * Margin, Height = PageHeight - 2 * Margin };
        viewport.Children.Add(presenter);
        var paper = new Border { Background = Brushes.White, Padding = new(Margin), Child = viewport, Width = PageWidth, Height = PageHeight };
        // A real visual tree is needed for native font shaping, Mermaid async rendering and theme resources.
        // Rendering the paper visual excludes the host's zero opacity and never flashes a temporary window.
        var host = new Window
        {
            Content = paper, Width = PageWidth, Height = PageHeight, ShowActivated = false, ShowInTaskbar = false,
            CanResize = false, WindowDecorations = WindowDecorations.None, Opacity = 0,
            Position = new(-32000, -32000), RequestedThemeVariant = ThemeVariant.Light
        };
        try
        {
            if (owner is null) host.Show(); else host.Show(owner);
            await WaitForLayoutAsync(host, presenter, cancellationToken);
            var height = Math.Max(1, presenter.Bounds.Height);
            if (!double.IsFinite(height) || height > MaximumPages * (PageHeight - Margin * 2)) throw new InvalidDataException("Markdown visual PDF export supports up to 100 A4 pages.");
            var ranges = ProtectedRanges(presenter);
            var pages = Paginate(height, PageHeight - 2 * Margin, ranges);
            using var output = new MemoryStream();
            using (var pdf = SKDocument.CreatePdf(output))
            {
                foreach (var slice in pages)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    viewport.Height = slice.Height;
                    Canvas.SetTop(presenter, -slice.Top); host.UpdateLayout();
                    // Record the real native visual tree at its layout size. Drawing the
                    // picture onto a scaled PDF canvas preserves glyphs, paths, clipping,
                    // syntax colors and diagrams instead of flattening the entire page.
                    using var recorder = new SKPictureRecorder();
                    var recorded = recorder.BeginRecording(new SKRect(0, 0, (float)PageWidth, (float)PageHeight));
                    await DrawingContextHelper.RenderAsync(recorded, paper);
                    using var picture = recorder.EndRecording();
                    var canvas = pdf.BeginPage(595.28f, 841.89f); canvas.Clear(SKColors.White);
                    canvas.Scale(.75f); canvas.DrawPicture(picture);
                    AddLinkAnnotations(canvas, presenter, paper, slice.Height);
                    pdf.EndPage();
                    if (output.Length > MaximumBytes) throw new InvalidDataException("The Markdown visual PDF exceeds 64 MB.");
                    await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background, cancellationToken);
                }
                pdf.Close();
            }
            cancellationToken.ThrowIfCancellationRequested();
            if (output.Length > MaximumBytes) throw new InvalidDataException("The Markdown visual PDF exceeds 64 MB.");
            return output.ToArray();
        }
        finally { host.Content = null; host.Close(); }
    }

    private static void AddLinkAnnotations(SKCanvas canvas, MarkdownPresenter presenter, Visual paper, double sliceHeight)
    {
        var contentClip = new Rect(Margin, Margin, PageWidth - 2 * Margin, sliceHeight);
        foreach (var text in presenter.GetVisualDescendants().OfType<TextBlock>())
        {
            if (text.Inlines is null || text.TranslatePoint(default, paper) is not { } origin) continue;
            foreach (var (link, start, length) in Links(text.Inlines, 0))
            {
                var uri = link.NavigateUri;
                // External URI annotations never disclose a machine-local source path.
                if (uri is not { IsAbsoluteUri: true } || uri.Scheme is not ("https" or "http" or "mailto")) continue;
                foreach (var bounds in text.TextLayout.HitTestTextRange(start, length))
                {
                    var rect = bounds.Translate(origin + new Vector(text.Padding.Left, text.Padding.Top)).Intersect(contentClip);
                    if (rect.Width > 0 && rect.Height > 0)
                        canvas.DrawUrlAnnotation(new SKRect((float)rect.Left, (float)rect.Top, (float)rect.Right, (float)rect.Bottom), uri.AbsoluteUri);
                }
            }
        }
    }

    private static IEnumerable<(MarkdownHyperlink Link, int Start, int Length)> Links(InlineCollection inlines, int offset)
    {
        foreach (var inline in inlines)
        {
            var length = InlineLength(inline);
            if (inline is MarkdownHyperlink link && length > 0) yield return (link, offset, length);
            else if (inline is Span span)
                foreach (var nested in Links(span.Inlines, offset)) yield return nested;
            offset += length;
        }
    }
    private static int InlineLength(Inline inline) => inline switch
    {
        Run run => run.Text?.Length ?? 0,
        Span span => span.Inlines.Sum(InlineLength),
        LineBreak => Environment.NewLine.Length,
        _ => 1
    };

    private static async Task WaitForLayoutAsync(Window host, MarkdownPresenter presenter, CancellationToken cancellationToken)
    {
        var watch = Stopwatch.StartNew(); double previousHeight = -1; var stable = 0;
        while (watch.Elapsed < TimeSpan.FromSeconds(30))
        {
            cancellationToken.ThrowIfCancellationRequested();
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background, cancellationToken);
            host.UpdateLayout();
            var visuals = presenter.GetVisualDescendants().OfType<Control>().ToArray();
            if (visuals.Any(control => control.Classes.Contains("markdown-mermaid-fallback")))
                throw new InvalidDataException("A Mermaid diagram could not be rendered. Correct its syntax in Source before exporting the visual PDF.");
            var images = visuals.OfType<Image>().ToArray();
            var ready = visuals.Length > 0 && images.All(image => image.Source is not null);
            var height = presenter.Bounds.Height;
            if (ready && height > 0 && Math.Abs(previousHeight - height) < .05) stable++; else stable = 0;
            previousHeight = height;
            // Multiple settled layouts also cover deferred math and syntax-highlighting updates.
            if (stable >= 5) return;
            await Task.Delay(50, cancellationToken);
        }
        throw new TimeoutException("Markdown preview images or diagrams did not finish loading. Check the asset references and remote-content setting before exporting.");
    }

    private static List<(double Top, double Height)> ProtectedRanges(MarkdownPresenter presenter)
    {
        var result = new List<(double Top, double Height)>();
        foreach (var control in presenter.GetVisualDescendants().OfType<Control>())
        {
            var position = control.TranslatePoint(default, presenter); if (position is null) continue;
            if (control is Image && control.Bounds.Height > 0) result.Add((position.Value.Y, control.Bounds.Height));
            else if (control is TextBlock text)
            {
                var y = position.Value.Y + text.Padding.Top;
                foreach (var line in text.TextLayout.TextLines) { result.Add((y, line.Height)); y += line.Height; }
            }
        }
        return result;
    }

    /// <summary>Moves fitting lines and diagrams together instead of cutting through their pixels.</summary>
    public static IReadOnlyList<(double Top, double Height)> Paginate(double totalHeight, double pageHeight, IReadOnlyList<(double Top, double Height)> protectedRanges)
    {
        if (!double.IsFinite(totalHeight) || totalHeight <= 0 || !double.IsFinite(pageHeight) || pageHeight <= 0) throw new ArgumentOutOfRangeException(nameof(totalHeight));
        var result = new List<(double Top, double Height)>(); double top = 0;
        while (top < totalHeight - .01)
        {
            if (result.Count >= MaximumPages) throw new InvalidDataException("Markdown visual PDF export supports up to 100 A4 pages.");
            var end = Math.Min(totalHeight, top + pageHeight);
            // Moving a break can expose another intersecting line/image; converge to the first safe boundary.
            for (var pass = 0; pass < 32; pass++)
            {
                var next = protectedRanges.Where(range => range.Height <= pageHeight && range.Top > top + .5 && range.Top < end - .05 && range.Top + range.Height > end + .05)
                    .Select(range => range.Top).DefaultIfEmpty(end).Min();
                if (Math.Abs(next - end) < .05) break; end = next;
            }
            if (end <= top + .5) end = Math.Min(totalHeight, top + pageHeight);
            result.Add((top, end - top)); top = end;
        }
        return result;
    }
}
