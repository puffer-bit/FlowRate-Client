using System;
using System.IO;
using System.Linq;
using System.Reactive.Disposables;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Client.Application.Ports;
using Client.Application.Ports.Repositories;
using Client.Application.Settings;
using Client.Application.Sounds;
using Client.Avalonia.Controls.Settings;
using Client.Avalonia.Localization;
using Client.Mobile.Platform;
using Client.Mobile.Views.Common;
using Client.Services;
using Client.ViewModels.Dialogs;
using Client.ViewModels.Settings;
using Client.ViewModels.Settings.Pages;
using Client.Views.Shared;
using Microsoft.Extensions.DependencyInjection;
using ReactiveUI;

namespace Client.Mobile.Views.Settings;

/// <summary>
/// The settings on the whole screen, as the settings of a phone are: a list of categories first, and
/// a tap on one goes into its page. The pages answer the view models of the desktop tabs and show the
/// settings of them that mean something on Android.
/// </summary>
public sealed partial class SettingsView : UserControl
{
    private readonly AppearanceControlVM? _appearance;
    private readonly BehaviorControlVM? _behavior;
    private readonly AudioControlVM? _audio;
    private readonly CameraSendingControlVM? _video;
    private readonly StorageControlVM? _storage;
    private readonly DebugAndLogsControlVM? _debug;
    private readonly ExperimentalControlVM? _experimental;
    private readonly AccountingControlVM? _accounting;
    private readonly AboutControlVM? _about;
    private readonly Func<MessageBoxVM, Task<Result>>? _showMessageBox;

    // The title follows the language, which can be changed from here
    private readonly SerialDisposable _title = new();

    private TopLevel? _topLevel;
    private IActivatableLifetime? _activatable;

    // How wide the search is while it stands beside the title
    private const double CompactSearchWidth = 150;

    // The page that is open; null while the list of categories is shown
    private Control? _page;

    // What is on screen, or on its way there: the list of categories or a page
    private Control? _shown;
    private CancellationTokenSource? _transition;

    // The sections that are folded on the pages, which change the collection themselves
    private CollapsedSectionsStore? _collapsedSections;

    private readonly SettingsPageEntry[] _pages;
    private readonly SettingsSearchController _search;

    public SettingsView()
    {
        InitializeComponent();
        _pages = BuildPages();
        _search = new SettingsSearchController(_pages, SearchResults, CategoryList, NothingFound);

        // The wide search is as wide as the header, which is known after the layout and changes with the screen
        HeaderArea.SizeChanged += (_, _) => ArrangeHeader();
    }

    /// <param name="showMessageBox">Asks the user a question over the settings.</param>
    public SettingsView(IServiceProvider services, Func<MessageBoxVM, Task<Result>> showMessageBox) : this()
    {
        _showMessageBox = showMessageBox;

        _appearance = new AppearanceControlVM(
            services.GetRequiredService<IAppearanceService>(),
            services.GetRequiredService<IThemeService>());
        _behavior = new BehaviorControlVM(services.GetRequiredService<IBehaviorService>(), services.GetRequiredService<IAccountingService>());
        var transfer = new MediaTransferVM(services.GetRequiredService<IMediaTransferService>());
        _audio = new AudioControlVM(
            services.GetRequiredService<IAudioService>(),
            services.GetRequiredService<IMicrophoneTester>(),
            services.GetRequiredService<ISoundService>(),
            services.GetRequiredService<ISoundPackCatalog>(),
            services.GetService<Client.Application.Attenuation.IAttenuationService>(), transfer);
        _video = new CameraSendingControlVM(services.GetRequiredService<ICameraPreferencesRepository>(),
            services.GetRequiredService<IMediaCapabilities>(), transfer);
        _storage = new StorageControlVM(services.GetRequiredService<IStorageService>(),
            services.GetRequiredService<IDebugAndLogService>());
        _debug = new DebugAndLogsControlVM(services.GetRequiredService<IDebugAndLogService>());
        _experimental = new ExperimentalControlVM(services.GetRequiredService<IAppearanceService>());
        _accounting = new AccountingControlVM(services.GetRequiredService<IAccountingService>(),
            services.GetRequiredService<IDatabaseSecurityService>());

        _about = new AboutControlVM(MobilePlatform.Current?.AppVersion ?? string.Empty,
            services.GetRequiredService<IReleaseNotesSource>(), MobilePlatform.Current?.SystemDescription ?? string.Empty, _behavior);

        _accounting.ShowMessageBox.RegisterHandler(async context =>
            context.SetOutput(await showMessageBox(context.Input)));
        _storage.ShowMessageBox.RegisterHandler(async context =>
            context.SetOutput(await showMessageBox(context.Input)));
        _debug.PickArchiveTarget.RegisterHandler(async context =>
            context.SetOutput(await PickArchiveTarget(context.Input)));

        AppearancePage.DataContext = _appearance;
        BehaviorPage.DataContext = _behavior;
        AudioPage.DataContext = _audio;
        VideoPage.DataContext = _video;
        StoragePage.DataContext = _storage;
        DebugPage.DataContext = _debug;
        ExperimentalPage.DataContext = _experimental;
        AccountingPage.DataContext = _accounting;
        AboutPage.DataContext = _about;
        _pages = BuildPages();
        _search = new SettingsSearchController(_pages, SearchResults, CategoryList, NothingFound);

        _appearance.LoadCommand.Execute().Subscribe();
        _behavior.LoadCommand.Execute().Subscribe();
        _audio.LoadCommand.Execute().Subscribe();
        _video.LoadCommand.Execute().Subscribe();
        _storage.LoadCommand.Execute().Subscribe();
        _debug.LoadCommand.Execute().Subscribe();
        _experimental.LoadCommand.Execute().Subscribe();
        _accounting.LoadCommand.Execute().Subscribe();

        _collapsedSections = new CollapsedSectionsStore(services.GetRequiredService<ICollapsedSectionsRepository>());
        _ = LoadCollapsedSectionsAsync(_collapsedSections);

        _ = ShowPageAsync(null, "settings.title");
    }

    private async Task LoadCollapsedSectionsAsync(CollapsedSectionsStore collapsed)
    {
        await collapsed.LoadAsync();

        // Inherited by the pages, which open with their sections as they were left
        SettingsPage.SetCollapsedSections(this, collapsed.Keys);
    }

    private SettingsPageEntry[] BuildPages() =>
    [
        new(_appearance, AppearancePage, "settings.appearance.name"),
        new(_behavior, BehaviorPage, "settings.behavior.name"),
        new(_audio, AudioPage, "settings.audio.name"),
        new(_video, VideoPage, "settings.video.name"),
        new(_storage, StoragePage, "settings.storage.name"),
        new(_debug, DebugPage, "settings.debug.name"),
        new(_experimental, ExperimentalPage, "settings.experimental.name"),
        new(_accounting, AccountingPage, "settings.accounting.name"),
        new(_about, AboutPage, "settings.about.name")
    ];

    /// <summary>
    /// Lets go of the services the pages listen to, once the settings are closed for good.
    /// </summary>
    public void Release()
    {
        _audio?.Dispose();
        _about?.Dispose();
        _experimental?.Dispose();
        _appearance?.Dispose();
        _collapsedSections?.Dispose();
    }

    /// <summary>
    /// Raised when the user leaves the settings from the list of categories.
    /// </summary>
    public event Action? CloseRequested;

    /// <summary>
    /// Goes from a page back to the list of categories.
    /// </summary>
    /// <returns>False when the list is shown already, so there is nowhere to go back to.</returns>
    public bool TryGoBack()
    {
        if (_page != null)
        {
            _ = ShowPageAsync(null, "settings.title");
            return true;
        }

        // Leave the search before closing settings. Keep focus while Android hides the IME:
        // changing it during the predictive back animation can cancel its insets controller.
        if (SearchBox.IsFocused || !string.IsNullOrEmpty(SearchBox.Text))
        {
            BackButton.Focus();
            SearchBox.Text = string.Empty;
            return true;
        }

        return false;
    }

    private void OnSearchTextChanged(object? sender, TextChangedEventArgs e)
    {
        _search.Search(SearchBox.Text);

        ArrangeHeader();
    }

    private void OnSearchFocusChanged(object? sender, RoutedEventArgs e) => ArrangeHeader();

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);

        _topLevel = TopLevel.GetTopLevel(this);

        // The permission is given in the settings of the phone, and the user comes back from there
        _activatable = global::Avalonia.Application.Current?.TryGetFeature<IActivatableLifetime>();
        if (_activatable != null)
            _activatable.Activated += OnApplicationActivated;
        UpdateFullScreenCalls();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        _topLevel = null;
        if (_activatable != null)
            _activatable.Activated -= OnApplicationActivated;
        _activatable = null;

        base.OnDetachedFromVisualTree(e);
    }

    private void OnApplicationActivated(object? sender, ActivatedEventArgs e) => UpdateFullScreenCalls();

    private void UpdateFullScreenCalls() =>
        CallsHeader.IsVisible = CallsCard.IsVisible = MobilePlatform.Current is { CanShowCallsFullScreen: false };

    private void OnFullScreenCallsClick(object? sender, RoutedEventArgs e) =>
        MobilePlatform.Current?.OpenFullScreenCallSettings();

    // A page has only its name in the header. The list of categories has the title and the search
    // beside it, and the search over the whole header while it is focused or typed in
    private void ArrangeHeader()
    {
        var isSearchShown = _page == null;
        var isSearchWide = isSearchShown && (SearchBox.IsFocused || !string.IsNullOrEmpty(SearchBox.Text));

        SearchBox.IsVisible = isSearchShown;
        SearchBox.Width = isSearchWide
            ? Math.Max(CompactSearchWidth, HeaderArea.Bounds.Width)
            : CompactSearchWidth;

        // The title ends where the search begins, and is not seen through it once that has widened
        TitleText.Margin = new Thickness(0, 0, isSearchShown ? CompactSearchWidth + 8 : 0, 0);
        TitleText.Opacity = isSearchWide ? 0 : 1;
    }

    private void OnSearchResultClick(object? sender, RoutedEventArgs e) => UiTask.Run(() => ShowSearchResultAsync(sender));

    private async Task ShowSearchResultAsync(object? sender)
    {
        if ((sender as Control)?.DataContext is not SettingSearchResultVM result)
            return;

        // A result the pages do not show goes to the accounts, as it always did
        var (_, page, titleKey) = _search.PageOf(result) ?? _pages.First(entry => entry.Page == AccountingPage);
        await ShowPageAsync(page, titleKey);

        // The setting is scrolled to and flashed once the page has slid in and is laid out
        Dispatcher.UIThread.Post(() => page.ScrollTo(result.Entry.Key), DispatcherPriority.Loaded);
    }

    /// <summary>Opens the page of a tab; nothing for a tab the phone has no page for.</summary>
    public void ShowTab(SettingTabType type)
    {
        if (_pages.FirstOrDefault(entry => entry.Tab?.Type == type) is { } entry)
            _ = ShowPageAsync(entry.Page, entry.TitleKey);
    }

    // A page slides in over the list of categories and back out of it
    private async Task ShowPageAsync(Control? page, string titleKey)
    {
        if (page == AboutPage && _about != null)
            _ = _about.ReleaseHistory.EnsureLoadedAsync();
        var from = _shown;
        var to = page ?? Categories;

        _page = page;
        _shown = to;
        _title.Disposable = TitleText.Bind(TextBlock.TextProperty, Strings.Observe(titleKey));

        ArrangeHeader();

        // A transition that is still running gives way to this one
        _transition?.Cancel();
        _transition = null;

        if (from == null || ReferenceEquals(from, to))
        {
            ShowOnlyCurrent();
            return;
        }

        var transition = _transition = new CancellationTokenSource();
        try
        {
            await new ScreenSlide().Start(from, to, page != null, transition.Token);
        }
        catch (OperationCanceledException) { /* Cancelled on purpose: nothing is left to do */ }
        finally
        {
            // Unless a newer transition has taken over, which leaves the screens in order itself
            if (ReferenceEquals(_transition, transition))
            {
                _transition = null;
                ShowOnlyCurrent();
            }

            transition.Dispose();
        }
    }

    private void ShowOnlyCurrent()
    {
        Categories.IsVisible = ReferenceEquals(Categories, _shown);
        foreach (var entry in _pages)
            entry.Page.IsVisible = ReferenceEquals(entry.Page, _shown);
    }

    private void OnBackClick(object? sender, RoutedEventArgs e)
    {
        if (!TryGoBack())
            CloseRequested?.Invoke();
    }

    private void OnAppearanceClick(object? sender, RoutedEventArgs e) =>
        _ = ShowPageAsync(AppearancePage, "settings.appearance.name");

    private void OnBehaviorClick(object? sender, RoutedEventArgs e) =>
        _ = ShowPageAsync(BehaviorPage, "settings.behavior.name");

    private void OnVideoClick(object? sender, RoutedEventArgs e) =>
        _ = ShowPageAsync(VideoPage, "settings.video.name");

    private void OnAudioClick(object? sender, RoutedEventArgs e) =>
        _ = ShowPageAsync(AudioPage, "settings.audio.name");

    // What is kept changes while the application runs, so the page shows it as it is now
    private void OnStorageClick(object? sender, RoutedEventArgs e)
    {
        _storage?.LoadCommand.Execute().Subscribe();
        _ = ShowPageAsync(StoragePage, "settings.storage.name");
    }

    private void OnDebugClick(object? sender, RoutedEventArgs e)
    {
        // The size of the files changes all the time
        _debug?.LoadCommand.Execute().Subscribe();
        _ = ShowPageAsync(DebugPage, "settings.debug.name");
    }

    // Through the documents of the system: the folder of the journal is the application's own
    private async Task<Stream?> PickArchiveTarget(string fileName)
    {
        var storage = _topLevel?.StorageProvider ?? TopLevel.GetTopLevel(this)?.StorageProvider;
        if (storage == null)
            return null;

        var file = await storage.SaveFilePickerAsync(new FilePickerSaveOptions { SuggestedFileName = fileName });
        return file == null ? null : await file.OpenWriteAsync();
    }

    // The menu is shown away from the page, so it finds the page in code rather than by its name
    private void OnDeleteIdentityClick(object? sender, RoutedEventArgs e)
    {
        if (sender is StyledElement { DataContext: global::Client.Core.Settings.SavedUserModel identity }
            && AccountingPage.DataContext is AccountingControlVM accounting)
            accounting.DeleteIdentityCommand.Execute(identity).Subscribe();
    }

    private void OnExperimentalClick(object? sender, RoutedEventArgs e) =>
        _ = ShowPageAsync(ExperimentalPage, "settings.experimental.name");

    private void OnAccountingClick(object? sender, RoutedEventArgs e) =>
        _ = ShowPageAsync(AccountingPage, "settings.accounting.name");

    private void OnReleaseClick(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: Uri url })
            _ = _topLevel?.Launcher.LaunchUriAsync(url);
    }

    private void OnAboutClick(object? sender, RoutedEventArgs e) =>
        _ = ShowPageAsync(AboutPage, "settings.about.name");

    // The terms and the policy, each with its address in the button
    private void OnDocumentClick(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: Uri url })
            _ = _topLevel?.Launcher.LaunchUriAsync(url);
    }

    // Opened by the system, in the browser of the user
    private void OnRepositoryClick(object? sender, RoutedEventArgs e)
    {
        if (_about != null)
            _ = _topLevel?.Launcher.LaunchUriAsync(_about.RepositoryUrl);
    }

    private void OnResetClick(object? sender, RoutedEventArgs e) => UiTask.Run(ResetAllAsync);

    private async Task ResetAllAsync()
    {
        if (_showMessageBox == null || _appearance == null || _behavior == null || _accounting == null)
            return;

        var answer = await _showMessageBox(new MessageBoxVM(Icon.Warning, Buttons.YesNo,
            Strings.Get("settings.reset.question"), Strings.Get("common.warning")));
        if (answer != Result.Yes)
            return;

        await _accounting.ResetAllAsync();
        await _behavior.ResetAllAsync();
        if (_audio != null)
            await _audio.ResetAllAsync();
        if (_video != null)
            await _video.ResetAllAsync();
        if (_storage != null)
            await _storage.ResetAllAsync();
        if (_debug != null)
            await _debug.ResetAllAsync();
        if (_experimental != null)
            await _experimental.ResetAllAsync();
        await _appearance.ResetAllAsync();
    }
}
