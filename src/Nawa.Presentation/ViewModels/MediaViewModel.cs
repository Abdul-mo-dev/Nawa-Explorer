using System.Collections.ObjectModel;
using System.Net;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Nawa.Presentation.Infrastructure;
using Nawa.Presentation.Models;
using Nawa.Presentation.Services;

namespace Nawa.Presentation.ViewModels;

public sealed class MediaResultViewModel : ObservableObject
{
    private byte[]? _preview;
    private string _previewError = "";
    public MediaResultViewModel(MediaItem item) { Item = item; if (item.Base64.Length > 0) _preview = Convert.FromBase64String(item.Base64); }
    public MediaItem Item { get; }
    public string Title => Item.Title;
    public string Description => Item.RevisedPrompt.Length > 0 ? Item.RevisedPrompt : WebUtility.HtmlDecode(Regex.Replace(Item.Attribution, "<[^>]+>", "", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1)));
    public string License => Item.License;
    public string Source => Uri.TryCreate(Item.Source, UriKind.Absolute, out var uri) ? uri.Host : Item.Source;
    public byte[]? PreviewBytes { get => _preview; set => Set(ref _preview, value); }
    public string PreviewError { get => _previewError; set => Set(ref _previewError, value); }
}

public sealed class MediaViewModel : FeatureViewModel
{
    private string _query = "", _type = "image", _prompt = "", _modelId = "", _size = "1024x1024", _section = "search";
    private bool _transparent;
    private int _nextPage;
    public MediaViewModel(ShellViewModel shell) : base(shell)
    {
        Search = Command(async () => { Results.Clear(); await SearchPageAsync(1); }, () => Query.Trim().Length > 0);
        More = Command(async () => await SearchPageAsync(_nextPage), () => _nextPage > 0);
        Generate = Command(GenerateAsync, () => Prompt.Trim().Length > 0 && ModelId.Length > 0);
        AddReference = Command(async () =>
        {
            var paths = await Dialogs.OpenFilesAsync(new(Text["referenceImages"], Filters: [new("Images", ["png", "jpg", "jpeg", "webp"])]), true);
            if (ReferencePaths.Count + paths.Count > 4) throw new ArgumentException(Text["fourReferenceLimit"]);
            foreach (var path in paths) if (!ReferencePaths.Contains(path)) ReferencePaths.Add(path);
        }, () => ReferencePaths.Count < 4);
        RemoveReference = new(value => { if (value is string path) ReferencePaths.Remove(path); });
        SaveResult = Command(async (value, _) => { if (value is MediaResultViewModel item) await SaveAsync(item); });
        OpenSource = Command(async (value, _) => { if (value is MediaResultViewModel item && Uri.TryCreate(item.Item.Source.Length > 0 ? item.Item.Source : item.Item.Url, UriKind.Absolute, out var uri)) await Dialogs.OpenExternalAsync(uri); });
        ReferencePaths.CollectionChanged += (_, _) => AddReference.Refresh();
    }
    public ObservableCollection<ModelItem> Models => Shell.ImageModels;
    public ObservableCollection<MediaResultViewModel> Results { get; } = [];
    public ObservableCollection<MediaResultViewModel> Generated { get; } = [];
    public ObservableCollection<string> ReferencePaths { get; } = [];
    public string Section { get => _section; set => Set(ref _section, value); }
    public string Query { get => _query; set { if (Set(ref _query, value)) Search.Refresh(); } }
    public string MediaType { get => _type; set => Set(ref _type, value is "audio" ? "audio" : "image"); }
    public string Prompt { get => _prompt; set { if (Set(ref _prompt, value)) Generate.Refresh(); } }
    public string ModelId { get => _modelId; set { if (Set(ref _modelId, value)) Generate.Refresh(); } }
    public string Size { get => _size; set => Set(ref _size, value); }
    public bool TransparentBackground { get => _transparent; set => Set(ref _transparent, value); }
    public IReadOnlyList<string> Sizes { get; } = ["1024x1024", "1536x1024", "1024x1536"];
    public AsyncCommand Search { get; }
    public AsyncCommand More { get; }
    public AsyncCommand Generate { get; }
    public AsyncCommand AddReference { get; }
    public RelayCommand RemoveReference { get; }
    public AsyncCommand SaveResult { get; }
    public AsyncCommand OpenSource { get; }
    public void InitializeDefaultModel() { if (!Models.Any(item => item.Id == ModelId)) ModelId = Models.FirstOrDefault(item => item.Id == Shell.Preferences.Text("imageModelId"))?.Id ?? Models.FirstOrDefault()?.Id ?? ""; }
    private async Task SearchPageAsync(int page)
    {
        var response = await CallAsync("media.search", new() { ["query"] = Query, ["type"] = MediaType, ["page"] = page });
        var added = response?["results"].Objects().Select(item => new MediaResultViewModel(MediaItem.From(item))).ToArray() ?? [];
        foreach (var item in added) Results.Add(item);
        _nextPage = response.Int("nextPage"); More.Refresh();
        if (MediaType == "image")
        {
            foreach (var item in added.Take(20))
            {
                try { var data = await CallAsync("media.fetch", new() { ["url"] = item.Item.Thumbnail.Length > 0 ? item.Item.Thumbnail : item.Item.Url }); item.PreviewBytes = Convert.FromBase64String(data.Text("base64")); }
                catch (Exception error) { item.PreviewError = error.Message; }
            }
        }
    }
    private async Task GenerateAsync()
    {
        var references = new JsonArray();
        foreach (var path in ReferencePaths)
        {
            if (new FileInfo(path).Length > 16 * 1024 * 1024) throw new IOException(Text["referenceSizeLimit"]);
            var mime = System.IO.Path.GetExtension(path).ToLowerInvariant() switch { ".jpg" or ".jpeg" => "image/jpeg", ".webp" => "image/webp", ".png" => "image/png", _ => throw new ArgumentException(Text["invalidImageFormat"]) };
            references.Add("data:" + mime + ";base64," + Convert.ToBase64String(await File.ReadAllBytesAsync(path)));
        }
        var response = await CallAsync("media.generate", new() { ["modelId"] = ModelId, ["prompt"] = Prompt, ["size"] = Size, ["referenceImageUrls"] = references, ["transparentBackground"] = TransparentBackground });
        Generated.ReplaceWith((response?["images"]).Objects().Select(item => new MediaResultViewModel(MediaItem.From(item) with { Title = Prompt })));
        foreach (var item in Generated.Where(item => item.PreviewBytes is null))
        {
            try { var result = await CallAsync("media.fetch", new() { ["url"] = item.Item.Url }); item.PreviewBytes = Convert.FromBase64String(result.Text("base64")); }
            catch (Exception error) { item.PreviewError = error.Message; }
        }
    }
    private async Task SaveAsync(MediaResultViewModel item)
    {
        var path = await Dialogs.SaveFileAsync(new(Text["save"], item.Item.Base64.Length > 0 ? "nawa-image.png" : System.IO.Path.GetFileName(Uri.TryCreate(item.Item.Url, UriKind.Absolute, out var uri) ? uri.LocalPath : "media")));
        if (path is null) return;
        await CallAsync("media.download", new() { ["url"] = item.Item.Url, ["base64"] = item.Item.Base64, ["path"] = path });
        Shell.Notice = Text["saved"];
    }
}
