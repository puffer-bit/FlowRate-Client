using Client.Core.Settings.Themes;

namespace Client.Application.Settings;

/// <summary>
/// Changes of the themes of the user that more than one place makes.
/// </summary>
public static class AppearanceThemes
{
    /// <summary>
    /// Adds a theme someone shared and shows it.
    /// </summary>
    public static Task InstallAsync(this IAppearanceService appearance, ThemeDefinition theme) =>
        appearance.UpdateAsync(settings => settings.WithCustomTheme(theme) with { ThemeId = theme.Id });
}
