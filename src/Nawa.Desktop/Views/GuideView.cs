using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Data;
using Nawa.Desktop.Controls;
using Nawa.Presentation.Models;
using Nawa.Presentation.ViewModels;

namespace Nawa.Desktop.Views;

public sealed class GuideView : UserControl
{
    public GuideView(GuideViewModel vm)
    {
        DataContext = vm;
        var grid = new Grid { ColumnDefinitions = new("250,*"), ColumnSpacing = 26 };
        var index = new Grid { RowDefinitions = new("Auto,*"), RowSpacing = 12 };
        var search = NativeUi.Input("Query"); NativeUi.Placeholder(search, vm.Text, "searchGuide"); index.Children.Add(search);
        var topics = new ListBox { ItemTemplate = new FuncDataTemplate<GuideTopic>((_, _) => NativeUi.Bound("Title")) }; topics.Bind(ItemsControl.ItemsSourceProperty, new Binding("Topics")); topics.SelectionChanged += (_, _) => { if (topics.SelectedItem is GuideTopic item) vm.OpenTopic.Execute(item); }; Grid.SetRow(topics, 1); index.Children.Add(topics); grid.Children.Add(index);
        var article = new MarkdownPresenter { FollowLinkCommand = vm.FollowLink, MaxWidth = 850 }; article.Bind(MarkdownPresenter.TextProperty, new Binding("Markdown"));
        var scroll = NativeUi.Scroll(article); Grid.SetColumn(scroll, 1); grid.Children.Add(scroll);
        Content = NativeUi.Page(vm.Text, "guide", "nativeGuideHint", grid);
    }
}
