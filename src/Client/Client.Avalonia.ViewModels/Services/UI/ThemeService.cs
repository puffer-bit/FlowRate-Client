using System;
using Avalonia.Platform;
using Avalonia.Styling;
using Avalonia.Threading;
using Client.Avalonia.Styles.Animation;
using Client.Avalonia.Styles.Scaling;
using Client.Avalonia.Styles.Theming;
using Client.Core.Settings;
using Client.Core.Settings.Themes;

namespace Client.Services;

/// <summary>
/// Shows a theme by replacing the <see cref="ThemeResources"/> of the application with ones built from it, and sets
/// the variant of the toolkit controls to its brightness.
/// </summary>
public sealed class ThemeService : IThemeService
{
    private IPlatformSettings? _platformSettings;

    public event Action? SystemThemeChanged;

    public bool IsSystemDark =>
        global::Avalonia.Application.Current?.PlatformSettings?.GetColorValues().ThemeVariant
            != PlatformThemeVariant.Light;

    public ThemeDefinition ResolveTheme(AppearanceSettings settings) => settings.ResolveTheme(IsSystemDark);

    public void ApplyTheme(AppearanceSettings settings, bool isAnimated = false)
    {
        if (!Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(() => ApplyTheme(settings, isAnimated));
            return;
        }

        if (global::Avalonia.Application.Current is not { } app)
            return;

        FollowSystemTheme(app);

        var theme = ResolveTheme(settings);
        // While following the system the toolkit follows it too; a chosen theme fixes it to its brightness
        var variant = settings.ThemeId == ThemeIds.System
            ? ThemeVariant.Default
            : theme.Brightness == ThemeBrightness.Light ? ThemeVariant.Light : ThemeVariant.Dark;

        var merged = app.Resources.MergedDictionaries;
        var index = -1;
        for (var i = 0; i < merged.Count; i++)
        {
            if (merged[i] is ThemeResources)
            {
                index = i;
                break;
            }
        }

        var current = index >= 0 ? (ThemeResources)merged[index] : null;
        var isSameTheme = current != null && ReferenceEquals(current.Theme, theme);
        if (isSameTheme && app.RequestedThemeVariant == variant)
            return;

        void Swap()
        {
            app.RequestedThemeVariant = variant;
            if (isSameTheme)
                return;

            // Built before it is attached and swapped in one step: every change of the application resources
            // makes all windows look their brushes up again
            var resources = new ThemeResources(theme);
            if (index >= 0)
                merged[index] = resources;
            else
                merged.Add(resources);
        }

        if (isAnimated)
            WindowCrossFade.Run(Swap);
        else
            Swap();
    }

    private void FollowSystemTheme(global::Avalonia.Application app)
    {
        if (_platformSettings != null || app.PlatformSettings is not { } platformSettings)
            return;

        _platformSettings = platformSettings;
        var lastIsDark = IsSystemDark;
        platformSettings.ColorValuesChanged += (_, _) => Dispatcher.UIThread.Post(() =>
        {
            // Accent and contrast changes of the system are reported the same way and change nothing here
            var isDark = IsSystemDark;
            if (isDark == lastIsDark)
                return;
            lastIsDark = isDark;
            SystemThemeChanged?.Invoke();
        });
    }

    // What the durations of Motion are multiplied by at each speed
    private const double SlowDurationScale = 1.5;
    private const double FastDurationScale = 0.6;

    public void ApplyAnimations(AnimationSettings settings)
    {
        // Durations are bound to transitions and animations of the views
        if (!Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(() => ApplyAnimations(settings));
            return;
        }

        var durationScale = settings.Speed switch
        {
            AnimationSpeed.Slow => SlowDurationScale,
            AnimationSpeed.Fast => FastDurationScale,
            _ => 1
        };

        Motion.Apply(settings.IsEnabled, durationScale);
    }

    public void ApplyInterfaceScale(int percent)
    {
        if (!Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(() => ApplyInterfaceScale(percent));
            return;
        }

        var factor = InterfaceScale.Normalize(percent) / 100.0;
        if (factor != WindowScale.Factor)
            WindowCrossFade.Run(() => WindowScale.Apply(factor));
    }
}
