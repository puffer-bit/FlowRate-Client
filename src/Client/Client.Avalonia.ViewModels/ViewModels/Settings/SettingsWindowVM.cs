using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Linq;
using System.Reactive.Linq;
using System.Reactive.Threading.Tasks;
using System.Threading.Tasks;
using Client.Application.Ports;
using Client.Application.Ports.Repositories;
using Client.Application.Settings;
using Client.Application.Settings.Search;
using Client.Application.Sounds;
using Client.Avalonia.Localization;
using Client.Services;
using Client.Tools.AppInfo;
using Client.ViewModels.Dialogs;
using Client.ViewModels.Settings.Pages;
using ReactiveUI;

using Result = Client.ViewModels.Dialogs.Result;
using RxVoid = ReactiveUI.Primitives.RxVoid;

namespace Client.ViewModels.Settings;

public class SettingsWindowVM : ReactiveObject, IDisposable
{
    /// <summary>
    /// The first tab is shown: the window has its list of tabs and stops showing that it loads.
    /// The other tabs may still be loading.
    /// </summary>
    public bool IsLoaded
    {
        get;
        set
        {
            this.RaiseAndSetIfChanged(ref field, value);
            this.RaisePropertyChanged(nameof(IsSettingLoading));
        }
    }

    /// <summary>
    /// The tab whose page is shown: <see cref="SelectedSetting"/> once it has loaded. A page never
    /// sees its view model before that, so it does not write the defaults back into it.
    /// </summary>
    public ISettingVM? DisplayedSetting
    {
        get;
        private set
        {
            this.RaiseAndSetIfChanged(ref field, value);
            this.RaisePropertyChanged(nameof(IsSettingLoading));
        }
    }

    /// <summary>The picked tab is still loading, or nothing is shown yet.</summary>
    public bool IsSettingLoading => !IsLoaded || !ReferenceEquals(SelectedSetting, DisplayedSetting);

    public ObservableCollection<ISettingVM> SettingList { get; } = new();

    /// <summary>
    /// The keys of the sections that are collapsed on the tabs. The view changes the collection as
    /// the sections are collapsed and shown, and every change is saved.
    /// </summary>
    public ObservableCollection<string> CollapsedSections { get; } = new();

    public ReactiveCommand<RxVoid, RxVoid> CloseCommand { get; init; }
    public ReactiveCommand<RxVoid, RxVoid> ResetAllSettingsCommand { get; init; }

    public Interaction<RxVoid, RxVoid> CloseWindow { get; init; }
    public Interaction<MessageBoxVM, Result> ShowMessageBox { get; init; }

    public ISettingVM? SelectedSetting
    {
        get;
        set
        {
            // The two selections set each other, and stop once they agree
            if (ReferenceEquals(field, value))
                return;

            this.RaiseAndSetIfChanged(ref field, value);
            this.RaisePropertyChanged(nameof(IsSettingLoading));
            _displaying = DisplayWhenLoadedAsync(value);

            // The line of the tab, unless one of its sub-items is picked already
            if (SelectedNavigationItem?.Setting != value)
                SelectedNavigationItem = NavigationItems.FirstOrDefault(line => line.Setting == value && !line.IsSubItem);

            // Only the open tab shows its sub-items
            foreach (var line in NavigationItems.Where(line => line.HasSubItems))
                line.IsExpanded = line.Setting == value;
        }
    }

    /// <summary>
    /// The lines of the list of tabs: <see cref="SettingList"/>, with the sub-items of each tab under it.
    /// </summary>
    public IReadOnlyList<SettingNavItemVM> NavigationItems { get; private set; } = [];

    public SettingNavItemVM? SelectedNavigationItem
    {
        get;
        set
        {
            if (ReferenceEquals(field, value))
                return;

            this.RaiseAndSetIfChanged(ref field, value);
            if (value == null)
                return;

            SelectedSetting = value.Setting;
            ShowSection(value);
        }
    }

    /// <summary>
    /// Scrolls the page to the section a sub-item leads to; the view calls it again when the sub-item
    /// that is picked already is clicked.
    /// </summary>
    public void ShowSection(SettingNavItemVM item)
    {
        if (item.Anchor is { } anchor)
            _ = ShowOnPageAsync(item.Setting, anchor.SectionKey);
    }

    // Scrolls once the page of the tab is shown, unless another tab has been picked meanwhile
    private async Task ShowOnPageAsync(ISettingVM setting, string key)
    {
        await _displaying;
        if (ReferenceEquals(DisplayedSetting, setting))
            await ShowSetting.Handle(key);
    }

    /// <summary>
    /// What is typed into the search field. While it is not blank, the list of tabs gives way to
    /// <see cref="SearchResults"/>.
    /// </summary>
    public string? SearchQuery
    {
        get;
        set
        {
            this.RaiseAndSetIfChanged(ref field, value);
            UpdateSearchResults();
        }
    }

    public IReadOnlyList<SettingSearchResultVM> SearchResults
    {
        get;
        private set => this.RaiseAndSetIfChanged(ref field, value);
    } = [];

    public bool IsSearching => !string.IsNullOrWhiteSpace(SearchQuery);
    public bool HasNoSearchResults => IsSearching && SearchResults.Count == 0;

    /// <summary>
    /// The result picked in the list: picking one opens its tab and shows the setting.
    /// </summary>
    public SettingSearchResultVM? SelectedSearchResult
    {
        get;
        set
        {
            this.RaiseAndSetIfChanged(ref field, value);
            if (value != null)
                _ = ShowSearchResult(value);
        }
    }

    /// <summary>
    /// Asks the view to scroll to the setting with the given key on the tab that has just been opened,
    /// or to the header of a section, given its key.
    /// </summary>
    public Interaction<string, RxVoid> ShowSetting { get; } = new();

    private readonly ICollapsedSectionsRepository _collapsedSectionsRepository;

    // The loading of each tab, started together when the window opens
    private readonly Dictionary<ISettingVM, Task> _loads = new();

    // Waits for the picked tab to load and then shows it
    private Task _displaying = Task.CompletedTask;

    // The last save of a collapsed section. The next one waits for it, so they land in the order they were made
    private Task _collapsedSectionSaving = Task.CompletedTask;

    // Built on the first search and again after the language changed
    private IReadOnlyList<SettingSearchResultVM>? _searchIndex;

    public bool IsReset
    {
        get;
        set => this.RaiseAndSetIfChanged(ref field, value);
    }

    public SettingsWindowVM(
        IAccountingService accountingService,
        IDatabaseSecurityService databaseSecurity,
        IAppearanceService appearanceService,
        IBehaviorService behaviorService,
        IStorageService storageService,
        IVideoService videoService,
        IMediaTransferService mediaTransferService,
        IMediaCapabilities mediaCapabilities,
        IAudioService audioService,
        IMicrophoneTester microphoneTester,
        ISoundService soundService,
        ISoundPackCatalog soundPackCatalog,
        IDebugAndLogService debugAndLogService,
        IPlatformSpecificService platformSpecificService,
        IHotKeysService hotKeysService,
        IThemeService themeService,
        ILanguageService languageService,
        ICollapsedSectionsRepository collapsedSectionsRepository,
        IReleaseNotesSource releaseNotes,
        Client.Application.Sync.IAccountBackupService? backups = null,
        Client.Application.Attenuation.IAttenuationService? attenuation = null)
    {
        _collapsedSectionsRepository = collapsedSectionsRepository;
        CloseWindow = new Interaction<RxVoid, RxVoid>();
        ShowMessageBox = new Interaction<MessageBoxVM, Result>();

        CloseCommand = ReactiveCommand.CreateFromTask(CloseAsync);
        ResetAllSettingsCommand = ReactiveCommand.CreateFromTask(ResetAllSettings);

        SettingList.Add(new AccountingControlVM(accountingService, databaseSecurity, backups));
        var behavior = new BehaviorControlVM(behaviorService, accountingService);
        SettingList.Add(behavior);
        var transfer = new MediaTransferVM(mediaTransferService);
        SettingList.Add(new AudioControlVM(audioService, microphoneTester, soundService, soundPackCatalog, attenuation, transfer));
        SettingList.Add(new VideoControlVM(videoService, mediaCapabilities, transfer));
        SettingList.Add(new AppearanceControlVM(appearanceService, themeService));
        SettingList.Add(new StorageControlVM(storageService, debugAndLogService));
        SettingList.Add(new HotKeysControlVM(hotKeysService));
        SettingList.Add(new PlatformSpecificControlVM(platformSpecificService));
        SettingList.Add(new DebugAndLogsControlVM(debugAndLogService));
        SettingList.Add(new ExperimentalControlVM(appearanceService));
        SettingList.Add(new AboutControlVM(AppInformation.GetClientBuildVersion(), releaseNotes, updatePreferences: behavior));

        Strings.LanguageChanged += OnLanguageChanged;

        foreach (var setting in SettingList)
            setting.PropertyChanged += OnSettingPropertyChanged;

        NavigationItems = SettingNavItemVM.Build(SettingList);

        _ = LoadAllSettings();
    }

    private void OnLanguageChanged()
    {
        foreach (var setting in SettingList)
            setting.RaisePropertyChanged(nameof(ISettingVM.Name));
        foreach (var line in NavigationItems)
            line.RaisePropertyChanged(nameof(SettingNavItemVM.Name));

        // The index holds the texts of the previous language
        _searchIndex = null;
        if (IsSearching)
            UpdateSearchResults();
    }

    // A tab may show other settings, as the audio one for another engine of the voice. Its own
    // change is waited for, not the cause of it, so the index is built from the new entries
    private void OnSettingPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(ISettingVM.SearchEntries))
            return;

        _searchIndex = null;
        if (IsSearching)
            UpdateSearchResults();
    }

    // The tab to open once the settings are loaded, as a link asks for
    private SettingTabType? _tabToShow;
    // And the section of it to slide to, once the view is there to do it
    private string? _sectionToShow;

    /// <summary>Opens a tab, as a link into the settings asks; once loaded if they are not yet.</summary>
    public void ShowTab(SettingTabType type, string? sectionKey = null)
    {
        _sectionToShow = sectionKey;
        // Taken by the loading when it has not picked the first tab yet. It may have already: the
        // collapsed sections it reads before can be there at once, while the window is being created
        _tabToShow = type;
        if (SelectedSetting == null)
            return;

        if (SettingList.FirstOrDefault(tab => tab.Type == type && tab.IsEnabled) is { } setting)
            SelectedSetting = setting;
    }

    /// <summary>
    /// Picks the sub-item of the section a link named, which slides the page to it. The view calls it once
    /// the settings are loaded and shown: before that there is nothing to scroll.
    /// </summary>
    public void ShowLinkedSection()
    {
        var item = NavigationItems.FirstOrDefault(line => line.Setting == SelectedSetting
                                                          && line.Anchor?.SectionKey == _sectionToShow
                                                          && line.IsSubItem);
        _sectionToShow = null;
        if (item != null)
            SelectedNavigationItem = item;
    }

    // The window opens as soon as the tab it shows first has loaded; a slow tab, as the audio one
    // reaching the sound server, holds up only itself
    private async Task LoadAllSettings()
    {
        foreach (var setting in SettingList)
            _loads[setting] = TaskObservableExtensions.ToTask(setting.LoadCommand.Execute());

        // Before the first tab is shown, so that it opens with its sections as they were left
        foreach (var key in await _collapsedSectionsRepository.GetAsync())
            CollapsedSections.Add(key);
        CollapsedSections.CollectionChanged += OnCollapsedSectionsChanged;

        SelectedSetting = SettingList.FirstOrDefault(c => c.IsEnabled && (_tabToShow == null || c.Type == _tabToShow))
                          ?? SettingList.FirstOrDefault(c => c.IsEnabled);
        // Another tab may be picked meanwhile, as by a link: the window waits for the one it ends up with
        Task shown;
        do
        {
            shown = _displaying;
            await shown;
        } while (shown != _displaying);

        IsLoaded = true;
    }

    // A tab that failed to load is shown all the same, with what it has, rather than never
    private async Task DisplayWhenLoadedAsync(ISettingVM? setting)
    {
        if (setting != null && _loads.TryGetValue(setting, out var load) && !load.IsCompleted)
            await load.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing | ConfigureAwaitOptions.ContinueOnCapturedContext);

        if (ReferenceEquals(SelectedSetting, setting))
            DisplayedSetting = setting;
    }

    /// <summary>
    /// Completes once the tab has loaded, whether or not that went well; at once for a tab that has.
    /// </summary>
    public Task WhenLoaded(ISettingVM setting) => _loads.TryGetValue(setting, out var load)
        ? load.ContinueWith(_ => { }, TaskContinuationOptions.ExecuteSynchronously)
        : Task.CompletedTask;

    private Task WhenAllLoaded() => Task.WhenAll(_loads.Values)
        .ContinueWith(_ => { }, TaskContinuationOptions.ExecuteSynchronously);

    private void OnCollapsedSectionsChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        foreach (string key in e.OldItems ?? Array.Empty<string>())
            _collapsedSectionSaving = SaveCollapsedSection(_collapsedSectionSaving, key, false);
        foreach (string key in e.NewItems ?? Array.Empty<string>())
            _collapsedSectionSaving = SaveCollapsedSection(_collapsedSectionSaving, key, true);
    }

    private async Task SaveCollapsedSection(Task previous, string key, bool isCollapsed)
    {
        // A save that failed does not hold back the ones after it
        await previous.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        await _collapsedSectionsRepository.SetAsync(key, isCollapsed);
    }

    private void UpdateSearchResults()
    {
        // Tabs that cannot be opened are not searched either
        _searchIndex ??= SettingList
            .Where(tab => tab.IsEnabled)
            .SelectMany(tab => tab.SearchEntries.Select(entry => new SettingSearchResultVM(tab, entry)))
            .ToArray();

        SelectedSearchResult = null;
        SearchResults = SettingsSearch.Find(SearchQuery, _searchIndex, result => result.Entry);

        this.RaisePropertyChanged(nameof(IsSearching));
        this.RaisePropertyChanged(nameof(HasNoSearchResults));
    }

    /// <summary>
    /// Opens the first result, as Enter in the search field does.
    /// </summary>
    public void ShowFirstSearchResult()
    {
        if (SearchResults.Count > 0)
            SelectedSearchResult = SearchResults[0];
    }

    private async Task ShowSearchResult(SettingSearchResultVM result)
    {
        SelectedSetting = result.Tab;
        await ShowOnPageAsync(result.Tab, result.Entry.Key);
    }

    private async Task CloseAsync()
    {
        await CloseWindow.Handle(RxVoid.Default);
    }

    private async Task ResetAllSettings()
    {
        if (await ShowMessageBox.Handle(new MessageBoxVM(Icon.Warning, Buttons.YesNo,
                Strings.Get("settings.reset.question"), Strings.Get("common.warning"))) == Result.Yes)
        {
            // A tab still loading would put back what it read over the defaults
            await WhenAllLoaded();
            foreach (var setting in SettingList)
            {
                await setting.ResetAllAsync();
            }
            IsReset = true;
        }
    }

    public void Dispose()
    {
        Strings.LanguageChanged -= OnLanguageChanged;

        foreach (var setting in SettingList)
            setting.PropertyChanged -= OnSettingPropertyChanged;

        CollapsedSections.CollectionChanged -= OnCollapsedSectionsChanged;

        foreach (var setting in SettingList.OfType<IDisposable>())
        {
            setting.Dispose();
        }
    }
}
