using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Nawa.Presentation.ViewModels;

namespace Nawa.Desktop.Views;

public sealed partial class MainWindow
{
    private void ConfigureExplorerShortcuts()
    {
        AddHandler(KeyDownEvent, async (_, e) =>
        {
            try { await HandleExplorerKeyAsync(e); }
            catch (Exception error) { _vm.ShowError(error); }
        }, RoutingStrategies.Tunnel);
    }
    private async Task HandleExplorerKeyAsync(KeyEventArgs e)
    {
            if (e.Handled) return;
            if (_vm.IsHistoryOpen)
            {
                if (e.Key is Key.Escape or Key.F6) { _vm.CloseHistory.Execute(null); e.Handled = true; _content.Focus(); }
                return;
            }
            var ctrl = e.KeyModifiers.HasFlag(KeyModifiers.Control) && (e.KeyModifiers & (KeyModifiers.Alt | KeyModifiers.Meta)) == 0;
            var shift = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
            var alt = e.KeyModifiers.HasFlag(KeyModifiers.Alt) && (e.KeyModifiers & (KeyModifiers.Control | KeyModifiers.Meta)) == 0;
            if (ctrl && e.Key == Key.T) { e.Handled = true; await _vm.NewFileTab.ExecuteAsync(); return; }
            if (ctrl && e.Key == Key.W)
            {
                e.Handled = true;
                if (_vm.IsDocumentPage && _vm.SelectedDocument is { } document) await document.Close.ExecuteAsync();
                else if (_vm.IsFilesPage) await _vm.CloseFileTab.ExecuteAsync();
                else await _vm.ShowFilesAsync();
                return;
            }
            if (ctrl && e.Key == Key.Tab) { e.Handled = true; await CycleTabAsync(shift ? -1 : 1); return; }
            if (ctrl && e.Key == Key.S && _vm.IsDocumentPage) { e.Handled = true; if (shift && _vm.SelectedDocument is { } saving) await saving.SaveAs.ExecuteAsync(); else await _vm.SaveDocument.ExecuteAsync(); return; }
            if (ctrl && e.Key == Key.O) { e.Handled = true; await _vm.OpenFile.ExecuteAsync(); return; }
            if (ctrl && e.Key == Key.OemComma) { e.Handled = true; await _vm.OpenSettings.ExecuteAsync(); return; }
            if (e.Key == Key.F1 && !ctrl && !alt && !e.KeyModifiers.HasFlag(KeyModifiers.Meta)) { e.Handled = true; await _vm.NavigateAsync("guide"); return; }
            if (e.Key == Key.Escape)
            {
                if (_editingAddress) { EndAddressEditing(); FocusFileContents(); e.Handled = true; }
                else if (_vm.IsHistoryOpen) { _vm.CloseHistory.Execute(null); e.Handled = true; }
                return;
            }
            if (!_vm.IsFilesPage) return;
            if ((ctrl && e.Key == Key.L) || (alt && e.Key == Key.D) || e.Key == Key.F4) { e.Handled = true; FocusAddress(); return; }
            if ((ctrl && e.Key is Key.F or Key.E) || e.Key == Key.F3) { e.Handled = true; _searchBox.Focus(); _searchBox.SelectAll(); return; }
            if (e.Key == Key.F6)
            {
                e.Handled = true;
                var zones = new Control[] { _tabStrip, _navigationItems, _content, _addressEditor.IsVisible ? _addressEditor : _addressBorder, _searchBox }
                    .Where(zone => zone.IsEffectivelyVisible && zone.IsEffectivelyEnabled).ToArray();
                if (zones.Length == 0) return;
                var focused = FocusManager?.GetFocusedElement() as Control;
                var index = Array.FindIndex(zones, zone => ReferenceEquals(zone, focused) || focused?.GetVisualAncestors().Contains(zone) == true);
                var next = zones[index < 0 ? shift ? zones.Length - 1 : 0 : (index + (shift ? zones.Length - 1 : 1)) % zones.Length];
                var target = next.GetVisualDescendants().OfType<Control>().FirstOrDefault(control => control.Focusable && control.IsEffectivelyVisible && control.IsEffectivelyEnabled) ?? next;
                target.Focus(); return;
            }
            if (alt && e.Key == Key.Left) { e.Handled = true; await _vm.Files.Back.ExecuteAsync(); return; }
            if (alt && e.Key == Key.Right) { e.Handled = true; await _vm.Files.Forward.ExecuteAsync(); return; }
            if (alt && e.Key == Key.Up) { e.Handled = true; await _vm.Files.Up.ExecuteAsync(); return; }
            if (alt && e.Key == Key.P) { e.Handled = true; _vm.Files.ToggleDetails.Execute(null); return; }
            if (e.Key == Key.F5) { e.Handled = true; await _vm.Files.Refresh.ExecuteAsync(); return; }
            // Text controls retain ordinary text editing, including clipboard
            // and Delete. File commands apply only to the file surface.
            if (e.Source is Control source && (source is TextBox || source.GetVisualAncestors().OfType<TextBox>().Any())) return;
            if (e.Source is not Control fileSource || (!ReferenceEquals(fileSource, _content) && !fileSource.GetVisualAncestors().Contains(_content))) return;
            if (ctrl && shift && e.Key == Key.N) { e.Handled = true; await _vm.Files.RequestNewFolder.ExecuteAsync(); }
            else if (e.Key == Key.F2) { e.Handled = true; await _vm.Files.RequestRename.ExecuteAsync(); }
            else if (e.Key == Key.Delete) { e.Handled = true; await _vm.Files.Delete.ExecuteAsync(); }
            else if (ctrl && e.Key == Key.C) { e.Handled = true; await _vm.Files.CopySelection.ExecuteAsync(); }
            else if (ctrl && e.Key == Key.X) { e.Handled = true; await _vm.Files.CutSelection.ExecuteAsync(); }
            else if (ctrl && e.Key == Key.V) { e.Handled = true; await _vm.Files.PasteSelection.ExecuteAsync(); }
    }
    private async Task CycleTabAsync(int direction)
    {
        var items = _vm.FileTabs.Cast<object>().Concat(_vm.Documents).ToList();
        if (items.Count == 0) return;
        object? current = _vm.IsFilesPage ? _vm.SelectedFileTab : _vm.IsDocumentPage ? _vm.SelectedDocument : null;
        var index = current is null ? -1 : items.IndexOf(current);
        var next = items[index < 0 ? direction < 0 ? items.Count - 1 : 0 : (index + direction + items.Count) % items.Count];
        if (next is FileLocationTabViewModel folder) await _vm.SelectFileTabAsync(folder);
        else _vm.SelectedDocument = (DocumentTabViewModel)next;
    }
}
