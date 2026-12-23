using Xunit;
using Client.Application.Ports;
using Client.Core.Settings;
using Client.Database.Sqlite.Repositories;
using Microsoft.Extensions.Logging.Abstractions;

namespace Client.Database.Sqlite.Tests;

[Collection(DatabaseTestCollection.Name)]
public sealed class AttenuationSettingsRepositoryTests
{
    [Fact]
    public async Task NewDatabaseHasOnlyMediaForOthersOn()
    {
        await using var database = await TestDatabase.CreateMigratedAsync();
        var settings = await new AttenuationSettingsRepository(database.Database).GetAsync();

        Assert.False(settings.Media.WhenISpeak);
        Assert.True(settings.Media.WhenOthersSpeak);
        Assert.False(settings.UiSounds.WhenISpeak);
        Assert.False(settings.UiSounds.WhenOthersSpeak);
        Assert.False(settings.System.WhenISpeak);
        Assert.False(settings.System.WhenOthersSpeak);
        Assert.Equal(AttenuationSettings.DefaultAmount, settings.Media.WhenOthersSpeakAmount);
        Assert.Empty(settings.ExcludedApps);
    }

    [Fact]
    public async Task SavedSettingsAreReadBack()
    {
        await using var database = await TestDatabase.CreateMigratedAsync();
        await new AttenuationSettingsRepository(database.Database).SaveAsync(new AttenuationSettings
        {
            Media = new AttenuationGroup
            {
                WhenISpeak = true, WhenISpeakAmount = 0.1, WhenOthersSpeak = false, WhenOthersSpeakAmount = 0.2
            },
            UiSounds = new AttenuationGroup
            {
                WhenISpeak = false, WhenISpeakAmount = 0.3, WhenOthersSpeak = true, WhenOthersSpeakAmount = 0.4
            },
            System = new AttenuationGroup
            {
                WhenISpeak = true, WhenISpeakAmount = 0.5, WhenOthersSpeak = true, WhenOthersSpeakAmount = 0.6
            },
            ExcludedApps = ["game.exe", "Spotify"]
        });

        var settings = await new AttenuationSettingsRepository(database.Database).GetAsync();

        Assert.True(settings.Media.WhenISpeak);
        Assert.Equal(0.1, settings.Media.WhenISpeakAmount);
        Assert.False(settings.Media.WhenOthersSpeak);
        Assert.Equal(0.2, settings.Media.WhenOthersSpeakAmount);
        Assert.False(settings.UiSounds.WhenISpeak);
        Assert.Equal(0.3, settings.UiSounds.WhenISpeakAmount);
        Assert.True(settings.UiSounds.WhenOthersSpeak);
        Assert.Equal(0.4, settings.UiSounds.WhenOthersSpeakAmount);
        Assert.True(settings.System.WhenISpeak);
        Assert.Equal(0.5, settings.System.WhenISpeakAmount);
        Assert.True(settings.System.WhenOthersSpeak);
        Assert.Equal(0.6, settings.System.WhenOthersSpeakAmount);
        Assert.Equal(["game.exe", "Spotify"], settings.ExcludedApps);
    }

    [Theory]
    [InlineData(-1, 0)]
    [InlineData(2, 1)]
    [InlineData(double.NaN, AttenuationSettings.DefaultAmount)]
    public async Task AmountIsClamped(double requested, double expected)
    {
        await using var database = await TestDatabase.CreateMigratedAsync();
        var repository = new AttenuationSettingsRepository(database.Database);
        await repository.SaveAsync(new AttenuationSettings { System = new AttenuationGroup { WhenOthersSpeakAmount = requested } });

        Assert.Equal(expected, (await repository.GetAsync()).System.WhenOthersSpeakAmount);
    }

    [Fact]
    public async Task ExcludedAppsAreTrimmedAndDeduplicated()
    {
        await using var database = await TestDatabase.CreateMigratedAsync();
        var repository = new AttenuationSettingsRepository(database.Database);
        await repository.SaveAsync(new AttenuationSettings { ExcludedApps = [" game.exe ", "", "GAME.EXE", "bad\nname", "obs"] });

        Assert.Equal(["game.exe", "obs"], (await repository.GetAsync()).ExcludedApps);
    }

    [Fact]
    public async Task MigrationAddsTableWithoutChangingAudioSettings()
    {
        await using var database = await TestDatabase.CreateAtVersionAsync(50);
        await database.ExecuteAsync("UPDATE AudioSettings SET InputVolume = 1.5, SoundsVolume = 0.4;");

        var state = await new DatabaseInitializer(database.Database, NullLogger<DatabaseInitializer>.Instance).VerifyDatabaseAsync();

        Assert.Equal(DatabaseState.NoError, state);
        Assert.Equal(60L, await database.ScalarAsync("PRAGMA user_version"));
        Assert.Equal(1.5, await database.ScalarAsync("SELECT InputVolume FROM AudioSettings"));
        Assert.Equal(0.4, await database.ScalarAsync("SELECT SoundsVolume FROM AudioSettings"));
        Assert.True((await new AttenuationSettingsRepository(database.Database).GetAsync()).Media.WhenOthersSpeak);
    }
}
