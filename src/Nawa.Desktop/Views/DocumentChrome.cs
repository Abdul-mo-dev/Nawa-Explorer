using System.Windows.Input;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Data;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.Threading;
using Nawa.Presentation.Infrastructure;

namespace Nawa.Desktop.Views;

public sealed partial class DocumentView
{
    private Button? documentFileMenu;
    private Control? documentQuickActions, documentTrailingActions;

    internal string ReadRibbonDensity(string name) => shell.Preferences.Text("ribbonDensity." + name, "full");
    internal async void SaveRibbonDensity(string name, string density)
    {
        try { await shell.UpdatePreferencesAsync(new() { ["ribbonDensity." + name] = density }); }
        catch (Exception error) { vm.ReportError(error); }
    }
    private static void MoveTo(Control control, ContentControl slot)
    {
        if (ReferenceEquals(slot.Content, control)) return;
        if (control.Parent is Panel panel) panel.Children.Remove(control);
        else if (control.Parent is ContentControl parent) parent.Content = null;
        else if (control.Parent is Decorator decorator) decorator.Child = null;
        slot.Content = control;
    }
    internal void AttachRibbonChrome(ContentControl file, ContentControl quick, ContentControl trailing)
    {
        AttachRibbonFileMenu(file);
        if (documentQuickActions is not null) MoveTo(documentQuickActions, quick);
        if (documentTrailingActions is not null) MoveTo(documentTrailingActions, trailing);
        if (documentQuickActions is Panel quickPanel) foreach (var child in quickPanel.Children) child.IsVisible = true;
        if (documentTrailingActions is Panel trailingPanel) foreach (var child in trailingPanel.Children) child.IsVisible = true;
        chrome.IsVisible = false;
    }

    internal void AttachRibbonFileMenu(ContentControl slot)
    {
        if (documentFileMenu is not { } file || ReferenceEquals(slot.Content, file)) return;
        if (file.Parent is Panel panel) panel.Children.Remove(file);
        else if (file.Parent is ContentControl previous) previous.Content = null;
        file.Height = file.MinHeight = 31; file.Padding = new(12, 0); file.CornerRadius = new(0);
        file.Classes.Set("ribbon-file", true); file.Classes.Set("ribbon-file-" + vm.Kind, true); slot.Content = file;
    }

    private Control CreateDocumentChrome()
    {
        var row = new Grid { Name = "NawaDocumentQuickAccess", ColumnDefinitions = new("Auto,*,Auto"), Height = 32, MinWidth = 0, ColumnSpacing = 5, Margin = new(5, 0) };
        var left = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 1, VerticalAlignment = VerticalAlignment.Center };
        var quickActions = new StackPanel { Name = "NawaDocumentQuickActions", Orientation = Orientation.Horizontal, Spacing = 1, VerticalAlignment = VerticalAlignment.Center };
        documentQuickActions = quickActions;
        var file = documentFileMenu = new Button { Name = "NawaDocumentFileMenu", Content = new TextBlock { Text = L("File", "ファイル", "ملف"), FontSize = 12, TextWrapping = TextWrapping.NoWrap },
            Height = 26, MinHeight = 26, MinWidth = 44, Padding = new(8, 0), CornerRadius = new(3) };
        file.Classes.Add("quiet"); AutomationProperties.SetName(file, L("File", "ファイル", "ملف"));
        left.Children.Add(file);
        left.Children.Add(quickActions);
        quickActions.Children.Add(QuickAction("NawaDocumentSave", "save", vm.Text["save"], vm.Save, "Ctrl+S"));
        quickActions.Children.Add(QuickAction("NawaDocumentUndo", "undo", vm.Text["undo"], vm.Undo, "Ctrl+Z"));
        quickActions.Children.Add(QuickAction("NawaDocumentRedo", "redo", vm.Text["redo"], vm.Redo, "Ctrl+Y"));
        var printCommand = new AsyncCommand(PrintAsync, onError: vm.ReportError);
        var print = QuickAction("NawaDocumentPrint", "print", vm.Text["print"], printCommand, "Ctrl+P"); quickActions.Children.Add(print); row.Children.Add(left);

        var title = new TextBlock { Name = "NawaDocumentTitle", FontSize = 12, TextWrapping = TextWrapping.NoWrap, TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center, Margin = new(4, 0), MinWidth = 0 };
        title.Bind(TextBlock.TextProperty, new Binding(nameof(vm.TabTitle)) { Source = vm });
        title.Bind(ToolTip.TipProperty, new Binding(nameof(vm.Path)) { Source = vm }); Grid.SetColumn(title, 1); row.Children.Add(title);

        var right = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 1, VerticalAlignment = VerticalAlignment.Center };
        documentTrailingActions = right;
        var conversion = vm.Kind is "docs" or "sheets" or "slides" or "pdf" or "markdown" or "html" ? (Button)ConversionMenu() : null;
        if (conversion is not null)
        {
            conversion.Name = "NawaDocumentConvert"; conversion.Content = NativeUi.Icon("download", 15);
            conversion.Height = conversion.MinHeight = 26; conversion.Width = 28; conversion.Padding = new(5); conversion.CornerRadius = new(3);
            AutomationProperties.SetName(conversion, L("Convert", "変換", "تحويل")); ToolTip.SetTip(conversion, L("Convert / export", "変換・出力", "تحويل / تصدير")); right.Children.Add(conversion);
        }
        var chat = QuickAction("NawaDocumentChat", "chat", vm.Text["fileChat"], shell.ToggleChatSidebar); right.Children.Add(chat);
        Grid.SetColumn(right, 2); row.Children.Add(right);

        var menu = new MenuFlyout();
        MenuItem Item(string label, ICommand command, string? icon = null)
        {
            var item = new MenuItem { Header = label, Command = command };
            if (icon is not null) item.Icon = NativeUi.Icon(icon, 15);
            return item;
        }
        var create = new MenuItem { Header = L("New", "新規作成", "جديد"), Icon = NativeUi.Icon("plus", 15) };
        foreach (var kind in new[] { "docs", "sheets", "slides", "pdf", "markdown", "html", "text" })
        {
            var label = vm.Text[kind switch { "docs" => "kindDocs", "sheets" => "kindSheets", "slides" => "kindSlides", "pdf" => "kindPdf", "markdown" => "kindMarkdown", "html" => "kindHtml", _ => "kindText" }];
            create.Items.Add(Item(label, new AsyncCommand(async () => { await shell.CreateDocumentAsync(kind); }, onError: vm.ReportError), kind));
        }
        menu.Items.Add(create); menu.Items.Add(Item(vm.Text["openFile"], shell.OpenFile, "folder")); menu.Items.Add(new Separator());
        menu.Items.Add(Item(vm.Text["save"], vm.Save, "save")); menu.Items.Add(Item(vm.Text["saveAs"], vm.SaveAs, "save")); menu.Items.Add(Item(vm.Text["print"], printCommand, "print"));
        var autoSave = new CheckBox { Name = "NawaDocumentAutoSave", Content = vm.Text["autoSave"], IsChecked = vm.AutoSaveEnabled, IsEnabled = vm.CanSave, MinHeight = 24, FontSize = 12 };
        autoSave.Bind(ToolTip.TipProperty, new Binding(nameof(vm.AutoSaveStatus)) { Source = vm });
        autoSave.IsCheckedChanged += async (_, _) => { try { await vm.SetAutoSaveEnabledAsync(autoSave.IsChecked == true); } catch (Exception error) { vm.ReportError(error); } };
        menu.Items.Add(new MenuItem { Header = autoSave });
        if (conversion is not null)
        {
            var convert = new MenuItem { Header = L("Convert / export…", "変換・出力…", "تحويل / تصدير…"), Name = "NawaDocumentFileConvert", Icon = NativeUi.Icon("download", 15) };
            convert.Click += (_, _) => { menu.Hide(); Dispatcher.UIThread.Post(() => conversion.Flyout?.ShowAt(file)); }; menu.Items.Add(convert);
        }
        menu.Items.Add(new Separator());
        menu.Items.Add(Item(vm.Text["fileChat"], vm.OpenFileChat, "chat"));
        if (vm.Kind is "docs" or "sheets" or "slides" or "markdown" or "html" or "pdf") menu.Items.Add(Item(L("Ask about selection", "選択範囲について質問", "اسأل عن التحديد"), vm.OpenSelectionChat, "chat"));
        var support = new MenuItem { Header = L("Format support", "対応する機能", "دعم التنسيق"), Icon = NativeUi.Icon("info", 15) };
        support.Click += (_, _) =>
        {
            var details = NativeUi.Stack(Label(CapabilitySummary())); details.MaxWidth = 420;
            foreach (var warning in vm.Warnings.Concat(vm.Limitations).Distinct()) details.Children.Add(Label(warning));
            menu.Hide(); Dispatcher.UIThread.Post(() => new Flyout { Content = NativeUi.Scroll(details), Placement = PlacementMode.Bottom }.ShowAt(file));
        };
        menu.Items.Add(support); menu.Items.Add(new Separator()); menu.Items.Add(Item(L("Close tab", "タブを閉じる", "إغلاق علامة التبويب"), vm.Close)); file.Flyout = menu;
        void Adapt()
        {
            var width = row.Bounds.Width;
            print.IsVisible = !chrome.IsVisible || width >= 440;
            if (conversion is not null) conversion.IsVisible = !chrome.IsVisible || width >= 520;
            title.IsVisible = width >= 250;
        }
        row.SizeChanged += (_, _) => Adapt(); Adapt();
        var border = new Border { Child = row, BorderThickness = new(0, 0, 0, 1) };
        border.Bind(Border.BackgroundProperty, new DynamicResourceExtension("NawaSurface"));
        border.Bind(Border.BorderBrushProperty, new DynamicResourceExtension("NawaBorder")); return border;
    }

    private static Button QuickAction(string name, string icon, string label, ICommand command, string? shortcut = null)
    {
        var button = new Button { Name = name, Content = NativeUi.Icon(icon, 15), Command = command, Width = 28, Height = 26, MinHeight = 26, Padding = new(5), CornerRadius = new(3) };
        button.Classes.Add("quiet"); AutomationProperties.SetName(button, label); ToolTip.SetTip(button, shortcut is null ? label : label + " · " + shortcut); return button;
    }
}
