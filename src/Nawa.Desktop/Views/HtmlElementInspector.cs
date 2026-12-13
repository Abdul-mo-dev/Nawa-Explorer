using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Layout;
using Avalonia.Media;
using Nawa.Documents;
using Nawa.Presentation.ViewModels;

namespace Nawa.Desktop.Views;

internal sealed class HtmlElementInspector : UserControl
{
    private readonly DocumentTabViewModel vm;
    private readonly Action<string> commit;
    private readonly ListBox elements = new() { Name = "NawaHtmlElements", MinHeight = 80 };
    private readonly TextBox markup = new() { Name = "NawaHtmlElementMarkup", AcceptsReturn = true, AcceptsTab = true, TextWrapping = TextWrapping.Wrap, MinHeight = 90, MaxHeight = 230, FontFamily = FontFamily.Parse("Cascadia Code,Consolas,monospace") };
    private readonly TextBox style = new() { Name = "NawaHtmlElementStyle", AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 44, MaxHeight = 100, FontSize = 12 };
    private readonly TextBlock title = new() { FontSize = 12, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap };
    private string selectedSource = "";
    public HtmlSourceElement? Selected => elements.SelectedItem as HtmlSourceElement;
    public event Action<HtmlSourceElement>? SelectedElement;

    public HtmlElementInspector(DocumentTabViewModel model, Action<string> commitEdit)
    {
        vm = model; commit = commitEdit; Name = "NawaHtmlElementInspector"; Width = 265; MinWidth = 180;
        elements.ItemTemplate = new FuncDataTemplate<HtmlSourceElement>((item, _) => new TextBlock { Text = item?.Label, FontSize = 11, TextTrimming = TextTrimming.CharacterEllipsis });
        elements.SelectionChanged += (_, _) =>
        {
            if (Selected is not { } item) return;
            selectedSource = vm.Content; title.Text = "<" + item.Tag + ">"; markup.Text = item.InnerHtml; style.Text = item.Style; SelectedElement?.Invoke(item);
        };
        var actions = new StackPanel { Spacing = 5, Margin = new(8), Children = { title, markup,
            Action(L("Apply content", "内容を適用", "تطبيق المحتوى"), () => ReplaceContent(markup.Text ?? "")),
            new TextBlock { Text = "CSS", FontSize = 11 }, style,
            Action(L("Apply style", "スタイルを適用", "تطبيق النمط"), () => Apply(element => HtmlElementEditing.SetStyle(selectedSource, element, style.Text ?? ""))),
            Action(L("Ask Nawa about element", "要素を Nawa に質問", "اسأل نوى عن العنصر"), async () => await vm.StartEditorTaskAsync(L("Improve this HTML element while preserving the surrounding page design. Show the proposed change.", "周囲のページデザインを保ちながら、この HTML 要素の改善案を示してください。", "حسن عنصر HTML هذا مع الحفاظ على تصميم الصفحة المحيط واعرض التغيير المقترح."), true)) } };
        var root = new Grid { RowDefinitions = new("*,Auto") }; root.Children.Add(elements); Grid.SetRow(actions, 1); root.Children.Add(actions); Content = root;
        Refresh();
    }
    private string L(string en, string ja, string ar) => vm.Text.Language switch { "ja" => ja, "ar" => ar, _ => en };
    private Button Action(string label, Func<Task> action) { var button = new Button { Content = label, HorizontalAlignment = HorizontalAlignment.Stretch, FontSize = 11, Padding = new(6, 3), MinHeight = 24 }; button.Click += async (_, _) => { try { await action(); } catch (Exception error) { vm.ReportError(error); } }; return button; }
    public void Refresh(int? selectStart = null)
    {
        var start = selectStart ?? Selected?.Start; var values = HtmlElementEditing.Read(vm.Content); elements.ItemsSource = values;
        if (start is int position) elements.SelectedItem = values.FirstOrDefault(item => item.Start == position);
    }
    public void Select(int start) { if (elements.ItemsSource is IReadOnlyList<HtmlSourceElement> items) elements.SelectedItem = items.FirstOrDefault(item => item.Start == start); }
    public Task ReplaceContent(string content) => Apply(element => HtmlElementEditing.SetInnerHtml(selectedSource, element, content));
    private Task Apply(Func<HtmlSourceElement, string> edit)
    {
        if (!vm.CanSave || Selected is not { } element) throw new InvalidOperationException(L("Choose an editable element first.", "編集する要素を選択してください。", "اختر عنصراً قابلاً للتحرير أولاً."));
        if (selectedSource != vm.Content) throw new InvalidOperationException(L("The page changed. Select the element again.", "ページが変更されました。要素を選び直してください。", "تغيرت الصفحة. حدد العنصر مجدداً."));
        commit(edit(element)); Refresh(element.Start); return Task.CompletedTask;
    }
}
