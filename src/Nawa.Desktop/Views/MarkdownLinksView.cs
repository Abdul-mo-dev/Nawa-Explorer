using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Nawa.Desktop.Controls;
using Nawa.Documents;
using Nawa.Presentation.ViewModels;

namespace Nawa.Desktop.Views;

/// <summary>Native link graph and navigable incoming/outgoing links for the current Markdown workspace.</summary>
internal sealed class MarkdownLinksView : UserControl
{
    private readonly DocumentTabViewModel vm;
    private readonly TextBlock status = new() { TextWrapping = TextWrapping.Wrap };
    private readonly ContentControl graphHost = new();
    private readonly StackPanel incoming = new() { Spacing = 6 }, outgoing = new() { Spacing = 6 }, missing = new() { Spacing = 6 };
    private readonly TabControl modes = new() { Name = "NawaMarkdownLinkModes" };
    private CancellationTokenSource? scan;
    private long generation;
    private bool loaded;

    public MarkdownLinksView(DocumentTabViewModel model)
    {
        vm = model; Name = "NawaMarkdownLinks";
        var refresh = new Button { Content = L("Refresh links", "リンクを更新", "تحديث الروابط"), Name = "NawaRefreshMarkdownLinks" };
        refresh.Click += async (_, _) => await RefreshAsync();
        var root = new Grid { RowDefinitions = new("Auto,Auto,*"), Margin = new(12) };
        root.Children.Add(NativeUi.Wrap(refresh, new TextBlock { Text = L("Uses this editor's unsaved source; other documents are read from disk.", "この文書は未保存のソースを使用し、他の文書はディスクから読み取ります。", "يستخدم المصدر غير المحفوظ لهذا المحرر، ويقرأ المستندات الأخرى من القرص."), TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center }));
        status.Margin = new(0, 8); Grid.SetRow(status, 1); root.Children.Add(status);
        modes.Items.Add(new TabItem { Header = L("Graph", "グラフ", "الرسم البياني"), Content = Scroll(graphHost) });
        modes.Items.Add(new TabItem { Header = L("Backlinks", "バックリンク", "الروابط الواردة"), Content = Scroll(incoming) });
        modes.Items.Add(new TabItem { Header = L("Outgoing links", "送信リンク", "الروابط الصادرة"), Content = Scroll(outgoing) });
        modes.Items.Add(new TabItem { Header = L("Unresolved", "未解決", "غير المحلولة"), Content = Scroll(missing) });
        Grid.SetRow(modes, 2); root.Children.Add(modes); Content = root;
        AttachedToVisualTree += async (_, _) => { if (!loaded) await RefreshAsync(); };
        DetachedFromVisualTree += (_, _) => { scan?.Cancel(); scan?.Dispose(); scan = null; generation++; loaded = false; };
    }
    private string L(string en, string ja, string ar) => vm.Text.Language switch { "ja" => ja, "ar" => ar, _ => en };
    private static ScrollViewer Scroll(Control content) => new() { Content = content, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, Margin = new(6) };
    public void SelectBacklinks(bool value) => modes.SelectedIndex = value ? 1 : 0;
    public void MarkStale() { loaded = false; status.Text = L("Source changed. Refresh links to update this view.", "ソースが変更されました。リンクを更新してください。", "تغير المصدر. حدّث الروابط لتحديث العرض."); }

    public async Task RefreshAsync()
    {
        scan?.Cancel(); scan?.Dispose(); scan = new(); var token = scan.Token; var request = ++generation;
        if (string.IsNullOrWhiteSpace(vm.Path) || string.IsNullOrWhiteSpace(vm.MarkdownWorkspaceRoot))
        {
            graphHost.Content = null; incoming.Children.Clear(); outgoing.Children.Clear(); missing.Children.Clear();
            status.Text = L("Save this Markdown document to inspect its folder's links.", "フォルダーのリンクを調べるには、この Markdown 文書を保存してください。", "احفظ مستند Markdown هذا لفحص روابط مجلده."); return;
        }
        status.Text = L("Reading Markdown links…", "Markdown のリンクを読み込み中…", "قراءة روابط Markdown…");
        var path = vm.Path; var revision = vm.DraftGeneration;
        try
        {
            var result = await MarkdownWorkspaceLinks.ScanAsync(vm.MarkdownWorkspaceRoot, path, vm.Content, token);
            if (token.IsCancellationRequested || request != generation) return;
            if (revision != vm.DraftGeneration || vm.Path != path) { MarkStale(); return; }
            Render(result); loaded = true;
        }
        catch (OperationCanceledException) { }
        catch (Exception error) { if (request == generation) status.Text = error.Message; }
    }

    private void Render(MarkdownLinkGraph result)
    {
        var comparer = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        var nodes = result.Nodes.ToDictionary(node => node.Path, comparer);
        var fromCurrent = result.Edges.Where(edge => comparer.Equals(edge.From, result.CurrentPath)).ToArray();
        var toCurrent = result.Edges.Where(edge => comparer.Equals(edge.To, result.CurrentPath)).ToArray();
        incoming.Children.Clear(); outgoing.Children.Clear(); missing.Children.Clear();
        foreach (var edge in toCurrent) incoming.Children.Add(Open(nodes[edge.From]));
        foreach (var edge in fromCurrent) outgoing.Children.Add(Open(nodes[edge.To]));
        foreach (var link in result.Unresolved.Where(link => comparer.Equals(link.From, result.CurrentPath))) missing.Children.Add(new TextBlock { Text = link.Target, TextWrapping = TextWrapping.Wrap });
        Empty(incoming, L("No incoming links in the scanned documents.", "読み取った文書にバックリンクはありません。", "لا توجد روابط واردة في المستندات المفحوصة."));
        Empty(outgoing, L("No local Markdown links in this document.", "この文書にローカル Markdown へのリンクはありません。", "لا توجد روابط Markdown محلية في هذا المستند."));
        Empty(missing, L("No unresolved local links in this document.", "この文書に未解決のローカルリンクはありません。", "لا توجد روابط محلية غير محلولة في هذا المستند."));
        var preferred = new[] { result.CurrentPath }.Concat(toCurrent.Select(edge => edge.From)).Concat(fromCurrent.Select(edge => edge.To)).Concat(result.Nodes.Select(node => node.Path)).Distinct(comparer).Where(nodes.ContainsKey).Take(60).ToArray();
        var ids = preferred.Select((path, index) => (path, id: "N" + index)).ToDictionary(item => item.path, item => item.id, comparer);
        var diagram = new StringBuilder("```mermaid\nflowchart TD\n");
        foreach (var path in preferred) diagram.Append("    ").Append(ids[path]).Append("[\"").Append(Label(nodes[path].Title)).Append("\"]\n");
        foreach (var edge in result.Edges.Where(edge => ids.ContainsKey(edge.From) && ids.ContainsKey(edge.To)).Take(160)) diagram.Append("    ").Append(ids[edge.From]).Append(" --> ").Append(ids[edge.To]).Append('\n');
        diagram.Append("```\n");
        var graph = new StackPanel { Spacing = 10 };
        if (preferred.Length > 0) graph.Children.Add(new MarkdownPresenter { Text = diagram.ToString(), AllowRemoteImages = false });
        graph.Children.Add(new TextBlock { Text = L("Open a document", "文書を開く", "فتح مستند"), FontWeight = FontWeight.SemiBold });
        foreach (var path in preferred) graph.Children.Add(Open(nodes[path]));
        graphHost.Content = graph;
        status.Text = L($"{result.Nodes.Count} documents · {result.Edges.Count} links · {result.Unresolved.Count} unresolved in the scan", $"文書 {result.Nodes.Count} 件 · リンク {result.Edges.Count} 件 · 未解決 {result.Unresolved.Count} 件", $"{result.Nodes.Count} مستندات · {result.Edges.Count} روابط · {result.Unresolved.Count} غير محلولة في الفحص") +
            (result.Nodes.Count > 60 || result.Edges.Count > 160 ? "\n" + L("Graph drawing is limited to 60 documents and 160 links; backlink lists use the complete bounded scan.", "描画は文書 60 件・リンク 160 件までです。バックリンク一覧にはスキャン結果全体を使用します。", "يقتصر الرسم على 60 مستندًا و160 رابطًا؛ تستخدم قوائم الروابط الواردة كامل نتائج الفحص المحدود.") : "") +
            (result.Warnings.Count > 0 ? "\n" + string.Join("\n", result.Warnings) : "");
        ToolTip.SetTip(status, result.Root);
    }
    private Button Open(MarkdownLinkNode node)
    {
        var button = new Button { Content = node.RelativePath, HorizontalContentAlignment = HorizontalAlignment.Left };
        ToolTip.SetTip(button, node.Title + "\n" + node.Path);
        button.Click += async (_, _) => { try { await vm.OpenRelatedDocumentAsync(node.Path); } catch (Exception error) { vm.ReportError(error); } };
        return button;
    }
    private static void Empty(StackPanel panel, string message) { if (panel.Children.Count == 0) panel.Children.Add(new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap }); }
    private static string Label(string text) => text.Replace('"', '\'').Replace('<', '‹').Replace('>', '›').Replace('&', '＆').Replace('\r', ' ').Replace('\n', ' ');
}
