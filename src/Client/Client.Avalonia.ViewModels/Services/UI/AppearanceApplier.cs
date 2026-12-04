using System;
using Avalonia.Threading;
using Client.Application.Settings;
using Client.Core.Settings;
using Client.Core.Settings.Themes;

namespace Client.Services;

/// <summary>
/// Applies the appearance settings whenever they change, whoever changed them: the settings pages only change the
/// settings, and what is shown follows from here. Also follows the mode of the operating system while the theme does.
/// </summary>
public sealed class AppearanceApplier
{
    private readonly IAppearanceService _appearance;
    private readonly IThemeService _themeService;
    private readonly ILanguageService _languageService;

    public AppearanceApplier(IAppearanceService appearance, IThemeService themeService, ILanguageService languageService)
    {
        _appearance = appearance;
        _themeService = themeService;
        _languageService = languageService;
    }

    /// <summary>
    /// Applies the settings as they are, at once and without blending, then follows their changes.
    /// </summary>
    public void Start(AppearanceSettings settings)
    {
        _languageService.Apply(settings.Language);
        _themeService.ApplyAnimations(settings.Animations);
        _themeService.ApplyTheme(settings);
        _themeService.ApplyInterfaceScale(settings.InterfaceScale);
        ExperimentalFeatures.Apply(settings.IsExperimentalEnabled, settings.UseCustomTitleBar);
        StreamAppearance.Apply(settings.HighlightOwnStream);
        StatusBarAppearance.Apply(settings.StatusNoticeStyle);

        _appearance.Changed += (old, updated) => Dispatcher.UIThread.Post(() => Apply(old, updated));
        _themeService.SystemThemeChanged += () =>
        {
            if (_appearance.Current.ThemeId == ThemeIds.System)
                _themeService.ApplyTheme(_appearance.Current, isAnimated: true);
        };
    }

    private void Apply(AppearanceSettings old, AppearanceSettings updated)
    {
        // A later change may already be in effect: what is shown follows the current settings
        var current = _appearance.Current;

        if (old.Language != updated.Language)
            _languageService.Apply(current.Language);

        if (old.Animations != updated.Animations)
            _themeService.ApplyAnimations(current.Animations);

        // Another theme blends in; a color of the same theme changes at once, as it is dragged in a picker
        var oldTheme = _themeService.ResolveTheme(old);
        var newTheme = _themeService.ResolveTheme(updated);
        if (!ReferenceEquals(oldTheme, newTheme) || old.ThemeId != updated.ThemeId)
            _themeService.ApplyTheme(current, isAnimated: oldTheme.Id != newTheme.Id);

        if (old.InterfaceScale != updated.InterfaceScale)
            _themeService.ApplyInterfaceScale(current.InterfaceScale);

        if (old.IsExperimentalEnabled != updated.IsExperimentalEnabled || old.UseCustomTitleBar != updated.UseCustomTitleBar)
            ExperimentalFeatures.Apply(current.IsExperimentalEnabled, current.UseCustomTitleBar);

        if (old.HighlightOwnStream != updated.HighlightOwnStream)
            StreamAppearance.Apply(current.HighlightOwnStream);

        if (old.StatusNoticeStyle != updated.StatusNoticeStyle)
            StatusBarAppearance.Apply(current.StatusNoticeStyle);
    }
}
