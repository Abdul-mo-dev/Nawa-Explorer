using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Layout;
using Avalonia.Media;

namespace Nawa.Desktop.Views;

/// <summary>Shared native tabbed ribbon. A group contains only controls wired to real editor operations.</summary>
internal static class NativeRibbon
{
    internal sealed class State { public int Tab; public bool Collapsed; }
    internal static Control Create(string name, string collapseLabel, params TabItem[] items)
        => Create(name, collapseLabel, new State(), items);
    internal static Control Create(string name, string collapseLabel, State state, params TabItem[] items)
    {
        var root = new Grid { ColumnDefinitions = new("*,Auto") };
        var tabs = new TabControl { Name = name, ItemsSource = items, SelectedIndex = Math.Clamp(state.Tab, 0, items.Length - 1), ItemsPanel = new FuncTemplate<Panel?>(() => new WrapPanel { Orientation = Orientation.Horizontal }) };
        var toggle = new Button { Content = "⌃", MinWidth = 30, MinHeight = 28, Padding = new(5), VerticalAlignment = VerticalAlignment.Top, Margin = new(0, 4, 2, 0) };
        toggle.Classes.Add("quiet"); ToolTip.SetTip(toggle, collapseLabel); AutomationProperties.SetName(toggle, collapseLabel);
        void Refresh() { foreach (var item in items) if (item.Content is Control content) content.IsVisible = !state.Collapsed; toggle.Content = state.Collapsed ? "⌄" : "⌃"; }
        toggle.Click += (_, _) => { state.Collapsed = !state.Collapsed; Refresh(); };
        tabs.SelectionChanged += (_, args) => { if (args.Source != tabs || tabs.SelectedIndex < 0) return; state.Tab = tabs.SelectedIndex; if (state.Collapsed) { state.Collapsed = false; Refresh(); } };
        root.Children.Add(tabs); Grid.SetColumn(toggle, 1); root.Children.Add(toggle); Refresh(); return root;
    }
    internal static TabItem Tab(string title, params Control[] groups)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, Margin = new(4, 5) };
        foreach (var group in groups) row.Children.Add(group);
        return new TabItem { Header = title, Padding = new(12, 4), Content = new ScrollViewer { Content = row, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled } };
    }
    internal static Control Group(string title, params Control[] controls)
    {
        var contents = NativeUi.Wrap(controls); contents.MaxWidth = 650; contents.VerticalAlignment = VerticalAlignment.Center;
        var caption = new TextBlock { Text = title, FontSize = 11, Opacity = .7, HorizontalAlignment = HorizontalAlignment.Center, Margin = new(0, 4, 0, 0) };
        var grid = new Grid { RowDefinitions = new("*,Auto"), MinHeight = 58, MinWidth = 72, Margin = new(3, 0) };
        grid.Children.Add(contents); Grid.SetRow(caption, 1); grid.Children.Add(caption);
        return new Border { Child = grid, Padding = new(0, 0, 8, 0), BorderThickness = new(0, 0, 1, 0), BorderBrush = new SolidColorBrush(Color.FromArgb(35, 128, 128, 128)) };
    }
}
