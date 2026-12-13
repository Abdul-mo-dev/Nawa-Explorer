using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.VisualTree;

namespace Nawa.Desktop.Views;

/// <summary>Native Office ribbon with one tab row and adaptive, state-preserving command groups.</summary>
internal static class NativeRibbon
{
    private const double CompactGroupWidth = 74;
    internal sealed class State { public int Tab; public bool Collapsed; }
    private sealed class RibbonHost : Border { internal Action? ToggleCollapsed { get; set; } }
    internal static Control Create(string name, string collapseLabel, params TabItem[] items)
        => Create(name, collapseLabel, new State(), items);

    internal static Control Create(string name, string collapseLabel, State state, params TabItem[] items)
    {
        var tabs = new TabControl
        {
            Name = name, ItemsSource = items,
            SelectedIndex = items.Length == 0 ? -1 : Math.Clamp(state.Tab, 0, items.Length - 1),
            ItemsPanel = new FuncTemplate<Panel?>(() => new StackPanel { Orientation = Orientation.Horizontal }),
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            VerticalContentAlignment = VerticalAlignment.Stretch, Padding = new(0)
        };
        tabs.Classes.Add("office-ribbon");
        var root = new RibbonHost { Name = name + "Host", Child = tabs, BorderThickness = new(0, 0, 0, 1) };
        root.Bind(Border.BackgroundProperty, new DynamicResourceExtension("NawaSurface"));
        root.Bind(Border.BorderBrushProperty, new DynamicResourceExtension("NawaBorder"));
        ContentPresenter? body = null;
        Button? toggle = null;
        var temporaryOpen = false;
        void Refresh()
        {
            if (body != null) body.IsVisible = !state.Collapsed || temporaryOpen;
            if (toggle != null)
            {
                toggle.Content = OfficeRibbonIcon.Create(state.Collapsed ? (temporaryOpen ? "pin" : "chevron-down") : "chevron-up", 14);
                toggle.Classes.Set("ribbon-checked", !state.Collapsed);
            }
        }
        void Collapse() { state.Collapsed = !state.Collapsed; temporaryOpen = false; Refresh(); }
        root.ToggleCollapsed = Collapse;
        tabs.Template = new FuncControlTemplate<TabControl>((parent, scope) =>
        {
            var layout = new Grid { RowDefinitions = new("32,Auto") };
            var header = new Grid { Name = name + "TabStrip", ColumnDefinitions = new("Auto,Auto,*,Auto,28"), Height = 32 };
            var file = new ContentControl { Name = name + "File", HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Stretch };
            file.AttachedToVisualTree += (_, _) => root.GetVisualAncestors().OfType<DocumentView>().FirstOrDefault()?.AttachRibbonFileMenu(file);
            var presenter = new ItemsPresenter { Name = "PART_ItemsPresenter", ItemsPanel = parent.ItemsPanel };
            scope.Register(presenter.Name, presenter);
            var scroll = new ScrollViewer
            {
                Content = presenter, HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden,
                VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
                HorizontalContentAlignment = HorizontalAlignment.Left, VerticalContentAlignment = VerticalAlignment.Stretch
            };
            var rtl = parent.FlowDirection == FlowDirection.RightToLeft;
            var back = Icon(new Button { Name = name + "ScrollLeft" }, rtl ? "chevron-right" : "chevron-left", "Previous ribbon tabs");
            var next = Icon(new Button { Name = name + "ScrollRight" }, rtl ? "chevron-left" : "chevron-right", "Next ribbon tabs");
            back.Width = next.Width = 22; back.Height = next.Height = 30;
            back.Click += (_, _) => scroll.Offset = new(Math.Max(0, scroll.Offset.X - 160), 0);
            next.Click += (_, _) => scroll.Offset = new(Math.Min(Math.Max(0, scroll.Extent.Width - scroll.Viewport.Width), scroll.Offset.X + 160), 0);
            scroll.ScrollChanged += (_, _) =>
            {
                var overflow = scroll.Extent.Width > scroll.Viewport.Width + 1;
                back.IsVisible = next.IsVisible = overflow;
                back.IsEnabled = scroll.Offset.X > .5;
                next.IsEnabled = scroll.Offset.X < scroll.Extent.Width - scroll.Viewport.Width - .5;
            };
            toggle = Icon(new Button { Name = name + "Collapse" }, "chevron-up", collapseLabel);
            ToolTip.SetTip(toggle, collapseLabel + " (Ctrl+F1)"); toggle.Click += (_, _) => Collapse();
            header.Children.Add(file); Grid.SetColumn(back, 1); header.Children.Add(back); Grid.SetColumn(scroll, 2); header.Children.Add(scroll);
            Grid.SetColumn(next, 3); header.Children.Add(next); Grid.SetColumn(toggle, 4); header.Children.Add(toggle);
            body = new ContentPresenter
            {
                Name = "PART_SelectedContentHost", HorizontalContentAlignment = HorizontalAlignment.Stretch,
                VerticalContentAlignment = VerticalAlignment.Stretch, Height = 98
            };
            scope.Register(body.Name, body); AutomationProperties.SetAutomationId(body, name + "Commands");
            body.Bind(ContentPresenter.ContentProperty, new Binding(nameof(TabControl.SelectedContent)) { Source = parent });
            body.Bind(ContentPresenter.ContentTemplateProperty, new Binding(nameof(TabControl.SelectedContentTemplate)) { Source = parent });
            layout.Children.Add(header); Grid.SetRow(body, 1); layout.Children.Add(body); Refresh();
            return layout;
        });
        foreach (var item in items)
        {
            item.Classes.Add("office-ribbon-tab");
            item.AddHandler(InputElement.PointerPressedEvent, (_, e) =>
            {
                if (!e.GetCurrentPoint(item).Properties.IsLeftButtonPressed) return;
                if (e.ClickCount == 2) { Collapse(); e.Handled = true; }
                else if (state.Collapsed) { temporaryOpen = true; Refresh(); }
            }, RoutingStrategies.Bubble, handledEventsToo: true);
        }
        tabs.SelectionChanged += (_, args) =>
        {
            if (args.Source != tabs || tabs.SelectedIndex < 0) return;
            state.Tab = tabs.SelectedIndex; if (state.Collapsed) temporaryOpen = true; Refresh();
            if (tabs.SelectedItem is Control selected) selected.BringIntoView();
        };
        TopLevel? top = null;
        void OnKey(object? sender, KeyEventArgs e)
        {
            if (e.Key == Key.F1 && e.KeyModifiers == KeyModifiers.Control) { Collapse(); e.Handled = true; }
            else if (e.Key == Key.Escape && temporaryOpen) { temporaryOpen = false; Refresh(); e.Handled = true; }
        }
        void OnPointer(object? sender, PointerPressedEventArgs e)
        {
            if (temporaryOpen && e.Source is Visual visual && visual != root && !root.IsVisualAncestorOf(visual))
            { temporaryOpen = false; Refresh(); }
        }
        root.AttachedToVisualTree += (_, _) =>
        {
            top = TopLevel.GetTopLevel(root);
            top?.AddHandler(InputElement.KeyDownEvent, OnKey, RoutingStrategies.Tunnel);
            top?.AddHandler(InputElement.PointerPressedEvent, OnPointer, RoutingStrategies.Tunnel);
        };
        root.DetachedFromVisualTree += (_, _) =>
        {
            top?.RemoveHandler(InputElement.KeyDownEvent, OnKey);
            top?.RemoveHandler(InputElement.PointerPressedEvent, OnPointer); top = null;
        };
        return root;
    }

    internal static TabItem Tab(string title, params Control[] groups)
    {
        var row = new RibbonGroupRow { Height = 90, Margin = new(6, 1, 6, 1) };
        if (groups.Length == 1 && groups[0] is StackPanel wrapper && wrapper.Children.All(x => x is RibbonSection))
        { groups = wrapper.Children.ToArray(); wrapper.Children.Clear(); }
        foreach (var group in groups) row.Children.Add(group);
        var scroll = new ScrollViewer
        {
            Content = row, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
            HorizontalContentAlignment = HorizontalAlignment.Left, Height = 98, AllowAutoHide = false
        };
        scroll.SizeChanged += (_, _) => row.SetViewport(Math.Max(0, scroll.Bounds.Width - 12));
        return new TabItem { Header = title, Content = scroll, Height = 32, MinHeight = 32, Padding = new(11, 0), FontSize = 13 };
    }

    internal static Button Large(Button button, string icon, string? label = null)
    {
        var title = Prepare(button, label); button.Classes.Add("ribbon-large");
        button.Height = button.MinHeight = 72; button.MinWidth = 52;
        button.Padding = new(5, 3); button.HorizontalContentAlignment = HorizontalAlignment.Center;
        var content = new StackPanel { Spacing = 3, HorizontalAlignment = HorizontalAlignment.Center };
        content.Children.Add(OfficeRibbonIcon.Create(icon, 28));
        var labelRow = new Grid { ColumnDefinitions = new("*,Auto"), MaxWidth = 82 };
        labelRow.Children.Add(new TextBlock { Text = title, FontSize = 11, TextAlignment = TextAlignment.Center,
            TextWrapping = TextWrapping.Wrap, MaxHeight = 28, LineHeight = 14, HorizontalAlignment = HorizontalAlignment.Center });
        if (button.Flyout != null || button.Classes.Contains("ribbon-dropdown"))
        {
            var arrow = OfficeRibbonIcon.Create("chevron-down", 7); arrow.Margin = new(3, 0, 0, 2);
            arrow.VerticalAlignment = VerticalAlignment.Bottom; Grid.SetColumn(arrow, 1); labelRow.Children.Add(arrow);
        }
        content.Children.Add(labelRow);
        button.Content = content; return button;
    }
    internal static Button Small(Button button, string icon, string? label = null)
    {
        var title = Prepare(button, label); button.Classes.Add("ribbon-small"); button.Height = button.MinHeight = 24;
        button.Padding = new(4, 1); button.HorizontalContentAlignment = HorizontalAlignment.Left;
        var content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 5 };
        content.Children.Add(OfficeRibbonIcon.Create(icon, 16));
        content.Children.Add(new TextBlock { Text = title, FontSize = 11, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis });
        if (button.Flyout != null || button.Classes.Contains("ribbon-dropdown")) content.Children.Add(OfficeRibbonIcon.Create("chevron-down", 8));
        button.Content = content; return button;
    }
    internal static Button Icon(Button button, string icon, string? label = null)
    {
        Prepare(button, label); button.Classes.Add("ribbon-icon");
        button.Width = button.Height = button.MinHeight = 24; button.MinWidth = 24;
        button.Padding = new(4); button.Content = OfficeRibbonIcon.Create(icon, 16); return button;
    }
    private static string Prepare(Button button, string? label)
    {
        var title = label ?? button.Content as string ?? AutomationProperties.GetName(button) ?? "";
        if (string.IsNullOrWhiteSpace(AutomationProperties.GetName(button))) AutomationProperties.SetName(button, title);
        if (ToolTip.GetTip(button) == null && !string.IsNullOrWhiteSpace(title)) ToolTip.SetTip(button, title);
        button.Classes.Add("office-command"); button.CornerRadius = new(3); button.FontSize = 11;
        button.Margin = new(0); button.BorderThickness = new(1); button.Background = Brushes.Transparent;
        button.BorderBrush = Brushes.Transparent; button.VerticalAlignment = VerticalAlignment.Center; return title;
    }
    internal static Control Row(params Control[] controls)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        foreach (var control in controls) row.Children.Add(control); return row;
    }
    internal static Control Column(params Control[] controls)
    {
        var column = new StackPanel { Spacing = 0, VerticalAlignment = VerticalAlignment.Center };
        foreach (var control in controls) column.Children.Add(control); return column;
    }
    internal static Control Rows(params Control[][] rows)
    {
        var column = new StackPanel { Spacing = 3, VerticalAlignment = VerticalAlignment.Center };
        foreach (var row in rows) column.Children.Add(Row(row)); return column;
    }
    internal static T Field<T>(T control, double width = 0) where T : Control
    {
        control.Classes.Add("ribbon-field"); control.Height = control.MinHeight = 26;
        control.Margin = new(0); control.VerticalAlignment = VerticalAlignment.Center;
        if (width > 0) control.Width = width;
        if (control is TemplatedControl templated) { templated.FontSize = 11; templated.Padding = new(5, 1); }
        return control;
    }
    internal static Control Gallery(params Control[] tiles)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 3, Height = 64 };
        foreach (var tile in tiles) { tile.Classes.Add("ribbon-gallery-item"); row.Children.Add(tile); }
        return new ScrollViewer { Content = row, MaxWidth = 300, Height = 74, VerticalAlignment = VerticalAlignment.Center, AllowAutoHide = false,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled };
    }
    internal static Control Section(string title, string icon, params Control[] controls) => new RibbonSection(title, icon, controls);
    internal static Control Group(string title, params Control[] controls)
    {
        var columns = new List<Control>();
        foreach (var chunk in controls.Chunk(3))
        {
            foreach (var control in chunk)
            {
                if (control is Button button) Small(button, "command");
                else if (control is TemplatedControl) Field(control);
            }
            columns.Add(Column(chunk));
        }
        return Section(title, "command", columns.ToArray());
    }

    internal sealed class RibbonSection : Grid
    {
        private readonly Border expanded;
        private readonly Button compact;
        private readonly Control commands;
        private readonly Grid content;
        private readonly Flyout flyout;
        private bool collapsed;
        private double naturalWidth;
        internal bool IsCompact => collapsed;
        internal double NaturalWidth
        {
            get
            {
                if (!collapsed && commands.Parent == content) { expanded.Measure(new(double.PositiveInfinity, 90)); naturalWidth = Math.Max(58, expanded.DesiredSize.Width); }
                return Math.Max(58, naturalWidth);
            }
        }
        internal RibbonSection(string title, string icon, Control[] controls)
        {
            Height = 90; commands = Row(controls); commands.Height = 74;
            var caption = new TextBlock { Text = title, FontSize = 10, HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center, MaxHeight = 16, TextTrimming = TextTrimming.CharacterEllipsis };
            caption.Bind(TextBlock.ForegroundProperty, new DynamicResourceExtension("NawaMuted"));
            content = new Grid { RowDefinitions = new("74,16"), Margin = new(5, 0, 8, 0) };
            content.Children.Add(commands); Grid.SetRow(caption, 1); content.Children.Add(caption);
            expanded = new Border { Child = content, BorderThickness = new(0, 0, 1, 0), Margin = new(0, 0, 2, 0) };
            expanded.Bind(Border.BorderBrushProperty, new DynamicResourceExtension("NawaBorder"));
            compact = new Button { Name = "RibbonGroup" + string.Concat(title.Where(char.IsLetterOrDigit)), IsVisible = false };
            compact.Classes.Add("ribbon-group-menu");
            var popup = new Border { Padding = new(8), MinHeight = 88 }; popup.Classes.Add("ribbon-group-popup");
            flyout = new Flyout { Content = popup, Placement = PlacementMode.BottomEdgeAlignedLeft };
            flyout.Opening += (_, _) =>
            {
                if (commands.Parent == content) content.Children.Remove(commands);
                popup.Child = commands;
            };
            flyout.Closed += (_, _) =>
            {
                popup.Child = null;
                if (commands.Parent == null) content.Children.Insert(0, commands);
                InvalidateMeasure();
            };
            commands.AddHandler(InputElement.KeyDownEvent, (_, e) =>
            {
                // A separate popup does not route its keyboard events through the
                // window handler. Keep the shortcut with these retained controls;
                // handled events cannot toggle twice when hosted in the same route.
                if (e.Handled || e.Key != Key.F1 || e.KeyModifiers != KeyModifiers.Control ||
                    !flyout.IsOpen || commands.Parent != popup) return;
                var host = this.GetVisualAncestors().OfType<RibbonHost>().FirstOrDefault();
                if (host?.ToggleCollapsed is not { } toggleCollapsed) return;
                e.Handled = true;
                flyout.Hide();
                toggleCollapsed();
            }, RoutingStrategies.Tunnel);
            compact.Flyout = flyout; Large(compact, icon, title);
            compact.Width = CompactGroupWidth; compact.Height = compact.MinHeight = 90; compact.VerticalAlignment = VerticalAlignment.Top;
            // Collapsed groups have the full command-band height available.
            // Put their chevron beneath the label so a single word such as
            // "Alignment" never loses text width to an inline arrow.
            var compactContent = new StackPanel { Spacing = 3, HorizontalAlignment = HorizontalAlignment.Center };
            compactContent.Children.Add(OfficeRibbonIcon.Create(icon, 28));
            compactContent.Children.Add(new TextBlock { Text = title, FontSize = 10.5, TextAlignment = TextAlignment.Center,
                TextWrapping = TextWrapping.WrapWithOverflow, TextTrimming = TextTrimming.CharacterEllipsis,
                MaxWidth = CompactGroupWidth - 14, MaxHeight = 26, LineHeight = 13, HorizontalAlignment = HorizontalAlignment.Center });
            compactContent.Children.Add(OfficeRibbonIcon.Create("chevron-down", 7));
            compact.Content = compactContent;
            Children.Add(expanded); Children.Add(compact); DetachedFromVisualTree += (_, _) => flyout.Hide();
        }
        internal void SetCompact(bool value)
        {
            if (collapsed == value) return;
            if (!value) flyout.Hide(); collapsed = value; expanded.IsVisible = !value; compact.IsVisible = value; InvalidateMeasure();
        }
    }

    private sealed class RibbonGroupRow : Panel
    {
        private double viewport = double.PositiveInfinity;
        internal void SetViewport(double value)
        {
            if (value <= 0 || Math.Abs(viewport - value) < .5) return;
            viewport = value; InvalidateMeasure();
        }
        protected override Size MeasureOverride(Size availableSize)
        {
            var widths = new double[Children.Count];
            for (var i = 0; i < Children.Count; i++)
            {
                var child = Children[i];
                if (!child.IsVisible) continue;
                if (child is RibbonSection group) widths[i] = group.NaturalWidth;
                else { child.Measure(new(double.PositiveInfinity, 90)); widths[i] = child.DesiredSize.Width; }
            }
            var compact = new bool[Children.Count]; var total = widths.Sum();
            // Collapse secondary/right-hand groups first, keeping common font
            // and clipboard operations visible for as long as space permits.
            for (var i = Children.Count - 1; i >= 0 && total > viewport; i--)
                if (Children[i] is RibbonSection && widths[i] > CompactGroupWidth + 2) { compact[i] = true; total -= widths[i] - CompactGroupWidth; }
            var width = 0d;
            for (var i = 0; i < Children.Count; i++)
            {
                if (Children[i] is RibbonSection group) group.SetCompact(compact[i]);
                Children[i].Measure(new(double.PositiveInfinity, 90)); width += Children[i].DesiredSize.Width;
            }
            return new(width, 90);
        }
        protected override Size ArrangeOverride(Size finalSize)
        {
            var x = 0d;
            foreach (var child in Children) { var width = child.DesiredSize.Width; child.Arrange(new(x, 0, width, 90)); x += width; }
            return new(Math.Max(x, finalSize.Width), 90);
        }
    }
}
