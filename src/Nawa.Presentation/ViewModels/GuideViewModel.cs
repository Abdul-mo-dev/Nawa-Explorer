using System.Collections.ObjectModel;
using Nawa.Presentation.Infrastructure;
using Nawa.Presentation.Models;

namespace Nawa.Presentation.ViewModels;

public sealed class GuideViewModel : FeatureViewModel
{
    private GuideTopic[] _all = [];
    private string _query = "", _markdown = "", _topic = "getting-started", _title = "", _language = "";
    public GuideViewModel(ShellViewModel shell) : base(shell)
    {
        OpenTopic = Command(async (value, _) => { if (value is GuideTopic item) await NavigateAsync(item.Id); else if (value is string id) await NavigateAsync(id); });
        FollowLink = Command(async (value, _) => await FollowLinkAsync(value?.ToString() ?? ""));
    }
    public ObservableCollection<GuideTopic> Topics { get; } = [];
    public string Query { get => _query; set { if (Set(ref _query, value)) Filter(); } }
    public string TopicId { get => _topic; private set => Set(ref _topic, value); }
    public string Title { get => _title; private set => Set(ref _title, value); }
    public string Markdown { get => _markdown; private set => Set(ref _markdown, value); }
    public AsyncCommand OpenTopic { get; }
    public AsyncCommand FollowLink { get; }
    public async Task LoadAsync()
    {
        if (_language != Text.Language || _all.Length == 0)
        {
            _all = (await CallAsync("guide.topics", new() { ["language"] = Text.Language })).Objects().Select(GuideTopic.From).ToArray();
            _language = Text.Language; Filter();
        }
        await NavigateAsync(TopicId);
    }
    public Task ReloadLanguageAsync() { _language = ""; return LoadAsync(); }
    public async Task NavigateAsync(string id)
    {
        var article = await CallAsync("guide.get", new() { ["topic"] = id, ["language"] = Text.Language });
        TopicId = id; Title = article.Text("title"); Markdown = article.Text("markdown");
    }
    public async Task FollowLinkAsync(string link)
    {
        if (link.StartsWith("help://", StringComparison.OrdinalIgnoreCase)) { await NavigateAsync(link[7..].Split('#')[0]); return; }
        if (Uri.TryCreate(link, UriKind.Absolute, out var uri))
        {
            if (uri.Scheme is "http" or "https") await Dialogs.OpenExternalAsync(uri);
            return;
        }
        var topic = link.Split('#')[0].Replace(".md", "", StringComparison.OrdinalIgnoreCase);
        if (_all.Any(item => item.Id == topic)) await NavigateAsync(topic);
    }
    private void Filter() => Topics.ReplaceWith(_all.Where(item => Query.Length == 0 || item.Title.Contains(Query, StringComparison.CurrentCultureIgnoreCase) || item.SearchText.Contains(Query, StringComparison.CurrentCultureIgnoreCase)));
}
