using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Data;
using Avalonia.Layout;
using Nawa.Presentation.Infrastructure;
using Nawa.Presentation.ViewModels;

namespace Nawa.Desktop.Views;

public sealed class SettingsView : UserControl, IDisposable
{
    private readonly SettingsViewModel _vm;
    private readonly Dictionary<string, Control> _views = [];
    private readonly Dictionary<string, Button> _tabs = [];
    public SettingsView(SettingsViewModel vm, System.Windows.Input.ICommand? closeSettings = null)
    {
        _vm = vm; DataContext = vm; Name = "NawaSettingsPanel"; MinWidth = 0;
        Classes.Add("settings-panel");
        var grid = new Grid { RowDefinitions = new("Auto,Auto,Auto,*,Auto") };
        var title = NativeUi.Key(vm.Text, "settings"); title.FontSize = 20; title.FontWeight = Avalonia.Media.FontWeight.SemiBold;
        var header = new Grid { ColumnDefinitions = new("*,Auto") };
        header.Children.Add(title);
        var close = NativeUi.IconButton(vm.Text, "closeSettings", "close", closeSettings ?? new RelayCommand(() => { })); Grid.SetColumn(close, 1); header.Children.Add(close);
        var headerBorder = new Border { Child = header }; headerBorder.Classes.Add("settings-header"); grid.Children.Add(headerBorder);
        var tabbar = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, Margin = new(18, 0, 18, 0) };
        foreach (var section in vm.Sections)
        {
            var label = new TextBlock(); label.Bind(TextBlock.TextProperty, new Binding("Title") { Source = section });
            var icon = section.Key switch { "general" => "settings", "connections" => "connections", "models" => "sparkles", "media" => "image", "knowledge" => "library", "integrations" => "globe", _ => "help" };
            var tab = new Button { Content = NativeUi.Row(NativeUi.Icon(icon, 16), label), Command = vm.SelectSection, CommandParameter = section };
            tab.Classes.Add("settings-tab"); tabbar.Children.Add(tab); _tabs[section.Key] = tab;
        }
        var tabScroll = new ScrollViewer { Content = tabbar, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto, VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled };
        var tabBorder = new Border { Child = tabScroll, BorderThickness = new(0, 0, 0, 1) }; tabBorder.Bind(Border.BorderBrushProperty, new Avalonia.Markup.Xaml.MarkupExtensions.DynamicResourceExtension("NawaSubtleBorder")); Grid.SetRow(tabBorder, 1); grid.Children.Add(tabBorder);
        var notices = NativeUi.Stack(); notices.Spacing = 6; notices.Margin = new(22, 8, 22, 0);
        var error = Banner("Error", vm.DismissError, "error"); NativeUi.Visible(error, "HasError"); notices.Children.Add(error);
        var notice = Banner("Notice", vm.DismissNotice, "notice"); NativeUi.Visible(notice, "HasNotice"); notices.Children.Add(notice); Grid.SetRow(notices, 2); grid.Children.Add(notices);
        var host = new ContentControl { Margin = new(28, 16, 28, 24), ContentTemplate = new FuncDataTemplate<SettingsSectionViewModel>((section, _) =>
        {
            if (section is null) return new Border();
            if (!_views.TryGetValue(section.Key, out var view)) { view = SettingsViews.Create(section); _views.Add(section.Key, view); } return view;
        }) }; host.Bind(ContentControl.ContentProperty, new Binding("Current")); Grid.SetRow(host, 3); grid.Children.Add(host);
        var footer = new Grid { ColumnDefinitions = new("*,Auto") };
        var dirty = NativeUi.Key(vm.Text, "unsavedChanges", "muted"); dirty.FontSize = 12; NativeUi.Visible(dirty, "HasUnsavedChanges"); footer.Children.Add(dirty);
        var actions = NativeUi.Row(NativeUi.Action(vm.Text, "discardChanges", vm.Discard, css: "quiet"), NativeUi.Action(vm.Text, "save", vm.Save, css: "primary")); Grid.SetColumn(actions, 1); footer.Children.Add(actions);
        var footerBorder = new Border { Child = footer }; footerBorder.Classes.Add("settings-footer"); Grid.SetRow(footerBorder, 4); grid.Children.Add(footerBorder);
        Content = grid;
        vm.PropertyChanged += Changed; vm.Text.Changed += LanguageChanged;
        UpdateTabs(); LanguageChanged();
    }
    private Border Banner(string property, RelayCommand dismiss, string css)
    {
        var row = new Grid { ColumnDefinitions = new("*,Auto"), ColumnSpacing = 10 }; row.Children.Add(NativeUi.Bound(property));
        var close = NativeUi.IconButton(_vm.Text, "close", "close", dismiss); Grid.SetColumn(close, 1); row.Children.Add(close);
        var border = new Border { Child = row }; border.Classes.Add(css); return border;
    }
    private void Changed(object? sender, System.ComponentModel.PropertyChangedEventArgs e) { if (e.PropertyName is nameof(SettingsViewModel.Current) or nameof(SettingsViewModel.SelectedSection)) UpdateTabs(); }
    private void UpdateTabs() { foreach (var (key, tab) in _tabs) tab.Classes.Set("active", key == _vm.SelectedSection); }
    public void Dispose() { _vm.PropertyChanged -= Changed; _vm.Text.Changed -= LanguageChanged; foreach (var item in _views.Values.OfType<IDisposable>()) item.Dispose(); }
    private void LanguageChanged() { FlowDirection = _vm.Text.IsRightToLeft ? Avalonia.Media.FlowDirection.RightToLeft : Avalonia.Media.FlowDirection.LeftToRight; }
}
