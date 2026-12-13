using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using Nawa.Documents;
using ProEdit.Controls.Skia;
using ProEdit.Controls.Skia.Avalonia;
using ProEdit.Documents;

namespace Nawa.Desktop.Smoke;

public static class WordRtlInteractionSmoke
{
    public static async Task CheckAsync(Window owner, string output, Action<bool, string> check, Func<Task> flush)
    {
        const string text = "العربية 日本語 English";
        var document = new Document(); document.Blocks.Clear(); document.DefaultTextStyle.FontSize = 24;
        var paragraph = new ParagraphBlock(text); paragraph.Inlines.Add(new RunInline(text)); paragraph.Properties.Bidi = true; document.Blocks.Add(paragraph);
        var editor = new ProEditDocumentEditor { Document = document, IsReadOnly = false, ZoomMode = ProEditDocumentZoomMode.PageWidth };
        var window = new Window { Title = "Native Word RTL validation", Width = 1000, Height = 440, Content = editor };
        try
        {
            window.Show(owner); await flush(); NativeDocumentFonts.Apply(editor.DocumentHost); await flush(); editor.Focus();
            var session = editor.DocumentHost.EditorSession;
            Press(Key.Home, RawInputModifiers.Control, PhysicalKey.Home); await flush();
            session.TryGetCaretPoint(out var start, out _); var line = editor.DocumentHost.Layout.Lines[0];
            check(session.Caret.Offset == 0 && start.X > line.X + line.Width - 1, "Actual Avalonia Word Home places an RTL logical start at the right edge");
            Press(Key.Left, RawInputModifiers.Shift, PhysicalKey.ArrowLeft); await flush();
            check(session.Caret.Offset == 1 && !session.Selection.IsEmpty, "Actual Shift+Left selects the first RTL character in visual reading direction");
            Press(Key.Right, RawInputModifiers.None, PhysicalKey.ArrowRight); await flush();
            check(session.Caret.Offset == 0 && session.Selection.IsEmpty, "Actual Right collapses an RTL selection to its physical right edge");

            session.SetSelection(new TextRange(new TextPosition(0, 3), new TextPosition(0, 3))); session.TryGetCaretPoint(out var caret, out _);
            var screen = editor.DocumentHost.DocumentToScreen(caret.X, caret.Y + line.LineHeight / 2);
            var point = editor.TranslatePoint(new Point(screen.X, screen.Y), window) ?? throw new InvalidOperationException("Native Word has no pointer transform.");
            window.MouseDown(point, MouseButton.Left); window.MouseUp(point, MouseButton.Left); await flush();
            check(session.Caret.Offset == 3, "Actual Avalonia mouse click maps a shaped RTL glyph to its logical insertion position");
            window.KeyTextInput("X"); await flush();
            check(editor.DocumentHost.Layout.Lines[0].Text == text.Insert(3, "X"), "Typing after a native RTL mouse click inserts into the intended source position");
            Press(Key.Z, RawInputModifiers.Control, PhysicalKey.Z); await flush();
            check(editor.DocumentHost.Layout.Lines[0].Text == text, "The native RTL edit remains one undoable operation");

            // This logical range has two visible highlights separated by unselected English.
            session.SetSelection(new TextRange(new TextPosition(0, 0), new TextPosition(0, "العربية 日本語".Length))); await flush();
            using var bitmap = new RenderTargetBitmap(new PixelSize(1000, 440), new Vector(96, 96)); bitmap.Render(window);
            await using var capture = File.Create(Path.Combine(output, "word-rtl-selection.png")); bitmap.Save(capture, PngBitmapEncoderOptions.Default);
        }
        finally { window.Content = null; window.Close(); editor.DocumentHost.Dispose(); }

        void Press(Key key, RawInputModifiers modifiers, PhysicalKey physical)
        { window.KeyPress(key, modifiers, physical, null); window.KeyRelease(key, modifiers, physical, null); }
    }
}
