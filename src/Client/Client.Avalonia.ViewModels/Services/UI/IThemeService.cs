using System;
using Client.Core.Settings;
using Client.Core.Settings.Themes;

namespace Client.Services;

/// <summary>
/// Draws the application in the theme, animations and size of the appearance settings.
/// </summary>
public interface IThemeService
{
    /// <summary>
    /// Whether the operating system is in its dark mode; dark when it does not tell.
    /// </summary>
    bool IsSystemDark { get; }

    /// <summary>
    /// The operating system switched between its dark and light mode. Raised on the UI thread.
    /// </summary>
    event Action? SystemThemeChanged;

    /// <summary>
    /// Shows the theme the settings choose, at once and in every open window. Nothing happens when it is
    /// already shown.
    /// </summary>
    /// <param name="isAnimated">
    /// Whether the windows blend into the new colors. Not for a color that is being dragged in a picker: it changes
    /// step by step anyway, and the blend would trail behind the pointer
    /// </param>
    void ApplyTheme(AppearanceSettings settings, bool isAnimated = false);

    /// <summary>
    /// The theme the settings choose for the current mode of the operating system.
    /// </summary>
    ThemeDefinition ResolveTheme(AppearanceSettings settings);

    /// <summary>
    /// Switch the animations of the interface on or off and set their speed, at once and in every open window
    /// </summary>
    void ApplyAnimations(AnimationSettings settings);

    /// <summary>
    /// Draw the interface at another size, at once and in every open window
    /// </summary>
    /// <param name="percent">Size in percent of the usual one</param>
    void ApplyInterfaceScale(int percent);
}
