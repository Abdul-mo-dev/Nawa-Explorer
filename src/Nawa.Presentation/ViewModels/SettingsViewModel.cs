using System.Collections.ObjectModel;
using System.Runtime.CompilerServices;
using Nawa.Presentation.Infrastructure;
using Nawa.Presentation.Services;

namespace Nawa.Presentation.ViewModels;

public abstract class SettingsSectionViewModel(ShellViewModel shell, string key, string titleKey) : FeatureViewModel(shell)
{
    private bool _dirty, _loading;
    public string Key { get; } = key;
    public string Title => Text[titleKey];
    protected virtual bool AdditionalUnsavedChanges => false;
    public bool HasUnsavedChanges { get => _dirty || AdditionalUnsavedChanges; protected set { if (Set(ref _dirty, value)) DirtyChanged?.Invoke(); } }
    public event Action? DirtyChanged;
    protected void NotifyUnsavedChanges() { Raise(nameof(HasUnsavedChanges)); DirtyChanged?.Invoke(); }
    protected bool Draft<T>(ref T field, T value, [CallerMemberName] string? property = null)
    {
        // Native TextBox and selector controls can publish null while they attach.
        // Text properties use the saved empty string as their canonical value.
        if (value is null && typeof(T) == typeof(string)) value = (T)(object)"";
        if (!Set(ref field, value, property)) return false;
        if (!_loading) HasUnsavedChanges = true;
        return true;
    }
    protected void LoadValues(Action action) { _loading = true; try { action(); HasUnsavedChanges = false; } finally { _loading = false; } }
    public abstract Task LoadAsync();
    public abstract Task SaveAsync();
    public virtual Task DiscardAsync() => LoadAsync();
    public void NotifyLanguageChanged() => Raise(nameof(Title));
}

public sealed class SettingsViewModel : FeatureViewModel
{
    private SettingsSectionViewModel _current;
    private readonly HashSet<string> _loaded = ["general"];
    public SettingsViewModel(ShellViewModel shell) : base(shell)
    {
        General = new(shell); Models = new(shell); Connections = new(shell); Media = new(shell); Knowledge = new(shell); Integrations = new(shell); About = new(shell);
        Sections = new([General, Connections, Models, Media, Knowledge, Integrations, About]); _current = General;
        foreach (var section in Sections) section.DirtyChanged += () => { Raise(nameof(HasUnsavedChanges)); Save?.Refresh(); Discard?.Refresh(); };
        SelectSection = Command(async (value, _) => await SelectSectionAsync(value is SettingsSectionViewModel section ? section.Key : value?.ToString() ?? "general"));
        Save = Command(async () => { Shell.Error = ""; Shell.Notice = ""; await Current.SaveAsync(); Shell.Notice = Text["saved"]; }, () => Current.HasUnsavedChanges);
        Discard = Command(async () => await Current.DiscardAsync(), () => Current.HasUnsavedChanges);
    }
    public ObservableCollection<SettingsSectionViewModel> Sections { get; }
    public SettingsSectionViewModel Current { get => _current; private set { if (Set(ref _current, value)) { Raise(nameof(SelectedSection)); Save.Refresh(); Discard.Refresh(); } } }
    public string SelectedSection => Current.Key;
    public bool HasUnsavedChanges => Sections.Any(section => section.HasUnsavedChanges);
    public string Error => Shell.Error;
    public bool HasError => Shell.HasError;
    public RelayCommand DismissError => Shell.DismissError;
    public string Notice => Shell.Notice;
    public bool HasNotice => Shell.HasNotice;
    public RelayCommand DismissNotice => Shell.DismissNotice;
    public GeneralSettingsViewModel General { get; }
    public ModelSettingsViewModel Models { get; }
    public ConnectionSettingsViewModel Connections { get; }
    public MediaSettingsViewModel Media { get; }
    public KnowledgeSettingsViewModel Knowledge { get; }
    public IntegrationsSettingsViewModel Integrations { get; }
    public AboutSettingsViewModel About { get; }
    public AsyncCommand SelectSection { get; }
    public AsyncCommand Save { get; }
    public AsyncCommand Discard { get; }
    public Task InitializeAsync() => General.LoadAsync();
    public async Task<bool> SelectSectionAsync(string key)
    {
        var section = Sections.FirstOrDefault(item => item.Key == key) ?? General;
        Current = section;
        if (!_loaded.Contains(section.Key))
        {
            await section.LoadAsync();
            _loaded.Add(section.Key);
        }
        return true;
    }
    public async Task<bool> CanCloseAsync()
    {
        foreach (var section in Sections.Where(item => item.HasUnsavedChanges).ToArray()) if (!await ResolveDraftAsync(section)) return false;
        return true;
    }
    private async Task<bool> ResolveDraftAsync(SettingsSectionViewModel section)
    {
        if (!section.HasUnsavedChanges) return true;
        switch (await Dialogs.ConfirmSaveAsync(section.Title, Text["unsavedSettingsHint"]))
        {
            case SaveChangesDecision.Save: await section.SaveAsync(); return !section.HasUnsavedChanges;
            case SaveChangesDecision.Discard: await section.DiscardAsync(); return true;
            default: return false;
        }
    }
    public void RefreshSavedPreferences()
    {
        if (!General.HasUnsavedChanges) General.ReloadSavedValues();
        if (!Media.HasUnsavedChanges) Media.ReloadSavedValues();
        if (!Knowledge.HasUnsavedChanges) Knowledge.ReloadSavedValues();
    }
    public void NotifyLanguageChanged() { foreach (var section in Sections) section.NotifyLanguageChanged(); Raise(nameof(Current)); }
    public void NotifyFeedback() { Raise(nameof(Error)); Raise(nameof(HasError)); Raise(nameof(Notice)); Raise(nameof(HasNotice)); }
}
