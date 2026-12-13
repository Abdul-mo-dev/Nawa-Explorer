using System.Diagnostics;
using System.Text.Json.Nodes;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Rendering.SceneGraph;
using Avalonia.Skia;
using Avalonia.Threading;
using Nawa.Desktop.Media;
using Nawa.Documents;
using Nawa.Presentation.Infrastructure;

namespace Nawa.Desktop.Views;

/// <summary>Native timed presentation with click groups, transitions and embedded playback.</summary>
public sealed class SlideShowWindow : Window
{
    private readonly JsonObject[] slides;
    private readonly byte[] bytes;
    private readonly SlideRenderer renderer = new();
    private readonly Dictionary<int, SlideRenderSnapshot> scenes = [];
    private readonly Dictionary<int, double> steps = [];
    private readonly Dictionary<string, NativeMediaPlayer> media = [];
    private readonly HashSet<string> playedEvents = new(StringComparer.Ordinal);
    private readonly HashSet<NativeMediaPlayer> resumePlayers = [];
    private readonly TextBlock feedback = new() { Foreground = Brushes.White, TextWrapping = TextWrapping.Wrap, MaxWidth = 1100 };
    private readonly Canvas mediaLayer;
    private readonly SlideShowSurface stage;
    private readonly TextBlock progress = new();
    private readonly Button pause = new();
    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(16) };
    private readonly Stopwatch clock = new();
    private readonly double slideWidth, slideHeight;
    private readonly string language;
    private int index, clickStep;
    private double entered;
    private SlideRenderSnapshot? previous;
    private IReadOnlyDictionary<string, SlideAnimationFrame>? previousFrames;
    private bool ended, paused;
    public SlideShowWindow(byte[] bytes, JsonObject[] slides, double width, double height, int selectedIndex, string title, string language)
    {
        if (slides.Length == 0) throw new ArgumentException("A slide show needs at least one slide.");
        this.bytes = bytes; this.slides = slides; slideWidth = width; slideHeight = height; this.language = language;
        Title = title; Background = Brushes.Black; WindowState = WindowState.FullScreen; WindowDecorations = WindowDecorations.None;
        renderer.LoadImages(bytes, slides.SelectMany(s => s["shapes"].Objects()).Select(s => s.Text("imagePart")).Where(s => s.Length > 0));
        stage = new SlideShowSurface { Width = width, Height = height, Focusable = true }; mediaLayer = new Canvas { Width = width, Height = height };
        var surface = new Grid { Width = width, Height = height }; surface.Children.Add(stage); surface.Children.Add(mediaLayer);
        var host = new Viewbox { Child = surface, Stretch = Stretch.Uniform, HorizontalAlignment = HorizontalAlignment.Stretch, VerticalAlignment = VerticalAlignment.Stretch };
        var previousButton = new Button { Content = L("Previous", "前へ", "السابق") }; previousButton.Click += (_, _) => Previous();
        var nextButton = new Button { Content = L("Next", "次へ", "التالي") }; nextButton.Click += (_, _) => Advance(true);
        pause.Content = L("Pause", "一時停止", "إيقاف مؤقت"); pause.Click += (_, _) => TogglePause();
        var close = new Button { Content = L("Exit", "終了", "خروج") }; close.Click += (_, _) => Close();
        progress.Foreground = Brushes.White; progress.VerticalAlignment = VerticalAlignment.Center;
        var controls = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, Spacing = 8, Margin = new(8), Children = { previousButton, pause, nextButton, progress, close } };
        var root = new Grid { RowDefinitions = new("*,Auto") }; root.Children.Add(host);
        var footer = new StackPanel { Children = { controls, feedback }, HorizontalAlignment = HorizontalAlignment.Center };
        Grid.SetRow(footer, 1); root.Children.Add(footer); Content = root;
        stage.PointerPressed += (_, e) =>
        {
            if (!e.GetCurrentPoint(stage).Properties.IsLeftButtonPressed) return;
            var point = e.GetPosition(stage); var target = slides[index]["shapes"].Objects().Reverse().FirstOrDefault(s => s.Text("kind") == "media" && !s.Bool("mediaHidden") && new Rect(s.Number("x") * 96, s.Number("y") * 96, s.Number("width") * 96, s.Number("height") * 96).Contains(point));
            if (target is not null) StartMedia(target); else Advance(false); e.Handled = true;
        };
        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) Close(); else if (e.Key is Key.Right or Key.Down or Key.Space or Key.PageDown or Key.Enter) Advance(false); else if (e.Key is Key.Left or Key.Up or Key.PageUp) Previous(); else if (e.Key == Key.P) TogglePause(); else return; e.Handled = true;
        };
        timer.Tick += (_, _) => Tick(); Opened += (_, _) => { clock.Start(); Begin(Math.Clamp(selectedIndex, 0, slides.Length - 1), false); timer.Start(); stage.Focus(); };
        Closed += (_, _) => { ended = true; timer.Stop(); clock.Stop(); ClearMedia(); foreach (var scene in scenes.Values) scene.Dispose(); scenes.Clear(); renderer.Dispose(); };
    }
    private string L(string en, string ja, string ar) => language switch { "ja" => ja, "ar" => ar, _ => en };
    private JsonObject Playback => slides[index]["playback"] as JsonObject ?? new();
    private double Elapsed => clock.Elapsed.TotalMilliseconds - entered;
    private SlideRenderSnapshot Scene(int number)
    {
        if (!scenes.TryGetValue(number, out var scene))
        {
            var slide = slides[number].Copy(); var shapes = slide["shapes"] as JsonArray;
            foreach (var hidden in shapes?.OfType<JsonObject>().Where(s => s.Bool("mediaHidden")).ToArray() ?? []) shapes!.Remove(hidden);
            scenes.Add(number, scene = renderer.Capture(slide, slideWidth, slideHeight));
        }
        return scene;
    }
    private void Begin(int next, bool transition)
    {
        if (transition) { previous = Scene(index); previousFrames = PresentationPlayback.Evaluate(Playback, Elapsed, steps); } else { previous = null; previousFrames = null; }
        index = next; entered = clock.Elapsed.TotalMilliseconds; clickStep = 0; steps.Clear(); ClearMedia(); playedEvents.Clear(); feedback.Text = "";
        var duration = transition ? (Playback["transition"] as JsonObject).Number("durationMs", 500) : 0;
        steps[0] = duration; _ = Scene(index); Tick(false);
        foreach (var key in scenes.Keys.Where(k => k != index && !ReferenceEquals(scenes[k], previous)).ToArray()) if (scenes.Count > 3) { scenes[key].Dispose(); scenes.Remove(key); }
    }
    private void Advance(bool explicitControl)
    {
        if (ended) return;
        if (clickStep < PresentationPlayback.Steps(Playback)) { clickStep++; steps[clickStep] = Math.Max(Elapsed, steps.GetValueOrDefault(0)); Tick(); return; }
        if (!explicitControl && (Playback["transition"] as JsonObject)?.Bool("advanceOnClick", true) == false) return;
        if (index < slides.Length - 1) Begin(index + 1, true); else progress.Text = L("End of presentation · Esc exits", "スライドショーの最後です · Esc で終了", "نهاية العرض · Esc للخروج");
    }
    private void Previous() { if (index > 0) Begin(index - 1, false); else Begin(0, false); }
    private void TogglePause()
    {
        paused = !paused;
        if (paused)
        {
            clock.Stop(); resumePlayers.Clear(); foreach (var player in media.Values) if (player.IsPlaying) { resumePlayers.Add(player); player.Pause(); }
        }
        else { clock.Start(); foreach (var player in resumePlayers) player.Play(); resumePlayers.Clear(); }
        pause.Content = paused ? L("Resume", "再開", "استئناف") : L("Pause", "一時停止", "إيقاف مؤقت"); Tick();
    }
    private void Tick(bool allowAdvance = true)
    {
        if (ended || !scenes.ContainsKey(index)) return;
        var playback = Playback; var transition = playback["transition"] as JsonObject ?? new(); var elapsed = Elapsed; var duration = previous is null ? 0 : transition.Number("durationMs", 500); var amount = duration <= 0 ? 1 : Math.Clamp(elapsed / duration, 0, 1);
        stage.State = new(Scene(index), previous, transition, amount, PresentationPlayback.Evaluate(playback, elapsed, steps), previousFrames); stage.InvalidateVisual();
        progress.Text = (index + 1) + " / " + slides.Length + " · " + clickStep + " / " + PresentationPlayback.Steps(playback) + (paused ? " · " + L("Paused", "一時停止中", "متوقف مؤقتًا") : "");
        if (!paused) RunMediaEvents(playback, elapsed);
        if (allowAdvance && !paused && playback.Bool("useTimings", true) && transition["advanceAfterMs"] is not null && elapsed >= duration + Math.Max(16, transition.Number("advanceAfterMs")) && index < slides.Length - 1) Begin(index + 1, true);
    }
    private void RunMediaEvents(JsonObject playback, double elapsed)
    {
        var effects = playback["effects"].Objects().Where(e => e.Text("kind") == "media").ToArray();
        foreach (var effect in effects)
        {
            var step = (int)effect.Number("step"); if (!steps.TryGetValue(step, out var origin) || elapsed < origin + effect.Number("startMs")) continue;
            var eventId = "effect:" + effect.Text("id"); if (!playedEvents.Add(eventId)) continue;
            var target = effect.Text("targetId"); var shape = slides[index]["shapes"].Objects().FirstOrDefault(s => !s.Bool("inherited") && s.Text("sourceId", s.Text("id")) == target);
            if (shape is null || shape.Bool("narration") && !playback.Bool("showNarration", true)) continue;
            if (effect.Text("action") == "play") { var player = EnsureMedia(shape); if (player is not null) { player.SeekTo(effect.Number("offsetMs")); player.Play(); } }
            else if (media.TryGetValue(target, out var player)) { if (effect.Text("action") == "pause") player.Pause(); else if (effect.Text("action") == "stop") player.Stop(); }
        }
        foreach (var node in playback["media"].Objects().Where(m => m.Bool("autoPlay")))
        {
            var target = node.Text("targetId"); if (effects.Any(e => e.Text("targetId") == target) || elapsed < steps.GetValueOrDefault(0) + node.Number("startMs")) continue;
            if (!playedEvents.Add("auto:" + target) || node.Bool("narration") && !playback.Bool("showNarration", true)) continue;
            if (slides[index]["shapes"].Objects().FirstOrDefault(s => !s.Bool("inherited") && s.Text("sourceId", s.Text("id")) == target) is { } shape) StartMedia(shape);
        }
    }
    private void StartMedia(JsonObject shape)
    {
        var player = EnsureMedia(shape); if (player is null) return;
        if (paused) resumePlayers.Add(player); else player.Play();
    }
    private NativeMediaPlayer? EnsureMedia(JsonObject shape)
    {
        var id = shape.Text("sourceId", shape.Text("id")); if (media.TryGetValue(id, out var existing)) return existing;
        if (shape.Bool("mediaBlocked")) { feedback.Text = L("External media is not opened. Embed the media file to play it.", "外部メディアは開きません。再生するにはファイルを埋め込んでください。", "لا تُفتح الوسائط الخارجية. ضمّن ملف الوسائط لتشغيله."); return null; }
        if (shape.Text("mediaPart") is not { Length: > 0 } part) return null;
        NativeMediaPlayer? player = null;
        try
        {
            if (media.Count >= 8) throw new InvalidOperationException(L("A slide can play up to eight embedded media sources at once.", "1 枚のスライドで同時に再生できる埋め込みメディアは 8 件までです。", "يمكن للشريحة تشغيل ثمانية مصادر وسائط مضمنة في الوقت نفسه."));
            player = new NativeMediaPlayer(language) { Width = Math.Max(240, shape.Number("width") * 96), Height = Math.Max(140, shape.Number("height") * 96) };
            if (!shape.Bool("mediaHidden"))
            {
                Canvas.SetLeft(player, Math.Clamp(shape.Number("x") * 96, 0, Math.Max(0, slideWidth - player.Width))); Canvas.SetTop(player, Math.Clamp(shape.Number("y") * 96, 0, Math.Max(0, slideHeight - player.Height)));
                player.PointerPressed += (_, e) => e.Handled = true; mediaLayer.Children.Add(player);
            }
            player.PlaybackError += message => feedback.Text = message; player.Open(PresentationMedia.Read(bytes, part));
            if (!player.IsAvailable) { mediaLayer.Children.Remove(player); player.Dispose(); return null; }
            player.SetVolume((int)shape.Number("mediaVolume", 80)); media.Add(id, player); return player;
        }
        catch (Exception error) { feedback.Text = error.Message; if (player is not null) { mediaLayer.Children.Remove(player); player.Dispose(); } return null; }
    }
    private void ClearMedia() { foreach (var player in media.Values) player.Dispose(); media.Clear(); resumePlayers.Clear(); mediaLayer.Children.Clear(); }

}

internal sealed record SlideShowFrame(SlideRenderSnapshot Current, SlideRenderSnapshot? Previous, JsonObject Transition, double Progress, IReadOnlyDictionary<string, SlideAnimationFrame> Shapes, IReadOnlyDictionary<string, SlideAnimationFrame>? PreviousShapes);
internal sealed class SlideShowSurface : Control
{
    internal SlideShowFrame? State { get; set; }
    public override void Render(DrawingContext context) { base.Render(context); if (State is { } state) context.Custom(new Operation(new Rect(Bounds.Size), state)); }
    private sealed class Operation(Rect bounds, SlideShowFrame state) : ICustomDrawOperation
    {
        public Rect Bounds => bounds;
        public bool HitTest(Point p) => bounds.Contains(p);
        public bool Equals(ICustomDrawOperation? other) => false;
        public void Dispose() { }
        public void Render(ImmediateDrawingContext context)
        {
            if (context.TryGetFeature<ISkiaSharpApiLeaseFeature>() is not { } feature) return;
            using var lease = feature.Lease(); var canvas = lease.SkCanvas; var saved = canvas.Save(); canvas.ClipRect(new(0, 0, (float)bounds.Width, (float)bounds.Height));
            SlideRenderSnapshot.Transition(canvas, state.Previous, state.Current, state.Transition, state.Progress, state.Shapes, state.PreviousShapes); canvas.RestoreToCount(saved);
        }
    }
}
