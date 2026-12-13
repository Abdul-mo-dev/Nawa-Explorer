using Avalonia;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Layout;
using Nawa.Presentation.ViewModels;

namespace Nawa.Desktop.Views;

internal sealed class LocalModelsView : UserControl
{
    public LocalModelsView(LocalModelsViewModel vm)
    {
        DataContext = vm; Name = "NawaLocalModelsPanel";
        var tabs = new TabControl { Name = "NawaLocalModelTabs" };
        Button UseProfileAction(string key, System.Windows.Input.ICommand command, object parameter)
        {
            var button = NativeUi.Action(vm.Text, key, command, parameter);
            button.Click += (_, _) => tabs.SelectedIndex = 0;
            return button;
        }
        var profiles = NativeUi.Repeater<LocalProfileItem>("Profiles", item => NativeUi.Card(NativeUi.Stack(
            NativeUi.Bound("Name", "label"), NativeUi.Wrap(NativeUi.Bound("Kind", "muted"), NativeUi.Bound("State", "muted")),
            NativeUi.Bound("ModelPath", "muted"), NativeUi.Bound("Endpoint", "muted"), NativeUi.Bound("Error", "muted"),
            NativeUi.Wrap(NativeUi.Action(vm.Text, "start", vm.Start, item), NativeUi.Action(vm.Text, "stop", vm.Stop, item), NativeUi.Action(vm.Text, "localRestart", vm.Restart, item), NativeUi.Action(vm.Text, "logs", vm.ShowLogs, item)),
            NativeUi.Wrap(NativeUi.Action(vm.Text, "edit", vm.EditProfile, item), NativeUi.Action(vm.Text, "localUseDefault", vm.UseDefault, item), NativeUi.Action(vm.Text, "delete", vm.DeleteProfile, item)))));
        var advanced = new Expander
        {
            Header = NativeUi.Key(vm.Text, "localAdvanced"), HorizontalAlignment = HorizontalAlignment.Stretch,
            Content = NativeUi.Stack(NativeUi.Field(vm.Text, "localThreads", NativeUi.Number("Threads", 0, 1024)),
                NativeUi.Field(vm.Text, "localPooling", NativeUi.Choices("Pooling", vm.PoolingModes)),
                NativeUi.Field(vm.Text, "arguments", NativeUi.Input("ExtraArguments", true), "oneArgumentPerLine"))
        };
        var profileName = NativeUi.Input("Name"); profileName.Name = "NawaLocalProfileName";
        var form = NativeUi.Card(NativeUi.Stack(NativeUi.Key(vm.Text, "localProfile", "subtitle"),
            NativeUi.Field(vm.Text, "name", profileName),
            Pair(NativeUi.Field(vm.Text, "localKind", NativeUi.Choices("Kind", vm.Kinds)), NativeUi.Field(vm.Text, "localAlias", NativeUi.Input("Alias"))),
            NativeUi.Field(vm.Text, "localGgufFile", NativeUi.Input("ModelPath")), NativeUi.Action(vm.Text, "browse", vm.BrowseModel),
            NativeUi.Field(vm.Text, "localServerBinary", NativeUi.Input("Executable")), NativeUi.Action(vm.Text, "browse", vm.BrowseBinary),
            Pair(NativeUi.Field(vm.Text, "localPort", NativeUi.Number("Port", 1024, 65535)), NativeUi.Field(vm.Text, "contextWindow", NativeUi.Number("ContextSize", 512, 1048576))),
            NativeUi.Field(vm.Text, "localGpuLayers", NativeUi.Input("GpuLayers"), "localGpuHint"),
            NativeUi.Check(vm.Text, "localAutoStart", "AutoStart"), advanced,
            NativeUi.Wrap(NativeUi.Action(vm.Text, "save", vm.SaveProfile, css: "primary"), NativeUi.Action(vm.Text, "cancel", vm.CancelEdit))));
        NativeUi.Visible(form, "IsEditing");
        var profilePage = NativeUi.Scroll(NativeUi.Stack(
            NativeUi.Key(vm.Text, "localProfilesHint", "muted"),
            NativeUi.Wrap(NativeUi.Action(vm.Text, "addModel", vm.AddProfile, icon: "plus"), NativeUi.Action(vm.Text, "localRecommendedProfile", vm.RecommendedProfile)),
            form, profiles, NativeUi.Bound("Status", "muted")));
        var installed = NativeUi.Repeater<InstalledModelItem>("InstalledModels", item => NativeUi.Card(NativeUi.Stack(
            NativeUi.Bound("Name", "label"), NativeUi.Bound("Size", "muted"), NativeUi.Bound("Path", "muted"),
            NativeUi.Wrap(UseProfileAction("localUseFile", vm.SelectInstalledModel, item), NativeUi.Action(vm.Text, "remove", vm.RemoveModel, item)))));
        var repositories = NativeUi.Repeater<string>("Repositories", repo => new Button { Content = repo, Command = vm.SelectRepository, CommandParameter = repo, HorizontalAlignment = HorizontalAlignment.Stretch });
        var remote = NativeUi.Repeater<RemoteModelItem>("RemoteFiles", item => NativeUi.Card(NativeUi.Stack(
            NativeUi.Bound("Name", "label"), NativeUi.Bound("Size", "muted"),
            NativeUi.Action(vm.Text, "download", vm.Download, item))));
        var recommendedName = NativeUi.Bound("RecommendedName", "label"); recommendedName.Name = "NawaRecommendedLocalModel";
        var modelPage = NativeUi.Scroll(NativeUi.Stack(
            NativeUi.Card(NativeUi.Stack(NativeUi.Key(vm.Text, "localRecommended", "subtitle"), recommendedName, NativeUi.Bound("RecommendedFile", "muted"),
                NativeUi.Key(vm.Text, "localDownloadHint", "muted"), NativeUi.Action(vm.Text, "localDownloadRecommended", vm.DownloadRecommended, css: "primary"))),
            NativeUi.Key(vm.Text, "localInstalledModels", "subtitle"), installed,
            NativeUi.Key(vm.Text, "localSearchModels", "subtitle"), NativeUi.Input("Query"), NativeUi.Action(vm.Text, "search", vm.Search), repositories,
            NativeUi.Field(vm.Text, "localRepository", NativeUi.Input("Repository")), NativeUi.Action(vm.Text, "localListFiles", vm.LoadFiles), remote));
        var binaries = NativeUi.Repeater<string>("Binaries", path => NativeUi.Card(NativeUi.Stack(new TextBlock { Text = path, TextWrapping = Avalonia.Media.TextWrapping.Wrap },
            NativeUi.Wrap(UseProfileAction("localUseBinary", vm.SelectBinary, path), NativeUi.Action(vm.Text, "remove", vm.RemoveBinary, path)))));
        var assets = NativeUi.Repeater<BinaryAssetItem>("BinaryAssets", asset => NativeUi.Card(NativeUi.Stack(NativeUi.Bound("Name", "label"), NativeUi.Wrap(NativeUi.Bound("Tag", "muted"), NativeUi.Bound("Size", "muted")), NativeUi.Action(vm.Text, "localInstallBinary", vm.InstallBinary, asset))));
        var binaryPage = NativeUi.Scroll(NativeUi.Stack(NativeUi.Key(vm.Text, "localBinariesHint", "muted"),
            NativeUi.Action(vm.Text, "localRefreshReleases", vm.LoadReleases), binaries, assets));
        var progress = new ProgressBar { Minimum = 0, Maximum = 100, Height = 5 }; progress.Bind(ProgressBar.ValueProperty, new Binding("DownloadPercent")); NativeUi.Visible(progress, "IsDownloading");
        var cancel = NativeUi.Action(vm.Text, "localCancelDownload", vm.CancelDownload); NativeUi.Visible(cancel, "IsDownloading");
        tabs.Items.Add(new TabItem { Name = "NawaLocalProfilesTab", Header = NativeUi.Key(vm.Text, "localProfiles"), Content = profilePage });
        tabs.Items.Add(new TabItem { Name = "NawaLocalFilesTab", Header = NativeUi.Key(vm.Text, "localModelFiles"), Content = modelPage });
        tabs.Items.Add(new TabItem { Name = "NawaLocalBinariesTab", Header = NativeUi.Key(vm.Text, "localBinaries"), Content = binaryPage });
        var grid = new Grid { RowDefinitions = new("Auto,Auto,*"), RowSpacing = 10 };
        grid.Children.Add(NativeUi.Wrap(NativeUi.Action(vm.Text, "refresh", vm.Refresh), NativeUi.Action(vm.Text, "openDataFolder", vm.Reveal)));
        var download = NativeUi.Stack(NativeUi.Bound("DownloadStatus", "muted"), progress, cancel); NativeUi.Visible(download, "HasDownloadStatus"); Grid.SetRow(download, 1); grid.Children.Add(download);
        Grid.SetRow(tabs, 2); grid.Children.Add(tabs); Content = grid;
    }
    private static Control Pair(Control left, Control right) { var grid = new Grid { ColumnDefinitions = new("*,*"), ColumnSpacing = 12 }; grid.Children.Add(left); Grid.SetColumn(right, 1); grid.Children.Add(right); return grid; }
}
