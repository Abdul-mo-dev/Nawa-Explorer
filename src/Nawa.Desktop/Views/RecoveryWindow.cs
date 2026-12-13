using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Data;
using Avalonia.Layout;
using Nawa.Presentation.ViewModels;

namespace Nawa.Desktop.Views;

public sealed class RecoveryWindow : Window
{
    public RecoveryWindow(DocumentRecoveryViewModel vm)
    {
        DataContext = vm; Width = 860; Height = 600; MinWidth = 620; MinHeight = 420; WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Bind(TitleProperty, NativeUi.Localize(vm.Text, "recoveryTitle")); FlowDirection = vm.Text.IsRightToLeft ? Avalonia.Media.FlowDirection.RightToLeft : Avalonia.Media.FlowDirection.LeftToRight;
        var root = new Grid { RowDefinitions = new("Auto,*,Auto"), Margin = new(24), RowSpacing = 16 };
        root.Children.Add(NativeUi.Stack(NativeUi.Key(vm.Text, "recoveryTitle", "title"), NativeUi.Key(vm.Text, "recoveryHint", "muted")));
        var items = NativeUi.Repeater<RecoveryEntryViewModel>("Entries", entry =>
        {
            var check = new CheckBox { Content = NativeUi.Bound("Title", "label"), HorizontalAlignment = HorizontalAlignment.Stretch };
            check.Bind(ToggleButton.IsCheckedProperty, new Binding("Selected") { Mode = BindingMode.TwoWay }); check.Bind(IsEnabledProperty, new Binding("CanSelect"));
            var card = NativeUi.Card(NativeUi.Stack(check, NativeUi.Bound("Path", "muted"), NativeUi.Bound("Status"), NativeUi.Wrap(NativeUi.Bound("CapturedAt", "muted"), NativeUi.Bound("Size", "muted")))); card.Margin = new(0, 0, 0, 10); return card;
        });
        var scroller = NativeUi.Scroll(items); Grid.SetRow(scroller, 1); root.Children.Add(scroller);
        var close = new Button { Content = NativeUi.Key(vm.Text, "recoveryContinue") }; close.Click += (_, _) => Close();
        var footer = NativeUi.Stack(NativeUi.Bound("Status"), NativeUi.Bound("CheckpointStatus", "muted"), NativeUi.Key(vm.Text, "recoveryCheckpointHint", "muted"), NativeUi.Wrap(NativeUi.Action(vm.Text, "recoveryRestoreSelected", vm.RestoreSelected, css: "primary"), NativeUi.Action(vm.Text, "recoveryDiscardSelected", vm.DiscardSelected), NativeUi.IconButton(vm.Text, "refresh", "refresh", vm.Refresh), close)); Grid.SetRow(footer, 2); root.Children.Add(footer); Content = root;
        Closing += (_, eventArgs) => { if (vm.RestoreSelected.IsRunning || vm.DiscardSelected.IsRunning) eventArgs.Cancel = true; };
    }
}
