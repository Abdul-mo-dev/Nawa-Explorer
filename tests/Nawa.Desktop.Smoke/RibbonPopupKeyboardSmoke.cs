using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using Nawa.Desktop.Views;
using Nawa.Presentation.ViewModels;

namespace Nawa.Desktop.Smoke;

/// <summary>Native keyboard routing from a real field in a compact ribbon flyout.</summary>
public static class RibbonPopupKeyboardSmoke
{
    public static async Task RunAsync(DocumentTabViewModel word, Window window, Action<bool, string> check, Func<Task> flush)
    {
        var shell = window.DataContext as ShellViewModel ?? throw new InvalidOperationException("The ribbon keyboard check requires the native shell.");
        var originalWidth = window.Width; var originalNavigation = shell.IsNavigationCollapsed; var originalChat = shell.IsChatSidebarOpen;
        var view = window.GetVisualDescendants().OfType<WordEditorView>().Single();
        var ribbon = view.GetVisualDescendants().OfType<TabControl>().Single(control => control.Name == "NawaWordRibbon");
        var host = view.GetVisualDescendants().OfType<Border>().Single(control => control.Name == "NawaWordRibbonHost");
        var toggle = view.GetVisualDescendants().OfType<Button>().Single(control => control.Name == "NawaWordRibbonCollapse");
        var originalTab = ribbon.SelectedItem; var originallyCollapsed = host.Bounds.Height < 40;
        var generation = word.DraftGeneration; Flyout? flyout = null;
        try
        {
            HideFlyouts(view);
            if (originallyCollapsed) PointerClick(toggle);
            if (!shell.IsNavigationCollapsed) await shell.ToggleNavigationAsync();
            await word.OpenFileChat.ExecuteAsync(); window.Width = 900;
            var home = ribbon.Items.OfType<TabItem>().Single(tab => tab.Header?.ToString() == "Home"); ribbon.SelectedItem = home;
            await flush(); await flush();
            var group = view.GetVisualDescendants().OfType<Button>().Single(button => button.Name == "RibbonGroupFont" && button.IsEffectivelyVisible);
            PointerClick(group); await flush();
            flyout = (Flyout)group.Flyout!;
            var popupContent = (Border)flyout.Content!;
            var commands = popupContent.Child ?? throw new InvalidOperationException("The Font group did not move its commands into the popup.");
            var size = commands.GetVisualDescendants().OfType<NumericUpDown>().Single(control => control.Name == "NawaWordFontSize");
            var value = size.Value;
            var input = size.GetVisualDescendants().OfType<TextBox>().Single();
            PointerClick(input); await flush();
            var popupTop = TopLevel.GetTopLevel(input) ?? throw new InvalidOperationException("The native font field has no popup host.");
            var popupHost = input.GetVisualAncestors().FirstOrDefault(ancestor => ancestor is PopupRoot or OverlayPopupHost);
            Console.WriteLine($"RIBBON POPUP FOCUS input={input.IsFocused} within={size.IsKeyboardFocusWithin} host={popupHost?.GetType().Name} top={popupTop.GetType().Name} sameOwner={ReferenceEquals(popupTop, window)} focused={popupTop.FocusManager?.GetFocusedElement()?.GetType().Name} open={flyout.IsOpen} inputBounds={input.Bounds} sizeBounds={size.Bounds}");
            // Avalonia Headless uses OverlayPopupHost by default. Both popup hosts
            // have a separate interactive route, even when they share a TopLevel.
            check(input.IsFocused && popupHost is not null && !host.IsVisualAncestorOf(input) && flyout.IsOpen,
                "The compact Font field owns actual keyboard focus inside the platform's real popup host");

            PopupKey(popupTop, Key.F1, RawInputModifiers.Control, PhysicalKey.F1); await flush(); await flush();
            check(host.Bounds.Height is >= 32 and <= 34 && !flyout.IsOpen,
                "Ctrl+F1 from the native popup field closes the group and collapses its ribbon exactly once");
            check(popupContent.Child is null && size.GetVisualAncestors().Any(ancestor => ReferenceEquals(ancestor, host)),
                "Popup keyboard collapse restores the same Font controls to the retained ribbon subtree");

            PointerClick(home); await flush();
            check(host.Bounds.Height > 120, "A keyboard-collapsed ribbon can reveal its temporary command band again");
            PointerClick(group); await flush();
            check(ReferenceEquals(popupContent.Child, commands) && ReferenceEquals(size, commands.GetVisualDescendants().OfType<NumericUpDown>().Single(control => control.Name == "NawaWordFontSize")),
                "Reopening the compact Font group reuses its field and command controls");
            PointerClick(input); await flush();
            popupTop = TopLevel.GetTopLevel(input) ?? throw new InvalidOperationException("The reopened font field has no popup host.");
            PopupKey(popupTop, Key.Escape, RawInputModifiers.None, PhysicalKey.Escape); await flush(); await flush();
            check(!flyout.IsOpen && host.Bounds.Height > 120 && popupContent.Child is null,
                "Escape from the popup field dismisses only that group and preserves the temporary ribbon");
            PointerClick(toggle); await flush();
            check(host.Bounds.Height > 120 && size.Value == value && word.DraftGeneration == generation,
                "Pinning after popup keyboard navigation preserves the font value and Word draft generation");

            // The owning-window path must still toggle once when no popup owns focus.
            home.Focus(); window.KeyPress(Key.F1, RawInputModifiers.Control, PhysicalKey.F1, null); window.KeyRelease(Key.F1, RawInputModifiers.Control, PhysicalKey.F1, null); await flush();
            check(host.Bounds.Height is >= 32 and <= 34, "The normal owning-window Ctrl+F1 path remains a single toggle");
            PointerClick(toggle); await flush();
        }
        finally
        {
            flyout?.Hide();
            ribbon.SelectedItem = originalTab;
            if (host.Bounds.Height < 40) PointerClick(toggle);
            if (originallyCollapsed) PointerClick(toggle);
            window.Width = originalWidth;
            if (!originalChat) shell.HideChatSidebar.Execute(null);
            if (shell.IsNavigationCollapsed != originalNavigation) await shell.ToggleNavigationAsync();
            await flush();
        }

        void PopupKey(TopLevel popup, Key key, RawInputModifiers modifiers, PhysicalKey physical)
        {
            // KeyDown is deliberately delivered to the real popup, not the owner.
            // Closing it returns the physical KeyUp to the surviving native window.
            popup.KeyPress(key, modifiers, physical, null);
            window.KeyRelease(key, modifiers, physical, null);
        }
    }

    private static void HideFlyouts(Control root)
    {
        foreach (var button in root.GetVisualDescendants().OfType<Button>().ToArray())
        {
            if (button.Flyout is Flyout { Content: Control content }) HideFlyouts(content);
            button.Flyout?.Hide();
        }
    }

    private static void PointerClick(Control control)
    {
        if (!control.IsEffectivelyVisible || !control.IsEffectivelyEnabled || control.Bounds.Width <= 0 || control.Bounds.Height <= 0)
            throw new InvalidOperationException("The keyboard regression target is unavailable: " + control.Name);
        var top = TopLevel.GetTopLevel(control) ?? throw new InvalidOperationException("The keyboard regression target is detached.");
        var point = control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), top) ?? throw new InvalidOperationException("The keyboard regression target is not arranged.");
        top.MouseMove(point); top.MouseDown(point, MouseButton.Left); top.MouseUp(point, MouseButton.Left);
    }
}
