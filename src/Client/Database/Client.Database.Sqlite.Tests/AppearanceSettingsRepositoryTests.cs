using Client.Core.Chat;
using Client.Core.Settings;
using Client.Core.Settings.Themes;
using Client.Database.Sqlite.Repositories;
using Xunit;

namespace Client.Database.Sqlite.Tests;

[Collection(DatabaseTestCollection.Name)]
public sealed class AppearanceSettingsRepositoryTests
{
    [Fact]
    public async Task NothingSavedGivesTheDefaults()
    {
        await using var database = await TestDatabase.CreateMigratedAsync();
        var repository = new AppearanceSettingsRepository(database.Database);

        var settings = await repository.LoadAsync();

        Assert.Equal(ThemeIds.Dark, settings.ThemeId);
        Assert.Null(settings.Language);
        Assert.Empty(settings.CustomThemes);
        Assert.Equal(new AnimationSettings(), settings.Animations);
        Assert.Equal(InterfaceScale.Default, settings.InterfaceScale);
        Assert.Equal(ChatMessageLayout.List, settings.ChatMessageLayout);
    }

    [Fact]
    public async Task SnapshotRoundTripsWithTheThemesOfTheUser()
    {
        await using var database = await TestDatabase.CreateMigratedAsync();
        var repository = new AppearanceSettingsRepository(database.Database);
        var theme = new ThemeDefinition
        {
            Id = "0123456789abcdef0123456789abcdef",
            Name = "Ночь",
            Brightness = ThemeBrightness.Light,
            Colors = new Dictionary<string, string> { ["Accent"] = "#FF8800", ["FromANewerBuild"] = "#123456" }
        };

        await repository.SaveAsync(new AppearanceSettings
        {
            Language = "ru",
            ThemeId = theme.Id,
            SystemLightThemeId = theme.Id,
            CustomThemes = [theme],
            Animations = new AnimationSettings { IsEnabled = false, Speed = AnimationSpeed.Fast },
            InterfaceScale = 130,
            UseCustomTitleBar = true,
            IsExperimentalEnabled = true,
            ChatMessageLayout = ChatMessageLayout.Bubbles,
            GroupOnlineChatUsers = true
        });

        var loaded = await new AppearanceSettingsRepository(database.Database).LoadAsync();
        Assert.Equal("ru", loaded.Language);
        Assert.Equal(theme.Id, loaded.ThemeId);
        Assert.Equal(theme.Id, loaded.SystemLightThemeId);
        var stored = Assert.Single(loaded.CustomThemes);
        Assert.Equal("Ночь", stored.Name);
        Assert.Equal(ThemeBrightness.Light, stored.Brightness);
        Assert.Equal("#FF8800", stored.Colors["Accent"]);
        // A color this build does not know survives for the build that does
        Assert.Equal("#123456", stored.Colors["FromANewerBuild"]);
        Assert.Equal(new AnimationSettings { IsEnabled = false, Speed = AnimationSpeed.Fast }, loaded.Animations);
        Assert.Equal(130, loaded.InterfaceScale);
        Assert.True(loaded.UseCustomTitleBar);
        Assert.True(loaded.IsExperimentalEnabled);
        Assert.Equal(ChatMessageLayout.Bubbles, loaded.ChatMessageLayout);
        Assert.True(loaded.GroupOnlineChatUsers);
    }

    [Fact]
    public async Task OutOfRangeValuesAreBroughtBack()
    {
        await using var database = await TestDatabase.CreateMigratedAsync();
        await database.ExecuteAsync("""
            UPDATE AppearanceSettings SET Snapshot =
                '{"ThemeId":"gone","SystemDarkThemeId":"light","InterfaceScale":137,"ChatMessageLayout":9,
                  "AnimationSpeed":7}'
            """);

        var settings = await new AppearanceSettingsRepository(database.Database).LoadAsync();

        Assert.Equal(ThemeIds.Dark, settings.ThemeId);
        Assert.Equal(140, settings.InterfaceScale);
        Assert.Equal(ChatMessageLayout.List, settings.ChatMessageLayout);
        Assert.Equal(AnimationSpeed.Normal, settings.Animations.Speed);
        // A light theme for the dark mode is what was stored; only a missing theme is replaced
        Assert.Equal(ThemeIds.Light, settings.SystemDarkThemeId);
    }

    [Fact]
    public async Task ValueMissingFromTheSnapshotGetsItsDefault()
    {
        await using var database = await TestDatabase.CreateMigratedAsync();
        await database.ExecuteAsync("""UPDATE AppearanceSettings SET Snapshot = '{"Language":"ru"}'""");

        var settings = await new AppearanceSettingsRepository(database.Database).LoadAsync();

        Assert.Equal("ru", settings.Language);
        Assert.Equal(new AppearanceSettings { Language = "ru" } with { CustomThemes = settings.CustomThemes }, settings);
        Assert.Empty(settings.CustomThemes);
    }

    [Fact]
    public async Task UnreadableSnapshotFallsBackToTheColumns()
    {
        await using var database = await TestDatabase.CreateMigratedAsync();
        await database.ExecuteAsync("""
            UPDATE AppearanceSettings SET LanguageCode = 'ru', ThemeType = 1, Snapshot = '{not json';
            """);

        var settings = await new AppearanceSettingsRepository(database.Database).LoadAsync();

        Assert.Equal("ru", settings.Language);
        Assert.Equal(ThemeIds.Light, settings.ThemeId);
    }

    [Fact]
    public async Task DatabaseOfAnOlderBuildIsReadFromItsColumns()
    {
        await using var database = await TestDatabase.CreateAtVersionAsync(48);
        await database.ExecuteAsync("""
            UPDATE AppearanceSettings SET LanguageCode = 'ru', ThemeType = 1, IsAnimationEnabled = 0,
                AnimationSpeed = 2, InterfaceScale = 120, UseCustomTitleBar = 1, IsExperimentalEnabled = 1,
                GroupOnlineChatUsers = 1, ChatMessageLayout = 1;
            """);
        await MigrateAsync(database);

        var settings = await new AppearanceSettingsRepository(database.Database).LoadAsync();

        Assert.Equal("ru", settings.Language);
        Assert.Equal(ThemeIds.Light, settings.ThemeId);
        Assert.Empty(settings.CustomThemes);
        Assert.Equal(new AnimationSettings { IsEnabled = false, Speed = AnimationSpeed.Fast }, settings.Animations);
        Assert.Equal(120, settings.InterfaceScale);
        Assert.True(settings.UseCustomTitleBar);
        Assert.True(settings.IsExperimentalEnabled);
        Assert.True(settings.GroupOnlineChatUsers);
        Assert.Equal(ChatMessageLayout.Bubbles, settings.ChatMessageLayout);
    }

    [Fact]
    public async Task ChosenColorsOfAnOlderBuildBecomeAThemeOfTheUser()
    {
        await using var database = await TestDatabase.CreateAtVersionAsync(48);
        await database.ExecuteAsync("""
            UPDATE AppearanceSettings SET ThemeType = 1, PrimaryColor = '#FF8800', ErrorColor = 'not a color';
            """);
        await MigrateAsync(database);

        var settings = await new AppearanceSettingsRepository(database.Database).LoadAsync();

        var theme = Assert.Single(settings.CustomThemes);
        Assert.Equal(theme.Id, settings.ThemeId);
        Assert.Equal(ThemeBrightness.Light, theme.Brightness);
        Assert.Equal("#FF8800", theme.Colors[ThemeTokens.Accent.Key]);
        Assert.False(theme.Colors.ContainsKey(ThemeTokens.Error.Key));
    }

    [Fact]
    public async Task ChosenColorsWhileFollowingTheSystemBecomeADarkAndALightTheme()
    {
        await using var database = await TestDatabase.CreateAtVersionAsync(48);
        await database.ExecuteAsync("UPDATE AppearanceSettings SET ThemeType = 3, SaveColor = '#00AA55';");
        await MigrateAsync(database);

        var settings = await new AppearanceSettingsRepository(database.Database).LoadAsync();

        Assert.Equal(ThemeIds.System, settings.ThemeId);
        Assert.Equal(2, settings.CustomThemes.Count);
        Assert.Equal(ThemeBrightness.Dark, settings.FindTheme(settings.SystemDarkThemeId)!.Brightness);
        Assert.Equal(ThemeBrightness.Light, settings.FindTheme(settings.SystemLightThemeId)!.Brightness);
        Assert.All(settings.CustomThemes, theme => Assert.Equal("#00AA55", theme.Colors[ThemeTokens.Save.Key]));
    }

    [Fact]
    public async Task SavingKeepsTheOldColumnsForAnOlderBuild()
    {
        await using var database = await TestDatabase.CreateMigratedAsync();
        await database.ExecuteAsync("UPDATE AppearanceSettings SET LanguageCode = 'ru';");
        var repository = new AppearanceSettingsRepository(database.Database);

        await repository.SaveAsync((await repository.LoadAsync()) with { Language = "en" });

        Assert.Equal("en", (await repository.LoadAsync()).Language);
        Assert.Equal("ru", await database.ScalarAsync("SELECT LanguageCode FROM AppearanceSettings"));
    }

    private static async Task MigrateAsync(TestDatabase database)
    {
        var initializer = new DatabaseInitializer(database.Database,
            Microsoft.Extensions.Logging.Abstractions.NullLogger<DatabaseInitializer>.Instance);
        Assert.Equal(Client.Application.Ports.DatabaseState.NoError, await initializer.VerifyDatabaseAsync());
    }
}
