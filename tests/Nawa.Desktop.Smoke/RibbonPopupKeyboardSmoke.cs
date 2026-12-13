using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using Nawa.Desktop.Views;
using Nawa.Presentation.ViewModels;

namespace Nawa.Desktop.Smoke;

/// <summary>Native shortcut routing from a real command flyout in the reference horizontal ribbon.</summary>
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
        var compactToggle = view.GetVisualDescendants().OfType<Button>().Single(control => control.Name == "NawaWordRibbonCompact");
        var originalTab = ribbon.SelectedItem; var originallyCollapsed = ribbon.Classes.Contains("ribbon-collapsed"); var originallyCompact = ribbon.Classes.Contains("ribbon-compact");
        var generation = word.DraftGeneration; Flyout? flyout = null;
        try
        {
            HideFlyouts(view);
            if (originallyCollapsed) PointerClick(toggle);
            if (originallyCompact) PointerClick(compactToggle);
            if (!shell.IsNavigationCollapsed) await shell.ToggleNavigationAsync();
            await word.OpenFileChat.ExecuteAsync(); window.Width = 900;
            var home = ribbon.Items.OfType<TabItem>().Single(tab => tab.Header?.ToString() == "Home"); ribbon.SelectedItem = home;
            await flush(); await flush();
            var find = view.GetVisualDescendants().OfType<Button>().Single(button => AutomationProperties.GetName(button) == "Find" && button.IsEffectivelyVisible);
            find.BringIntoView(); await flush(); PointerClick(find); await flush();
            flyout = (Flyout)find.Flyout!;
            var popupContent = (Control)flyout.Content!;
            var input = popupContent.GetVisualDescendants().OfType<TextBox>().Single(control => control.Name == "NawaWordFindText");
            var value = input.Text;
            PointerClick(input); await flush();
            var popupTop = TopLevel.GetTopLevel(input) ?? throw new InvalidOperationException("The native font field has no popup host.");
            var popupHost = input.GetVisualAncestors().FirstOrDefault(ancestor => ancestor is PopupRoot or OverlayPopupHost);
            Console.WriteLine($"RIBBON POPUP FOCUS input={input.IsFocused} host={popupHost?.GetType().Name} top={popupTop.GetType().Name} sameOwner={ReferenceEquals(popupTop, window)} focused={popupTop.FocusManager?.GetFocusedElement()?.GetType().Name} open={flyout.IsOpen} inputBounds={input.Bounds}");
            // Avalonia Headless uses OverlayPopupHost by default. Both popup hosts
            // have a separate interactive route, even when they share a TopLevel.
            check(input.IsFocused && popupHost is not null && !host.IsVisualAncestorOf(input) && flyout.IsOpen,
                "The real Find field owns keyboard focus in the platform popup after horizontal ribbon scrolling");

            PopupKey(popupTop, Key.K, RawInputModifiers.Control | RawInputModifiers.Alt, PhysicalKey.K); await flush();
            check(ribbon.Classes.Contains("ribbon-compact") && host.Bounds.Height is >= 70 and <= 72,
                "Ctrl+Alt+K from a real popup field toggles the reference compact band exactly once");

            if (!flyout.IsOpen) { find.BringIntoView(); await flush(); PointerClick(find); await flush(); }
            PointerClick(input); await flush(); popupTop = TopLevel.GetTopLevel(input) ?? throw new InvalidOperationException("The compact command field has no popup host.");

            PopupKey(popupTop, Key.F1, RawInputModifiers.Control, PhysicalKey.F1); await flush(); await flush();
            check(host.Bounds.Height is >= 32 and <= 34 && !flyout.IsOpen,
                "Ctrl+F1 from the native popup field closes the flyout and collapses the ribbon exactly once");

            PointerClick(home); await flush();
            check(host.Bounds.Height is >= 112 and <= 114, "Clicking a keyboard-collapsed tab restores the persistent full command band");
            find.BringIntoView(); await flush(); PointerClick(find); await flush();
            check(ReferenceEquals(popupContent, flyout.Content) && ReferenceEquals(input, popupContent.GetVisualDescendants().OfType<TextBox>().Single(control => control.Name == "NawaWordFindText")),
                "Reopening Find reuses its actual field and preserves its draft query");
            PointerClick(input); await flush();
            popupTop = TopLevel.GetTopLevel(input) ?? throw new InvalidOperationException("The reopened font field has no popup host.");
            PopupKey(popupTop, Key.Escape, RawInputModifiers.None, PhysicalKey.Escape); await flush(); await flush();
            check(!flyout.IsOpen && host.Bounds.Height is >= 112 and <= 114,
                "Escape from the popup field dismisses the command flyout and preserves the expanded ribbon");
            check(input.Text == value && word.DraftGeneration == generation,
                "Popup keyboard navigation and density switches preserve document content and the draft query");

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
            if (ribbon.Classes.Contains("ribbon-compact")) PointerClick(compactToggle);
            if (originallyCollapsed) PointerClick(toggle);
            if (originallyCompact) PointerClick(compactToggle);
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
