using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Data;
using Avalonia.Layout;
using Avalonia.Media;
using Nawa.Presentation.ViewModels;

namespace Nawa.Desktop.Views;

public sealed class MediaView : UserControl
{
    public MediaView(MediaViewModel vm)
    {
        DataContext = vm; vm.InitializeDefaultModel();
        var searchQuery = NativeUi.Input("Query"); searchQuery.MinWidth = 270; NativeUi.Placeholder(searchQuery, vm.Text, "search");
        var results = MediaCards("Results", vm);
        var searchGrid = new Grid { RowDefinitions = new("Auto,*,Auto"), RowSpacing = 15, Margin = new(0, 16, 0, 0) };
        searchGrid.Children.Add(NativeUi.Wrap(searchQuery, NativeUi.Options(vm.Text, "MediaType", ["image", "audio"], ["imagesType", "audioType"]), NativeUi.Action(vm.Text, "search", vm.Search, css: "primary", icon: "search")));
        var resultScroll = NativeUi.Scroll(results); Grid.SetRow(resultScroll, 1); searchGrid.Children.Add(resultScroll);
        var more = NativeUi.Action(vm.Text, "next", vm.More); Grid.SetRow(more, 2); searchGrid.Children.Add(more);
        var model = NativeUi.Items("Models", "ModelId", "Name", true); model.MinWidth = 230;
        var prompt = NativeUi.Input("Prompt", true); prompt.MinHeight = 94; NativeUi.Placeholder(prompt, vm.Text, "imagePrompt");
        var refs = NativeUi.Repeater<string>("ReferencePaths", path => NativeUi.Row(new TextBlock { Text = System.IO.Path.GetFileName(path), MaxWidth = 400 }, NativeUi.Action(vm.Text, "remove", vm.RemoveReference, path, css: "quiet")));
        var form = NativeUi.Card(NativeUi.Stack(NativeUi.Field(vm.Text, "imagePrompt", prompt), NativeUi.Wrap(model, NativeUi.Choices("Size", vm.Sizes), NativeUi.Check(vm.Text, "transparentBackground", "TransparentBackground")), NativeUi.Wrap(NativeUi.Action(vm.Text, "referenceImages", vm.AddReference, icon: "paperclip"), NativeUi.Key(vm.Text, "transparentHint", "muted")), refs, NativeUi.Action(vm.Text, "generate", vm.Generate, css: "primary", icon: "sparkles")));
        var generation = NativeUi.Stack(form, MediaCards("Generated", vm)); generation.Margin = new(0, 16, 0, 0);
        var tabs = new TabControl(); tabs.Items.Add(new TabItem { Header = NativeUi.Key(vm.Text, "mediaSearch"), Content = searchGrid }); tabs.Items.Add(new TabItem { Header = NativeUi.Key(vm.Text, "imageGeneration"), Content = NativeUi.Scroll(generation) });
        Content = NativeUi.Page(vm.Text, "media", "openverseHint", tabs);
    }
    private static ItemsControl MediaCards(string source, MediaViewModel vm)
    {
        var items = NativeUi.Repeater<MediaResultViewModel>(source, item =>
        {
            var preview = new Image { Height = 178, Stretch = Stretch.Uniform }; preview.Bind(Image.SourceProperty, new Binding("PreviewBytes") { Converter = NativeUi.BytesToImage });
            var card = NativeUi.Card(NativeUi.Stack(preview, NativeUi.Bound("Title", "label"), NativeUi.Row(NativeUi.Bound("License", "muted"), NativeUi.Bound("Source", "muted")), NativeUi.Bound("Description", "muted"), NativeUi.Bound("PreviewError", "muted"), NativeUi.Wrap(NativeUi.Action(vm.Text, "save", vm.SaveResult, item, icon: "download"), NativeUi.Action(vm.Text, "openExternal", vm.OpenSource, item, icon: "external")))); card.Width = 278; card.Margin = new(0, 0, 12, 12); return card;
        });
        items.ItemsPanel = new FuncTemplate<Panel?>(() => new WrapPanel { Orientation = Orientation.Horizontal }); return items;
    }
}
