using Client.Core.Chat;
using Client.Core.Settings.Themes;

namespace Client.Core.Settings;

/// <summary>
/// Everything about how the interface looks, read and saved as one. A setting added here needs no change of the
/// storage: it is saved with the rest, and a stored snapshot without it gets the default written here.
/// </summary>
public sealed record AppearanceSettings
{
    /// <summary>
    /// Code of the interface language, or null to follow the operating system.
    /// </summary>
    public string? Language { get; init; }

    /// <summary>
    /// A built-in theme, a theme of the user from <see cref="CustomThemes"/>, or <see cref="ThemeIds.System"/>.
    /// </summary>
    public string ThemeId { get; init; } = ThemeIds.Dark;

    /// <summary>
    /// The themes followed while <see cref="ThemeId"/> is <see cref="ThemeIds.System"/>: one for the dark mode of the
    /// operating system, one for its light mode.
    /// </summary>
    public string SystemDarkThemeId { get; init; } = ThemeIds.Dark;

    public string SystemLightThemeId { get; init; } = ThemeIds.Light;

    /// <summary>
    /// Themes the user made or imported, in the order they are shown.
    /// </summary>
    public IReadOnlyList<ThemeDefinition> CustomThemes { get; init; } = [];

    public AnimationSettings Animations { get; init; } = new();

    /// <summary>
    /// Size of the interface in percent, one of <see cref="InterfaceScale.Choices"/>.
    /// </summary>
    public int InterfaceScale { get; init; } = Themes.InterfaceScale.Default;

    /// <summary>
    /// Whether the main window draws its own title bar instead of the one of the system.
    /// </summary>
    public bool UseCustomTitleBar { get; init; }

    /// <summary>
    /// Whether the experimental features are enabled as a whole.
    /// </summary>
    public bool IsExperimentalEnabled { get; init; }

    public ChatMessageLayout ChatMessageLayout { get; init; } = ChatMessageLayout.List;

    /// <summary>
    /// Whether the viewers of a chat who are online are listed apart from the rest.
    /// </summary>
    public bool GroupOnlineChatUsers { get; init; }

    /// <summary>
    /// Whether the tile of our own stream has a frame in the accent color of the theme. The windows a stream is
    /// popped out to have none.
    /// </summary>
    public bool HighlightOwnStream { get; init; } = true;

    /// <summary>
    /// How the special notices at the left of the status bar are shown: the dev build and the modes of the launch,
    /// a stream in a window of its own.
    /// </summary>
    public StatusNoticeStyle StatusNoticeStyle { get; init; } = StatusNoticeStyle.IconAndLabel;

    /// <summary>
    /// A theme by its id: a built-in one or one of the user; null for an id that is neither, such as a deleted
    /// theme or <see cref="ThemeIds.System"/>.
    /// </summary>
    public ThemeDefinition? FindTheme(string id) =>
        ThemePresets.Find(id) ?? CustomThemes.FirstOrDefault(theme => theme.Id == id);

    /// <summary>
    /// The theme to show when the operating system is in the given mode; a theme that is gone gives the built-in
    /// one of that mode.
    /// </summary>
    public ThemeDefinition ResolveTheme(bool isSystemDark)
    {
        if (ThemeId != ThemeIds.System)
            return FindTheme(ThemeId) ?? ThemePresets.Dark;

        return ResolveSystemTheme(isSystemDark);
    }

    /// <summary>
    /// The theme followed in the given mode of the operating system, whatever theme is chosen now.
    /// </summary>
    public ThemeDefinition ResolveSystemTheme(bool isSystemDark) => isSystemDark
        ? FindTheme(SystemDarkThemeId) ?? ThemePresets.Dark
        : FindTheme(SystemLightThemeId) ?? ThemePresets.Light;

    /// <summary>
    /// The settings with a theme of the user replaced by <paramref name="theme"/>, or added when it is new.
    /// </summary>
    public AppearanceSettings WithCustomTheme(ThemeDefinition theme)
    {
        var themes = CustomThemes.ToList();
        var index = themes.FindIndex(existing => existing.Id == theme.Id);
        if (index >= 0)
            themes[index] = theme;
        else
            themes.Add(theme);
        return this with { CustomThemes = themes };
    }

    /// <summary>
    /// The settings without a theme of the user; whatever chose it falls back to the built-in theme of its
    /// brightness.
    /// </summary>
    public AppearanceSettings WithoutCustomTheme(string id)
    {
        if (FindTheme(id) is not { IsBuiltIn: false } removed)
            return this;

        var fallback = ThemePresets.For(removed.Brightness).Id;
        return this with
        {
            CustomThemes = CustomThemes.Where(theme => theme.Id != id).ToList(),
            ThemeId = ThemeId == id ? fallback : ThemeId,
            SystemDarkThemeId = SystemDarkThemeId == id ? ThemeIds.Dark : SystemDarkThemeId,
            SystemLightThemeId = SystemLightThemeId == id ? ThemeIds.Light : SystemLightThemeId
        };
    }

    /// <summary>
    /// The settings with every value the stored snapshot could have out of range brought back into it: a stored
    /// snapshot may come from another build.
    /// </summary>
    public AppearanceSettings Normalize()
    {
        var themes = CustomThemes
            .Where(theme => !string.IsNullOrEmpty(theme.Id) && !ThemeIds.IsBuiltIn(theme.Id) && theme.Id != ThemeIds.System)
            .DistinctBy(theme => theme.Id)
            .Select(theme => Enum.IsDefined(theme.Brightness) ? theme : theme with { Brightness = ThemeBrightness.Dark })
            .ToList();
        var normalized = this with
        {
            CustomThemes = themes,
            InterfaceScale = Themes.InterfaceScale.Normalize(InterfaceScale),
            ChatMessageLayout = Enum.IsDefined(ChatMessageLayout) ? ChatMessageLayout : ChatMessageLayout.List,
            StatusNoticeStyle = Enum.IsDefined(StatusNoticeStyle) ? StatusNoticeStyle : StatusNoticeStyle.IconAndLabel,
            Animations = Enum.IsDefined(Animations.Speed) ? Animations : Animations with { Speed = AnimationSpeed.Normal }
        };

        return normalized with
        {
            ThemeId = ThemeId == ThemeIds.System || normalized.FindTheme(ThemeId) != null ? ThemeId : ThemeIds.Dark,
            SystemDarkThemeId = normalized.FindTheme(SystemDarkThemeId) != null ? SystemDarkThemeId : ThemeIds.Dark,
            SystemLightThemeId = normalized.FindTheme(SystemLightThemeId) != null ? SystemLightThemeId : ThemeIds.Light
        };
    }
}

/// <summary>How a special notice of the status bar is shown.</summary>
public enum StatusNoticeStyle
{
    IconAndLabel,
    IconOnly
}
