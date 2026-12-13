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

/// <summary>Native port of Nawa-agent's ribbon density, tab and overflow contracts.</summary>
internal static class NativeRibbon
{
    internal enum Density { Full, Compact, Collapsed }
    internal sealed class State
    {
        public int Tab;
        public Density Mode;
        public bool Collapsed { get => Mode == Density.Collapsed; set => Mode = value ? Density.Collapsed : Density.Full; }
    }
    private sealed class RibbonHost : Border
    {
        internal Action? ToggleCollapsed { get; set; }
        internal Action? ToggleCompact { get; set; }
    }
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
        Button? toggle = null, compact = null;
        DocumentView? owner = null;
        var keyHeld = false;
        var pressBefore = state.Mode;
        var ribbonFlyouts = new HashSet<FlyoutBase>();
        var popupKeyRoots = new HashSet<Control>();
        void Refresh()
        {
            var isCompact = state.Mode == Density.Compact;
            tabs.Classes.Set("ribbon-collapsed", state.Collapsed);
            tabs.Classes.Set("ribbon-compact", isCompact);
            if (body != null) { body.Height = isCompact ? 38 : 80; body.IsVisible = !state.Collapsed; }
            foreach (var item in items)
            {
                if (item.Content is not ScrollViewer scroll) continue;
                scroll.Height = isCompact ? 38 : 80;
                scroll.VerticalScrollBarVisibility = isCompact ? ScrollBarVisibility.Auto : ScrollBarVisibility.Disabled;
                if (scroll.Content is StackPanel row)
                {
                    row.Height = double.NaN; row.MinHeight = isCompact ? 30 : 73;
                    foreach (var group in row.Children.OfType<RibbonSection>()) group.SetDensity(isCompact);
                }
            }
            if (toggle != null)
            {
                toggle.Content = OfficeRibbonIcon.Create(state.Collapsed ? "chevron-down" : "chevron-up", 12);
                ToolTip.SetTip(toggle, collapseLabel + " (Ctrl+F1)");
            }
            compact?.Classes.Set("ribbon-checked", isCompact);
        }
        void SetDensity(Density value)
        {
            if (value == Density.Collapsed) foreach (var flyout in ribbonFlyouts) flyout.Hide();
            state.Mode = value; Refresh();
            owner?.SaveRibbonDensity(name, value.ToString().ToLowerInvariant());
        }
        void Collapse() => SetDensity(state.Collapsed ? Density.Full : Density.Collapsed);
        void Compact() => SetDensity(state.Mode == Density.Compact ? Density.Full : Density.Compact);
        root.ToggleCollapsed = Collapse; root.ToggleCompact = Compact;
        tabs.Template = new FuncControlTemplate<TabControl>((parent, scope) =>
        {
            var layout = new Grid { RowDefinitions = new("32,Auto") };
            var header = new Grid { Name = name + "TabStrip", ColumnDefinitions = new("Auto,Auto,Auto,*,Auto,Auto,28,28"), Height = 32 };
            var file = new ContentControl { Name = name + "File", VerticalContentAlignment = VerticalAlignment.Stretch };
            var quick = new ContentControl { Name = name + "QuickAccess", VerticalContentAlignment = VerticalAlignment.Center };
            var tools = new ContentControl { Name = name + "DocumentActions", VerticalContentAlignment = VerticalAlignment.Center };
            file.AttachedToVisualTree += (_, _) =>
            {
                owner = root.GetVisualAncestors().OfType<DocumentView>().FirstOrDefault();
                owner?.AttachRibbonChrome(file, quick, tools);
            };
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
            back.Width = next.Width = 20; back.Height = next.Height = 30;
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
            toggle.Click += (_, _) => Collapse();
            compact = Icon(new Button { Name = name + "Compact" }, "compact", "Compact / full ribbon (Ctrl+Alt+K)");
            compact.Click += (_, _) => Compact();
            Control[] slots = [file, quick, back, scroll, next, tools, compact, toggle];
            for (var i = 0; i < slots.Length; i++) { Grid.SetColumn(slots[i], i); header.Children.Add(slots[i]); }
            body = new ContentPresenter
            {
                Name = "PART_SelectedContentHost", HorizontalContentAlignment = HorizontalAlignment.Stretch,
                VerticalContentAlignment = VerticalAlignment.Stretch, Height = 80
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
                if (e.ClickCount == 2)
                {
                    // A double click follows an already-handled single click. Match
                    // the state before that first click, as the reference hook does.
                    SetDensity(pressBefore == Density.Collapsed ? Density.Full : Density.Collapsed);
                    e.Handled = true; return;
                }
                pressBefore = state.Mode;
                if (state.Collapsed || ReferenceEquals(tabs.SelectedItem, item)) Collapse();
            }, RoutingStrategies.Tunnel, handledEventsToo: true);
        }
        tabs.SelectionChanged += (_, args) =>
        {
            if (args.Source != tabs || tabs.SelectedIndex < 0) return;
            state.Tab = tabs.SelectedIndex; Refresh();
            if (tabs.SelectedItem is Control selected) selected.BringIntoView();
        };
        TopLevel? top = null;
        void OnKey(object? sender, KeyEventArgs e)
        {
            if (!root.IsEffectivelyVisible || e.Handled) return;
            var collapseKey = e.Key == Key.F1 && e.KeyModifiers == KeyModifiers.Control;
            var compactKey = e.Key == Key.K && e.KeyModifiers == (KeyModifiers.Control | KeyModifiers.Alt);
            if (!collapseKey && !compactKey) return;
            e.Handled = true; if (keyHeld) return; keyHeld = true;
            if (collapseKey) Collapse(); else Compact();
        }
        void KeyUp(object? sender, KeyEventArgs e) { if (e.Key is Key.F1 or Key.K) keyHeld = false; }
        void RegisterFlyouts(Control control)
        {
            foreach (var button in Descendants(control).OfType<Button>())
            {
                if (button.Flyout is not { } flyout || !ribbonFlyouts.Add(flyout)) continue;
                flyout.Opened += (_, _) =>
                {
                    if (flyout is not Flyout { Content: Control popup }) return;
                    if (popupKeyRoots.Add(popup))
                    {
                        popup.AddHandler(InputElement.KeyDownEvent, OnKey, RoutingStrategies.Tunnel);
                        popup.AddHandler(InputElement.KeyUpEvent, KeyUp, RoutingStrategies.Tunnel);
                    }
                    RegisterFlyouts(popup);
                };
            }
        }
        root.AttachedToVisualTree += (_, _) =>
        {
            owner = root.GetVisualAncestors().OfType<DocumentView>().FirstOrDefault();
            if (Enum.TryParse<Density>(owner?.ReadRibbonDensity(name), true, out var saved)) state.Mode = saved;
            Refresh(); top = TopLevel.GetTopLevel(root);
            foreach (var item in items) if (item.Content is Control content) RegisterFlyouts(content);
            top?.AddHandler(InputElement.KeyDownEvent, OnKey, RoutingStrategies.Tunnel);
            top?.AddHandler(InputElement.KeyUpEvent, KeyUp, RoutingStrategies.Tunnel);
        };
        root.DetachedFromVisualTree += (_, _) =>
        {
            top?.RemoveHandler(InputElement.KeyDownEvent, OnKey);
            top?.RemoveHandler(InputElement.KeyUpEvent, KeyUp); top = null; owner = null; keyHeld = false;
        };
        return root;
    }

    internal static TabItem Tab(string title, params Control[] groups)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, MinHeight = 73, Spacing = 0, Margin = new(8, 1, 8, 1) };
        if (groups.Length == 1 && groups[0] is StackPanel wrapper && wrapper.Children.All(x => x is RibbonSection))
        { groups = wrapper.Children.ToArray(); wrapper.Children.Clear(); }
        foreach (var group in groups) row.Children.Add(group);
        var scroll = new ScrollViewer
        {
            Content = row, HorizontalScrollBarVisibility = ScrollBarVisibility.Visible,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
            HorizontalContentAlignment = HorizontalAlignment.Left, Height = 80, AllowAutoHide = false
        };
        return new TabItem { Header = title, Content = scroll, Height = 32, MinHeight = 32, Padding = new(9, 0), FontSize = 13 };
    }

    internal static Button Large(Button button, string icon, string? label = null)
    {
        var title = Prepare(button, label); button.Classes.Add("ribbon-large");
        button.Height = button.MinHeight = 64; button.MinWidth = 44;
        button.Padding = new(5, 3); button.HorizontalContentAlignment = HorizontalAlignment.Center;
        var content = new StackPanel { Spacing = 3, HorizontalAlignment = HorizontalAlignment.Center };
        content.Children.Add(OfficeRibbonIcon.Create(icon, 28));
        var labelRow = new Grid { ColumnDefinitions = new("*,Auto"), MaxWidth = 82 };
        labelRow.Children.Add(new TextBlock { Text = title, FontSize = 12, TextAlignment = TextAlignment.Center,
            TextWrapping = TextWrapping.NoWrap, MaxHeight = 18, LineHeight = 16, HorizontalAlignment = HorizontalAlignment.Center });
        if (button.Flyout != null || button.Classes.Contains("ribbon-dropdown"))
        {
            var arrow = OfficeRibbonIcon.Create("chevron-down", 7); arrow.Margin = new(3, 0, 0, 2);
            arrow.VerticalAlignment = VerticalAlignment.Bottom; Grid.SetColumn(arrow, 1); labelRow.Children.Add(arrow);
        }
        labelRow.Classes.Add("ribbon-large-label"); content.Children.Add(labelRow);
        button.Content = content; return button;
    }
    internal static Button Small(Button button, string icon, string? label = null)
    {
        var title = Prepare(button, label); button.Classes.Add("ribbon-small"); button.Height = button.MinHeight = 22;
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
        var column = new StackPanel { Spacing = 0, VerticalAlignment = VerticalAlignment.Center }; column.Classes.Add("ribbon-column");
        foreach (var control in controls) column.Children.Add(control); return column;
    }
    internal static Control Rows(params Control[][] rows)
    {
        var column = new StackPanel { Spacing = 3, VerticalAlignment = VerticalAlignment.Center }; column.Classes.Add("ribbon-column");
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
        var gallery = new ScrollViewer { Content = row, MaxWidth = 360, Height = 70, VerticalAlignment = VerticalAlignment.Center, AllowAutoHide = false,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled };
        gallery.Classes.Add("ribbon-gallery"); return gallery;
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

    internal sealed class RibbonSection : Border
    {
        private readonly Control commands;
        private readonly Dictionary<Button, (object? Content, double Height, double MinHeight, Thickness Padding)> galleryCards = [];
        internal RibbonSection(string title, string icon, Control[] controls)
        {
            commands = Row(controls); Child = commands; Padding = new(4, 0, 4, 0);
            BorderThickness = new(0, 0, 1, 0); Margin = new(0, 2, 6, 2);
            Bind(Border.BorderBrushProperty, new DynamicResourceExtension("NawaBorder"));
            AutomationProperties.SetName(this, title);
            SetDensity(false);
        }
        internal void SetDensity(bool compact)
        {
            MinHeight = compact ? 28 : 69;
            foreach (var control in Descendants(commands))
            {
                if (control is StackPanel stack && stack.Classes.Contains("ribbon-column"))
                { stack.Orientation = compact ? Orientation.Horizontal : Orientation.Vertical; stack.Spacing = compact ? 2 : 0; }
                if (control is Button button && button.Classes.Contains("ribbon-large"))
                {
                    button.Height = button.MinHeight = compact ? 30 : 64;
                    button.MinWidth = compact ? 30 : 44; button.Padding = compact ? new(3, 1) : new(5, 3);
                    if (button.Content is StackPanel content)
                        foreach (var label in content.Children.Where(child => child.Classes.Contains("ribbon-large-label"))) label.IsVisible = !compact;
                }
                if (control is ScrollViewer gallery && gallery.Classes.Contains("ribbon-gallery"))
                {
                    gallery.Height = compact ? 32 : 70; gallery.VerticalScrollBarVisibility = ScrollBarVisibility.Disabled;
                    if (gallery.Content is StackPanel row) row.Height = compact ? 26 : 64;
                }
                if (control is Button card && card.Classes.Contains("ribbon-gallery-item"))
                {
                    if (compact)
                    {
                        if (!galleryCards.ContainsKey(card)) galleryCards.Add(card, (card.Content, card.Height, card.MinHeight, card.Padding));
                        var label = AutomationProperties.GetName(card);
                        if (string.IsNullOrEmpty(label) && galleryCards[card].Content is Control original)
                            label = Descendants(original).OfType<TextBlock>().LastOrDefault()?.Text;
                        card.Content = new TextBlock { Text = label ?? "Style", FontSize = 11, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
                        card.Height = card.MinHeight = 26; card.Padding = new(4, 1);
                    }
                    else if (galleryCards.TryGetValue(card, out var original))
                    { card.Content = original.Content; card.Height = original.Height; card.MinHeight = original.MinHeight; card.Padding = original.Padding; }
                }
            }
        }
    }
    private static IEnumerable<Control> Descendants(Control control)
    {
        yield return control;
        IEnumerable<Control> children = control switch
        {
            Panel panel => panel.Children,
            Decorator decorator when decorator.Child is not null => [decorator.Child],
            ContentControl { Content: Control content } => [content],
            _ => []
        };
        foreach (var child in children) foreach (var descendant in Descendants(child)) yield return descendant;
    }

    internal static Control AiGroup(Nawa.Presentation.ViewModels.DocumentTabViewModel vm)
    {
        string L(string en, string ja, string ar) => vm.Text.Language switch { "ja" => ja, "ar" => ar, _ => en };
        Button Action(string label, string icon, string prompt, bool selection = false)
        {
            var button = new Button { Content = label, Command = new Nawa.Presentation.Infrastructure.AsyncCommand(() => vm.StartEditorTaskAsync(prompt, selection), onError: vm.ReportError) };
            return Small(button, icon);
        }
        var chat = Large(new Button { Content = L("Nawa AI", "Nawa AI", "مساعد نواة"), Command = vm.OpenFileChat }, "chat");
        chat.Name = "NawaEditorAi";
        var summarize = Action(L("Summarize", "要約", "تلخيص"), "summary", L("Summarize the selected content, or this document if nothing is selected.", "選択範囲を要約してください。選択がなければこの文書を要約してください。", "لخص المحتوى المحدد، أو هذا المستند إذا لم يوجد تحديد."));
        var polish = Action(L("Polish", "推敲", "تحسين"), "format-painter", L("Improve the selected writing while preserving its meaning. Show the proposed replacement for review.", "意味を保ちながら選択範囲の文章を推敲し、確認できる置換案を示してください。", "حسن النص المحدد مع الحفاظ على معناه، واعرض النص البديل للمراجعة."), true);
        return Section("Nawa AI", "chat", chat, Column(summarize, polish));
    }
}
