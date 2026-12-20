using Client.Application.Links;
using Client.Application.Ports.Repositories;
using Client.Application.Settings;
using Client.Core.Settings;
using Client.Core.Settings.Themes;
using Xunit;

namespace Client.Application.Tests;

public sealed class ThemeTests
{
    [Theory]
    [InlineData("#6C63FF", 0x6C, 0x63, 0xFF)]
    [InlineData("#806C63FF", 0x6C, 0x63, 0xFF)]
    [InlineData("#fff", 0xFF, 0xFF, 0xFF)]
    public void ColorIsReadWithoutItsTransparency(string text, byte r, byte g, byte b) =>
        Assert.Equal(new ThemeColor(r, g, b), ThemeColor.Parse(text));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("6C63FF")]
    [InlineData("#12345")]
    [InlineData("#GGGGGG")]
    public void TextThatIsNotAColorIsNone(string? text) => Assert.Null(ThemeColor.Parse(text));

    [Fact]
    public void BuiltInThemesSetEveryBaseColor()
    {
        foreach (var preset in ThemePresets.All)
        {
            foreach (var token in ThemeTokens.All.Where(token => !token.IsDerived))
                Assert.True(ThemeResolver.IsSet(preset, token), $"{preset.Id}: {token.Key}");
        }
    }

    [Fact]
    public void DerivedColorsFollowTheirBaseUntilSet()
    {
        var accent = new ThemeColor(0xFF, 0x88, 0x00);
        var theme = ThemePresets.Dark.CopyAs("Orange").WithColor(ThemeTokens.Accent.Key, accent);

        var palette = ThemeResolver.Resolve(theme);
        Assert.Equal(accent.Mix(ThemeColor.White, 0.11), palette[ThemeTokens.AccentHover.Key]);
        Assert.Equal(palette[ThemeTokens.AccentHover.Key], palette[ThemeTokens.Link.Key]);

        var link = new ThemeColor(1, 2, 3);
        var withLink = ThemeResolver.Resolve(theme.WithColor(ThemeTokens.Link.Key, link));
        Assert.Equal(link, withLink[ThemeTokens.Link.Key]);
        Assert.Equal(palette[ThemeTokens.AccentHover.Key], withLink[ThemeTokens.AccentHover.Key]);
    }

    [Fact]
    public void ColorNotSetIsTakenFromTheBuiltInThemeOfTheSameBrightness()
    {
        var theme = new ThemeDefinition { Id = "x", Brightness = ThemeBrightness.Light };

        Assert.Equal(ThemeResolver.Resolve(ThemePresets.Light), ThemeResolver.Resolve(theme));
    }

    [Fact]
    public void CopyLooksTheSameAndKeepsDerivedColorsDerived()
    {
        var copy = ThemePresets.Light.CopyAs("Mine");

        Assert.NotEqual(ThemePresets.Light.Id, copy.Id);
        Assert.False(copy.IsBuiltIn);
        Assert.Equal(ThemeResolver.Resolve(ThemePresets.Light), ThemeResolver.Resolve(copy));
        Assert.False(ThemeResolver.IsSet(copy, ThemeTokens.AccentHover));
    }

    [Fact]
    public void DeletedThemeIsReplacedWhereverItWasChosen()
    {
        var dark = ThemePresets.Dark.CopyAs("Dark mine");
        var light = ThemePresets.Light.CopyAs("Light mine");
        var settings = new AppearanceSettings
        {
            CustomThemes = [dark, light],
            ThemeId = light.Id,
            SystemDarkThemeId = dark.Id,
            SystemLightThemeId = light.Id
        };

        var withoutLight = settings.WithoutCustomTheme(light.Id);
        Assert.Equal(ThemeIds.Light, withoutLight.ThemeId);
        Assert.Equal(ThemeIds.Light, withoutLight.SystemLightThemeId);
        Assert.Equal(dark.Id, withoutLight.SystemDarkThemeId);
        Assert.Single(withoutLight.CustomThemes);

        // A built-in theme cannot be deleted
        Assert.Same(settings, settings.WithoutCustomTheme(ThemeIds.Dark));
    }

    [Fact]
    public void FollowingTheSystemShowsTheThemeOfItsMode()
    {
        var mine = ThemePresets.Dark.CopyAs("Mine");
        var settings = new AppearanceSettings { ThemeId = ThemeIds.System, CustomThemes = [mine], SystemDarkThemeId = mine.Id };

        Assert.Same(mine, settings.ResolveTheme(isSystemDark: true));
        Assert.Same(ThemePresets.Light, settings.ResolveTheme(isSystemDark: false));
        Assert.Same(ThemePresets.Dark, (settings with { ThemeId = "gone" }).ResolveTheme(isSystemDark: false));
    }

    [Fact]
    public void ThemeTravelsWholeInALink()
    {
        var theme = ThemePresets.Light.CopyAs("Закат").WithColor(ThemeTokens.Accent.Key, new ThemeColor(0xFF, 0x55, 0x00))
            .WithColor(ThemeTokens.Link.Key, new ThemeColor(1, 2, 3));

        var link = FlowRateLinks.Theme(theme);
        var parsed = Assert.IsType<ThemeLink>(FlowRateLinks.Parse(link));

        Assert.NotEqual(theme.Id, parsed.Theme.Id);
        Assert.Equal("Закат", parsed.Theme.Name);
        Assert.Equal(ThemeBrightness.Light, parsed.Theme.Brightness);
        Assert.Equal(ThemeResolver.Resolve(theme), ThemeResolver.Resolve(parsed.Theme));
        // Short enough to send in a message
        Assert.True(link.Length < 1500, link.Length.ToString());
    }

    [Fact]
    public void ThemeFileIsReadBack()
    {
        var theme = ThemePresets.Dark.CopyAs("File");

        var read = ThemeSharing.FromFile(ThemeSharing.ToFile(theme));

        Assert.NotNull(read);
        Assert.Equal("File", read.Name);
        Assert.Equal(ThemeResolver.Resolve(theme), ThemeResolver.Resolve(read));
    }

    [Theory]
    [InlineData("")]
    [InlineData("not base64 at all!")]
    [InlineData("AAAA")]
    public void TextThatIsNotAThemeIsRejected(string data)
    {
        Assert.Null(ThemeSharing.Decode(data));
        Assert.Null(ThemeSharing.FromFile(data));
        Assert.Null(FlowRateLinks.Parse("flowrate://theme?data=" + data));
    }

    [Fact]
    public void SharedColorsThatAreNotColorsAreDropped()
    {
        var read = ThemeSharing.FromFile("""{"v":1,"name":"x","brightness":"light","colors":{"Accent":"red","Link":"#010203"}}""");

        Assert.NotNull(read);
        Assert.False(read.Colors.ContainsKey("Accent"));
        Assert.Equal("#010203", read.Colors["Link"]);
    }

    [Fact]
    public async Task ChangesAreAnnouncedAtOnceAndTheLastOneIsSaved()
    {
        var repository = new MemoryRepository();
        var service = new AppearanceService(repository);
        var changes = new List<(AppearanceSettings Old, AppearanceSettings New)>();
        service.Changed += (old, updated) => changes.Add((old, updated));

        await service.UpdateAsync(settings => settings with { Language = "ru" });
        await service.UpdateAsync(settings => settings with { InterfaceScale = 120 });
        // No change, no event and no write
        await service.UpdateAsync(settings => settings);

        Assert.Equal(2, changes.Count);
        Assert.Null(changes[0].Old.Language);
        Assert.Equal("ru", changes[1].New.Language);
        Assert.Equal(120, repository.Saved?.InterfaceScale);
        Assert.Equal("ru", repository.Saved?.Language);
        Assert.Equal(2, repository.Writes);
    }

    [Fact]
    public async Task ReadingAfterAChangeGivesTheChangedSettings()
    {
        var service = new AppearanceService(new MemoryRepository());
        await service.GetAsync();

        await service.UpdateAsync(settings => settings with { IsExperimentalEnabled = true });

        // A settings page opened again reads them anew: not what was loaded at the start
        Assert.True((await service.GetAsync()).IsExperimentalEnabled);
    }

    private sealed class MemoryRepository : IAppearanceSettingsRepository
    {
        public AppearanceSettings? Saved { get; private set; }
        public int Writes { get; private set; }

        public Task<AppearanceSettings> LoadAsync() => Task.FromResult(Saved ?? new AppearanceSettings());

        public Task SaveAsync(AppearanceSettings settings)
        {
            Saved = settings;
            Writes++;
            return Task.CompletedTask;
        }
    }
}
