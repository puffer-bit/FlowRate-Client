using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Styling;
using Client.Avalonia.Styles.Theming;
using Client.Core.Settings;
using Client.Core.Settings.Themes;
using Client.Services;
using Xunit;

namespace Client.Application.Tests;

[Collection("Application theme")]
public class ThemeServiceTests
{
    [Fact]
    public Task ThemeOfTheUserReplacesTheResourcesAndFixesTheVariant() => TestUiThread.RunAsync(() =>
    {
        var app = global::Avalonia.Application.Current!;
        var previousVariant = app.RequestedThemeVariant;
        var previous = app.Resources.MergedDictionaries.OfType<ThemeResources>().ToArray();
        try
        {
            var service = new ThemeService();
            var theme = ThemePresets.Light.CopyAs("Green").WithColor(ThemeTokens.Accent.Key, new ThemeColor(0, 0x80, 0));
            var settings = new AppearanceSettings { CustomThemes = [theme], ThemeId = theme.Id };

            service.ApplyTheme(settings);

            var resources = Assert.Single(app.Resources.MergedDictionaries.OfType<ThemeResources>());
            Assert.Same(theme, resources.Theme);
            Assert.Equal(ThemeVariant.Light, app.RequestedThemeVariant);
            Assert.True(app.TryGetResource("ColorAccent", ThemeVariant.Light, out var accent));
            Assert.Equal(Color.FromRgb(0, 0x80, 0), accent);
            Assert.True(app.TryGetResource("AccentBrush", ThemeVariant.Light, out var brush));
            Assert.Equal(Color.FromRgb(0, 0x80, 0), Assert.IsAssignableFrom<ISolidColorBrush>(brush).Color);

            // The same theme again changes nothing
            service.ApplyTheme(settings);
            Assert.Same(resources, app.Resources.MergedDictionaries.OfType<ThemeResources>().Single());

            service.ApplyTheme(settings with { ThemeId = ThemeIds.System });
            Assert.Equal(ThemeVariant.Default, app.RequestedThemeVariant);
        }
        finally
        {
            foreach (var added in app.Resources.MergedDictionaries.OfType<ThemeResources>().ToArray())
                app.Resources.MergedDictionaries.Remove(added);
            foreach (var resources in previous)
                app.Resources.MergedDictionaries.Add(resources);
            app.RequestedThemeVariant = previousVariant;
        }
    });

    [Fact]
    public void EveryTokenHasAColorResourceAndTheBrushesOfTheViews()
    {
        foreach (var preset in ThemePresets.All)
        {
            var resources = new ThemeResources(preset);
            foreach (var token in ThemeTokens.All)
                Assert.True(resources.ContainsKey(token.ResourceKey), token.ResourceKey);
            foreach (var key in new[] { "PrimaryTextBrush", "SecondaryTextBrush", "AccentBrush", "BackgroundBrush",
                         "SurfaceBrush", "SurfaceRaisedBrush", "SurfaceAltBrush", "ColorOverlaySubtle", "ColorOverlayStrong",
                         "SessionGlowFarBrush", "MsgBubbleMineBrush", "SystemAccentColor", "DialogShadow" })
                Assert.True(resources.ContainsKey(key), key);
        }
    }
}

[CollectionDefinition("Application theme", DisableParallelization = true)]
public class ApplicationThemeCollection;
