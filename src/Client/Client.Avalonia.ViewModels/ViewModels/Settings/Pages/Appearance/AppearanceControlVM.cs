using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Reactive.Linq;
using System.Threading.Tasks;
using Avalonia.Threading;
using Client.Application.Links;
using Client.Application.Settings;
using Client.Application.Settings.Search;
using Client.Avalonia.Localization;
using Client.Core.Chat;
using Client.Core.Settings;
using Client.Core.Settings.Themes;
using Client.Services;
using ReactiveUI;

using RxVoid = ReactiveUI.Primitives.RxVoid;

namespace Client.ViewModels.Settings.Pages;

/// <summary>
/// The appearance page. It only changes the settings: what is shown follows from their change event, applied by
/// <see cref="AppearanceApplier"/>, and the page shows back whatever the settings now are, whoever changed them.
/// </summary>
public sealed class AppearanceControlVM : ReactiveObject, ISettingVM, IDisposable
{
    public string Name => SettingText.TabName("appearance");
    public SettingTabType Type => SettingTabType.AppAppearance;
    public IReadOnlyList<SettingAnchor> Anchors => new SettingAnchor[]
    {
        new("appearance.language", "settings.appearance.section.language"),
        new("appearance.theme", "settings.appearance.section.theme"),
        new("appearance.themeEditor", "settings.appearance.section.themeEditor"),
        new("appearance.preview", "settings.appearance.section.preview"),
        new("appearance.scale", "settings.appearance.section.scale"),
        new("appearance.animations", "settings.appearance.section.animations"),
        new("appearance.streams", "settings.appearance.section.streams"),
        new("appearance.statusBar", "settings.appearance.section.statusBar"),
        new("appearance.window", "settings.appearance.section.window")
    }.Where(anchor => SupportsCustomTitleBar || anchor.SectionKey != "appearance.window")
        .Where(anchor => SupportsStreamTiles || anchor.SectionKey != "appearance.streams")
        .Where(anchor => SupportsStatusBar || anchor.SectionKey != "appearance.statusBar").ToArray();

    public bool SupportsCustomTitleBar => Client.Core.ApplicationRuntime.SupportsCustomTitleBar;

    // The tiles of the streams are drawn by the desktop views only
    public bool SupportsStreamTiles => !OperatingSystem.IsAndroid() && !OperatingSystem.IsIOS();

    // The status bar is drawn by the desktop views only
    public bool SupportsStatusBar => !OperatingSystem.IsAndroid() && !OperatingSystem.IsIOS();

    public bool IsEnabled => true;

    public IReadOnlyList<SettingSearchEntry> SearchEntries => SettingText.Entries("appearance",
        ("language", ["language"]),
        ("theme", ["theme", "systemDarkTheme", "systemLightTheme", "shareTheme", "importTheme"]),
        ("themeEditor", ["themeName", "themeBrightness", "advancedColors", "resetColors"]),
        ("scale", ["scale"]),
        ("window", ["customTitleBar"]),
        ("animations", ["animations", "animationSpeed"]),
        ("streams", ["highlightOwnStream"]),
        ("statusBar", ["statusNotices"]))
        .Where(entry => SupportsCustomTitleBar || entry.Key != "appearance.customTitleBar")
        .Where(entry => SupportsStreamTiles || entry.Key != "appearance.highlightOwnStream")
        .Where(entry => SupportsStatusBar || entry.Key != "appearance.statusNotices").ToArray();

    /// <summary>
    /// The operating system first, then every language the application has a translation for.
    /// </summary>
    public IReadOnlyList<LanguageOption> Languages { get; } =
    [
        new(null, Strings.Observe("settings.appearance.language.system")),
        ..Strings.Languages.Select(language => new LanguageOption(language.Code, Observable.Return(language.Name),
            language.IsMachineTranslated))
    ];

    public LanguageOption SelectedLanguage
    {
        get;
        set => this.RaiseAndSetIfChanged(ref field, value);
    }

    /// <summary>
    /// The cards of the picker: the built-in themes, following the system, then the themes of the user.
    /// </summary>
    public ObservableCollection<ThemeCardVM> Themes { get; } = [];

    public ThemeCardVM? SelectedTheme
    {
        get;
        set => this.RaiseAndSetIfChanged(ref field, value);
    }

    public bool IsSystemTheme
    {
        get;
        private set => this.RaiseAndSetIfChanged(ref field, value);
    }

    /// <summary>
    /// The themes the system modes can follow: the dark ones for the dark mode, the light ones for the light mode.
    /// </summary>
    public IReadOnlyList<ThemeOption> SystemDarkThemes
    {
        get;
        private set => this.RaiseAndSetIfChanged(ref field, value);
    } = [];

    public IReadOnlyList<ThemeOption> SystemLightThemes
    {
        get;
        private set => this.RaiseAndSetIfChanged(ref field, value);
    } = [];

    public ThemeOption? SelectedSystemDarkTheme
    {
        get;
        set => this.RaiseAndSetIfChanged(ref field, value);
    }

    public ThemeOption? SelectedSystemLightTheme
    {
        get;
        set => this.RaiseAndSetIfChanged(ref field, value);
    }

    /// <summary>
    /// The editor of the themes of the user, made with the first one shown and then kept: another theme of the user
    /// is shown in the same rows, so they are not built again. Null until a theme of the user is shown.
    /// </summary>
    public ThemeEditorVM? Editor
    {
        get;
        private set => this.RaiseAndSetIfChanged(ref field, value);
    }

    /// <summary>
    /// Whether the theme shown now is one of the user and is in <see cref="Editor"/>; a built-in theme is copied to
    /// be changed.
    /// </summary>
    public bool HasEditor
    {
        get;
        private set => this.RaiseAndSetIfChanged(ref field, value);
    }

    // The theme in the editor, while it is one shown; null for a built-in theme
    private ThemeDefinition? EditedTheme => HasEditor ? Editor?.Theme : null;

    /// <summary>
    /// The name of the theme shown now, for the texts around the editor.
    /// </summary>
    public IObservable<string> ShownThemeName
    {
        get;
        private set => this.RaiseAndSetIfChanged(ref field, value);
    } = Observable.Return("");

    /// <summary>
    /// What went wrong with the last import; null when nothing did.
    /// </summary>
    public string? ImportError
    {
        get;
        private set
        {
            this.RaiseAndSetIfChanged(ref field, value);
            this.RaisePropertyChanged(nameof(HasImportError));
        }
    }

    public bool HasImportError => ImportError != null;

    public bool UseCustomTitleBar
    {
        get;
        set => this.RaiseAndSetIfChanged(ref field, value);
    }

    public bool HighlightOwnStream
    {
        get;
        set => this.RaiseAndSetIfChanged(ref field, value);
    } = true;

    // Index into the choices of the view, in the order of StatusNoticeStyle
    public int StatusNoticeStyleIndex
    {
        get;
        set => this.RaiseAndSetIfChanged(ref field, value);
    } = (int)StatusNoticeStyle.IconAndLabel;

    public bool IsAnimationEnabled
    {
        get;
        set => this.RaiseAndSetIfChanged(ref field, value);
    } = true;

    // Index into the speed choices of the view, in the order of AnimationSpeed
    public int AnimationSpeedIndex
    {
        get;
        set => this.RaiseAndSetIfChanged(ref field, value);
    } = (int)AnimationSpeed.Normal;

    public IReadOnlyList<int> InterfaceScales => InterfaceScale.Choices;

    public int SelectedInterfaceScale
    {
        get;
        set => this.RaiseAndSetIfChanged(ref field, value);
    } = InterfaceScale.Default;

    /// <summary>
    /// Whether the chat preview is drawn in bubbles, as the chats are: the layout is chosen on the experimental page
    /// and counts only while experimental features are on.
    /// </summary>
    public bool IsBubblePreview
    {
        get;
        private set => this.RaiseAndSetIfChanged(ref field, value);
    }

    public ReactiveCommand<RxVoid, RxVoid> LoadCommand { get; }

    /// <summary>A copy of the theme shown now, to be changed: the way to change a built-in theme.</summary>
    public ReactiveCommand<RxVoid, RxVoid> CreateThemeCommand { get; }

    /// <summary>Deletes a theme of the user, after asking; picked in the menu of its card.</summary>
    public ReactiveCommand<ThemeCardVM, RxVoid> DeleteThemeCommand { get; }

    /// <summary>Copies a <c>flowrate://theme</c> link of the theme shown now, to send in a chat.</summary>
    public ReactiveCommand<RxVoid, RxVoid> CopyThemeLinkCommand { get; }

    public ReactiveCommand<RxVoid, RxVoid> SaveThemeFileCommand { get; }

    /// <summary>Installs the theme of a link or theme file copied to the clipboard.</summary>
    public ReactiveCommand<RxVoid, RxVoid> PasteThemeCommand { get; }

    public ReactiveCommand<RxVoid, RxVoid> OpenThemeFileCommand { get; }

    /// <summary>Puts a text into the clipboard.</summary>
    public Interaction<string, RxVoid> CopyText { get; } = new();

    /// <summary>The text of the clipboard; null when it holds none.</summary>
    public Interaction<RxVoid, string?> PasteText { get; } = new();

    /// <summary>Where to save a theme file, suggested by its name; null when the user cancels.</summary>
    public Interaction<string, Stream?> PickThemeSaveTarget { get; } = new();

    /// <summary>A theme file to read; null when the user cancels.</summary>
    public Interaction<RxVoid, Stream?> PickThemeFile { get; } = new();

    /// <summary>Asks whether to delete the theme of this name.</summary>
    public Interaction<string, bool> ConfirmDeleteTheme { get; } = new();

    private readonly IAppearanceService _appearanceService;
    private readonly IThemeService _themeService;

    private bool _isLoaded;
    // What the lists of themes for the modes of the system were made from
    private string? _themeOptionsKey;
    // Set while the page shows the settings, which is not a choice of the user
    private bool _isShowing;

    public AppearanceControlVM(IAppearanceService appearanceService, IThemeService themeService)
    {
        _appearanceService = appearanceService;
        _themeService = themeService;

        LoadCommand = ReactiveCommand.CreateFromTask(LoadAsync);

        var hasEditor = this.WatchProperty(nameof(HasEditor), vm => vm.HasEditor);
        CreateThemeCommand = ReactiveCommand.CreateFromTask(CreateThemeAsync);
        DeleteThemeCommand = ReactiveCommand.CreateFromTask<ThemeCardVM>(DeleteThemeAsync);
        CopyThemeLinkCommand = ReactiveCommand.CreateFromTask(CopyThemeLinkAsync, hasEditor);
        SaveThemeFileCommand = ReactiveCommand.CreateFromTask(SaveThemeFileAsync, hasEditor);
        PasteThemeCommand = ReactiveCommand.CreateFromTask(PasteThemeAsync);
        OpenThemeFileCommand = ReactiveCommand.CreateFromTask(OpenThemeFileAsync);

        SelectedLanguage = Languages[0];
        ObserveChoices();
        _appearanceService.Changed += OnSettingsChanged;
        _themeService.SystemThemeChanged += OnSystemThemeChanged;
        ExperimentalFeatures.Changed += OnExperimentalChanged;
    }

    // The services and the static features outlive the settings window
    public void Dispose()
    {
        _appearanceService.Changed -= OnSettingsChanged;
        _themeService.SystemThemeChanged -= OnSystemThemeChanged;
        ExperimentalFeatures.Changed -= OnExperimentalChanged;
    }

    private void OnSettingsChanged(AppearanceSettings old, AppearanceSettings updated) =>
        Dispatcher.UIThread.Post(() =>
        {
            if (_isLoaded)
                Show(_appearanceService.Current);
        });

    private void OnSystemThemeChanged()
    {
        if (_isLoaded)
            Show(_appearanceService.Current);
    }

    private void OnExperimentalChanged() => Dispatcher.UIThread.Post(() =>
    {
        if (_isLoaded)
            ShowMessageLayout(_appearanceService.Current);
    });

    private Task UpdateAsync(Func<AppearanceSettings, AppearanceSettings> change) =>
        _appearanceService.UpdateAsync(change);

    private void ObserveChoices()
    {
        IObservable<T> Chosen<T>(string property, Func<AppearanceControlVM, T> read) =>
            this.WatchProperty(property, read).Where(_ => _isLoaded && !_isShowing);

        void Save<T>(IObservable<T> chosen, Func<AppearanceSettings, T, AppearanceSettings> change) =>
            chosen.Select(value => Observable.FromAsync(() => UpdateAsync(settings => change(settings, value))))
                .Concat()
                .Subscribe();

        Save(Chosen(nameof(SelectedTheme), vm => vm.SelectedTheme).Where(card => card != null),
            (settings, card) => settings with { ThemeId = card!.Id });
        Save(Chosen(nameof(SelectedSystemDarkTheme), vm => vm.SelectedSystemDarkTheme).Where(option => option != null),
            (settings, option) => settings with { SystemDarkThemeId = option!.Id });
        Save(Chosen(nameof(SelectedSystemLightTheme), vm => vm.SelectedSystemLightTheme).Where(option => option != null),
            (settings, option) => settings with { SystemLightThemeId = option!.Id });
        // A combo box reports no selection while its items are rebuilt
        Save(Chosen(nameof(SelectedLanguage), vm => vm.SelectedLanguage).Where(language => language != null),
            (settings, language) => settings with { Language = language.Code });
        Save(Chosen(nameof(UseCustomTitleBar), vm => vm.UseCustomTitleBar).Where(_ => SupportsCustomTitleBar),
            (settings, value) => settings with { UseCustomTitleBar = value });
        Save(Chosen(nameof(HighlightOwnStream), vm => vm.HighlightOwnStream),
            (settings, value) => settings with { HighlightOwnStream = value });
        Save(Chosen(nameof(StatusNoticeStyleIndex), vm => vm.StatusNoticeStyleIndex)
                .Where(index => Enum.IsDefined((StatusNoticeStyle)index)),
            (settings, index) => settings with { StatusNoticeStyle = (StatusNoticeStyle)index });
        Save(Chosen(nameof(IsAnimationEnabled), vm => vm.IsAnimationEnabled),
            (settings, value) => settings with { Animations = settings.Animations with { IsEnabled = value } });
        Save(Chosen(nameof(AnimationSpeedIndex), vm => vm.AnimationSpeedIndex)
                .Where(index => Enum.IsDefined((AnimationSpeed)index)),
            (settings, index) => settings with { Animations = settings.Animations with { Speed = (AnimationSpeed)index } });
        Save(Chosen(nameof(SelectedInterfaceScale), vm => vm.SelectedInterfaceScale)
                .Where(percent => InterfaceScales.Contains(percent)),
            (settings, percent) => settings with { InterfaceScale = percent });
    }

    private async Task LoadAsync()
    {
        Show(await _appearanceService.GetAsync());
        _isLoaded = true;
    }

    /// <summary>
    /// Shows the settings as they are.
    /// </summary>
    private void Show(AppearanceSettings settings)
    {
        _isShowing = true;
        try
        {
            // A saved language the application has no translation for any more follows the system
            SelectedLanguage = Languages.FirstOrDefault(option => option.Code == settings.Language) ?? Languages[0];
            UseCustomTitleBar = settings.UseCustomTitleBar;
            HighlightOwnStream = settings.HighlightOwnStream;
            StatusNoticeStyleIndex = (int)settings.StatusNoticeStyle;
            IsAnimationEnabled = settings.Animations.IsEnabled;
            AnimationSpeedIndex = (int)settings.Animations.Speed;
            SelectedInterfaceScale = settings.InterfaceScale;
            ShowThemes(settings);
            ShowMessageLayout(settings);
        }
        finally
        {
            _isShowing = false;
        }
    }

    private void ShowThemes(AppearanceSettings settings)
    {
        // The cards keep their place and view models: only what changed is drawn again
        var ids = new List<string> { ThemeIds.Dark, ThemeIds.Light, ThemeIds.System };
        ids.AddRange(settings.CustomThemes.Select(theme => theme.Id));

        for (var i = Themes.Count - 1; i >= 0; i--)
        {
            if (!ids.Contains(Themes[i].Id))
                Themes.RemoveAt(i);
        }

        for (var i = 0; i < ids.Count; i++)
        {
            var card = Themes.FirstOrDefault(existing => existing.Id == ids[i]);
            if (card == null)
                Themes.Insert(i, card = new ThemeCardVM(ids[i]));
            else if (Themes.IndexOf(card) != i)
                Themes.Move(Themes.IndexOf(card), i);

            if (card.IsSystem)
                card.Show(settings.ResolveSystemTheme(isSystemDark: true), settings.ResolveSystemTheme(isSystemDark: false));
            else
                card.Show(settings.FindTheme(card.Id)!);
        }

        SelectedTheme = Themes.FirstOrDefault(card => card.Id == settings.ThemeId);
        IsSystemTheme = settings.ThemeId == ThemeIds.System;

        // The lists of the combo boxes are made again only when a theme comes, goes, is renamed or changes its
        // brightness: a new list makes the combo box build its items again, and colors change at every drag step
        var all = ThemePresets.All.Concat(settings.CustomThemes).ToArray();
        var optionsKey = string.Join("\n", all.Select(theme => $"{theme.Id}\t{theme.Brightness}\t{theme.Name}"));
        if (optionsKey != _themeOptionsKey)
        {
            _themeOptionsKey = optionsKey;
            ThemeOption Option(ThemeDefinition theme) => new(theme.Id, ThemeCardVM.NameOf(theme));
            SystemDarkThemes = all.Where(theme => theme.Brightness == ThemeBrightness.Dark).Select(Option).ToArray();
            SystemLightThemes = all.Where(theme => theme.Brightness == ThemeBrightness.Light).Select(Option).ToArray();
        }
        SelectedSystemDarkTheme = SystemDarkThemes.FirstOrDefault(option => option.Id == settings.SystemDarkThemeId);
        SelectedSystemLightTheme = SystemLightThemes.FirstOrDefault(option => option.Id == settings.SystemLightThemeId);

        // The editor is of the theme in view: while following the system, the one of its current mode
        var shown = _themeService.ResolveTheme(settings);
        ShownThemeName = ThemeCardVM.NameOf(shown);
        if (shown.IsBuiltIn)
        {
            HasEditor = false;
            return;
        }

        if (Editor == null)
            Editor = new ThemeEditorVM(shown, OnThemeEdited);
        else
            Editor.Show(shown);
        HasEditor = true;
    }

    private void ShowMessageLayout(AppearanceSettings settings) =>
        IsBubblePreview = settings.ChatMessageLayout == ChatMessageLayout.Bubbles && ExperimentalFeatures.IsEnabled;

    // A picker reports every step of a drag: each is shown at once, the storage keeps up as it can
    private void OnThemeEdited(ThemeDefinition theme)
    {
        if (_isLoaded && !_isShowing)
            _ = UpdateAsync(settings => settings.WithCustomTheme(theme));
    }

    private Task CreateThemeAsync()
    {
        var shown = _themeService.ResolveTheme(_appearanceService.Current);
        var name = Strings.Format("settings.appearance.theme.copyName", ("name", ShownName(shown)));
        var copy = shown.CopyAs(name.Length > ThemeSharing.MaxNameLength ? name[..ThemeSharing.MaxNameLength] : name);
        return UpdateAsync(settings => settings.WithCustomTheme(copy) with { ThemeId = copy.Id });
    }

    private async Task DeleteThemeAsync(ThemeCardVM card)
    {
        if (!card.IsCustom || _appearanceService.Current.FindTheme(card.Id) is not { } theme ||
            !await TryHandle(ConfirmDeleteTheme, ShownName(theme), false))
            return;

        await UpdateAsync(settings => settings.WithoutCustomTheme(theme.Id));
    }

    private async Task CopyThemeLinkAsync()
    {
        if (EditedTheme is { } theme)
            await TryHandle(CopyText, FlowRateLinks.Theme(theme), RxVoid.Default);
    }

    private async Task SaveThemeFileAsync()
    {
        if (EditedTheme is not { } theme)
            return;

        var fileName = string.Concat(ShownName(theme).Split(Path.GetInvalidFileNameChars())).Trim();
        await using var target = await TryHandle(PickThemeSaveTarget,
            (fileName.Length > 0 ? fileName : "theme") + ThemeSharing.FileExtension, null);
        if (target == null)
            return;

        await using var writer = new StreamWriter(target);
        await writer.WriteAsync(ThemeSharing.ToFile(theme));
    }

    private async Task PasteThemeAsync()
    {
        var text = (await TryHandle(PasteText, RxVoid.Default, null))?.Trim();
        var theme = FlowRateLinks.Parse(text) is ThemeLink link
            ? link.Theme
            : text == null ? null : ThemeSharing.FromFile(text) ?? ThemeSharing.Decode(text);
        await InstallAsync(theme);
    }

    private async Task OpenThemeFileAsync()
    {
        await using var source = await TryHandle(PickThemeFile, RxVoid.Default, null);
        if (source == null)
            return;

        using var reader = new StreamReader(source);
        var text = await reader.ReadToEndAsync();
        await InstallAsync(ThemeSharing.FromFile(text));
    }

    private async Task InstallAsync(ThemeDefinition? theme)
    {
        if (theme == null)
        {
            ImportError = Strings.Get("settings.appearance.importTheme.invalid");
            return;
        }

        ImportError = null;
        await _appearanceService.InstallAsync(theme);
    }

    private static string ShownName(ThemeDefinition theme) => theme.Id switch
    {
        ThemeIds.Dark => Strings.Get("settings.appearance.theme.dark"),
        ThemeIds.Light => Strings.Get("settings.appearance.theme.light"),
        _ when theme.Name.Length > 0 => theme.Name,
        _ => Strings.Get("settings.appearance.theme.unnamed")
    };

    // The views of some platforms do not take every interaction yet: the action is then just not done
    private static async Task<TOutput> TryHandle<TInput, TOutput>(Interaction<TInput, TOutput> interaction, TInput input,
        TOutput fallback)
    {
        try
        {
            return await interaction.Handle(input);
        }
        catch (UnhandledInteractionException<TInput, TOutput>)
        {
            return fallback;
        }
    }

    public Task ResetAllAsync() => UpdateAsync(settings => new AppearanceSettings
    {
        // The themes of the user are kept: resetting the page brings back the defaults, not deletes work
        CustomThemes = settings.CustomThemes,
        // Kept with the appearance, but set on other pages
        IsExperimentalEnabled = settings.IsExperimentalEnabled,
        ChatMessageLayout = settings.ChatMessageLayout,
        GroupOnlineChatUsers = settings.GroupOnlineChatUsers
    });
}
