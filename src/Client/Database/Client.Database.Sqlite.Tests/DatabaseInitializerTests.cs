using Xunit;
using Client.Application.Ports;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;

namespace Client.Database.Sqlite.Tests;

[Collection(DatabaseTestCollection.Name)]
public sealed class DatabaseInitializerTests
{
    [Fact]
    public async Task ExistingBehaviorSettingsGainScreenAwakeWithoutChangingPreferences()
    {
        await using var database = await TestDatabase.CreateAtVersionAsync(39);
        await database.ExecuteAsync("UPDATE BehaviorSettings SET IsAutoConnectEnabled = 1, CloseButtonAction = 2, QuickReaction = '🔥'");
        var state = await new DatabaseInitializer(database.Database, NullLogger<DatabaseInitializer>.Instance).VerifyDatabaseAsync();
        var settings = await new Client.Database.Sqlite.Repositories.BehaviorSettingsRepository(database.Database).GetAsync();

        Assert.Equal(DatabaseState.NoError, state);
        Assert.True(settings.KeepScreenOnWhileWatching);
        Assert.True(settings.KeepScreenOnWhileSharing);
        Assert.True(settings.IsAutoConnectEnabled);
        Assert.Equal(Client.Core.Settings.CloseButtonAction.Exit, settings.CloseButtonAction);
        Assert.Equal("🔥", settings.QuickReaction);
        Assert.Equal(62L, await database.ScalarAsync("PRAGMA user_version"));
    }

    [Fact]
    public async Task ExistingInstallationsKeepAutoConnectWhileNewOnesHaveItOn()
    {
        await using var existing = await TestDatabase.CreateAtVersionAsync(42);
        await existing.ExecuteAsync("""
            INSERT INTO SavedCoordinators (CoordinatorId, Name, Address, Port, SaveOrder) VALUES ('old', NULL, 'a', 1, 1);
            INSERT INTO SavedCoordinators (CoordinatorId, Name, Address, Port, SaveOrder) VALUES ('recent', NULL, 'b', 1, 2);
            """);
        Assert.Equal(DatabaseState.NoError,
            await new DatabaseInitializer(existing.Database, NullLogger<DatabaseInitializer>.Instance).VerifyDatabaseAsync());
        var behavior = new Client.Database.Sqlite.Repositories.BehaviorSettingsRepository(existing.Database);

        Assert.False((await behavior.GetAsync()).IsAutoConnectEnabled);
        // The server saved most recently stands for the last connection, its account unknown
        Assert.Equal(("recent", (int?)null), await behavior.GetLastConnectionAsync());

        await using var empty = await TestDatabase.CreateAtVersionAsync(42);
        Assert.Equal(DatabaseState.NoError,
            await new DatabaseInitializer(empty.Database, NullLogger<DatabaseInitializer>.Instance).VerifyDatabaseAsync());
        Assert.True((await new Client.Database.Sqlite.Repositories.BehaviorSettingsRepository(empty.Database).GetAsync())
            .IsAutoConnectEnabled);
    }

    [Fact]
    public async Task ExistingEncoderOverridesMigrateToCodecSettings()
    {
        await using var database = await TestDatabase.CreateAtVersionAsync(32);
        await database.ExecuteAsync("INSERT INTO EncoderParameters (Encoder, Name, Value) VALUES ('vaav1enc', 'qp', '120')");
        await database.ExecuteAsync("UPDATE VideoSettings SET Av1Encoder = 'vaav1enc'");
        var state = await new DatabaseInitializer(database.Database, NullLogger<DatabaseInitializer>.Instance).VerifyDatabaseAsync();
        Assert.Equal(DatabaseState.NoError, state);
        var repository = new Client.Database.Sqlite.Repositories.VideoSettingsRepository(database.Database);
        var settings = await repository.GetAsync();
        Assert.Equal("vaav1enc", settings.Av1Encoder);
        Assert.Equal(new Client.Core.Settings.CodecPropertyOverride("vaav1enc", "qp", "120"), Assert.Single(settings.CodecOverrides));
        Assert.Null(settings.Vp8Encoder);
        Assert.Null(settings.Vp9Decoder);
        Assert.False(settings.IsCodecSettingsWarningAcknowledged);
    }

    [Fact]
    public async Task ExistingVideoSettingsGainAutomaticAv1CodecsWithoutChangingH264()
    {
        await using var database = await TestDatabase.CreateAtVersionAsync(30);
        await database.ExecuteAsync("UPDATE VideoSettings SET Encoder = 'openh264enc', IsZeroCopyEnabled = 0");

        var state = await new DatabaseInitializer(database.Database, NullLogger<DatabaseInitializer>.Instance).VerifyDatabaseAsync();
        var repository = new Client.Database.Sqlite.Repositories.VideoSettingsRepository(database.Database);
        var settings = await repository.GetAsync();

        Assert.Equal(DatabaseState.NoError, state);
        Assert.Null(settings.Av1Encoder);
        Assert.Null(settings.Av1Decoder);
        Assert.Equal("openh264enc", settings.Encoder);
        Assert.False(settings.IsZeroCopyEnabled);
    }

    [Fact]
    public async Task CreatesTheSchemaInANewFile()
    {
        await using var database = TestDatabase.CreateEmpty();

        var state = await new DatabaseInitializer(database.Database, NullLogger<DatabaseInitializer>.Instance).VerifyDatabaseAsync();

        Assert.Equal(DatabaseState.NoError, state);
        Assert.Equal(62L, await database.ScalarAsync("PRAGMA user_version"));
        Assert.Equal("wal", await database.ScalarAsync("PRAGMA journal_mode"));
        Assert.Equal(1L, await database.ScalarAsync("SELECT COUNT(*) FROM AudioSettings"));
    }

    [Fact]
    public async Task ExistingAudioSettingsGainChatVolumeWithoutChangingOtherVolumes()
    {
        await using var database = await TestDatabase.CreateAtVersionAsync(23);
        await database.ExecuteAsync("""
            UPDATE AudioSettings SET InputVolume = 1.5, SoundsVolume = 0.4;
            """);

        var state = await new DatabaseInitializer(database.Database, NullLogger<DatabaseInitializer>.Instance).VerifyDatabaseAsync();

        Assert.Equal(DatabaseState.NoError, state);
        Assert.Equal(62L, await database.ScalarAsync("PRAGMA user_version"));
        Assert.Equal(0.67, await database.ScalarAsync("SELECT ChatAudioVolume FROM AudioSettings"));
        Assert.Equal(1.5, await database.ScalarAsync("SELECT InputVolume FROM AudioSettings"));
        Assert.Equal(0.4, await database.ScalarAsync("SELECT SoundsVolume FROM AudioSettings"));
    }

    [Fact]
    public async Task ExistingAudioSettingsGainVideoVolumeWithoutChangingAudioVolume()
    {
        await using var database = await TestDatabase.CreateAtVersionAsync(24);
        await database.ExecuteAsync("""
            UPDATE AudioSettings SET ChatAudioVolume = 0.25;
            """);

        var state = await new DatabaseInitializer(database.Database, NullLogger<DatabaseInitializer>.Instance).VerifyDatabaseAsync();

        Assert.Equal(DatabaseState.NoError, state);
        Assert.Equal(62L, await database.ScalarAsync("PRAGMA user_version"));
        Assert.Equal(0.67, await database.ScalarAsync("SELECT ChatVideoVolume FROM AudioSettings"));
        Assert.Equal(0.25, await database.ScalarAsync("SELECT ChatAudioVolume FROM AudioSettings"));
    }

    [Fact]
    public async Task RunningAgainChangesNothing()
    {
        await using var database = await TestDatabase.CreateMigratedAsync();
        await database.ExecuteAsync("UPDATE AudioSettings SET InputVolume = 1.5");

        var state = await new DatabaseInitializer(database.Database, NullLogger<DatabaseInitializer>.Instance).VerifyDatabaseAsync();

        Assert.Equal(DatabaseState.NoError, state);
        Assert.Equal(1.5, await database.ScalarAsync("SELECT InputVolume FROM AudioSettings"));
    }

    [Fact]
    public async Task MovesAnEntityFrameworkDatabaseAside()
    {
        await using var database = TestDatabase.CreateEmpty();
        await database.ExecuteAsync("CREATE TABLE __EFMigrationsHistory (MigrationId TEXT); CREATE TABLE Coordinators (Id TEXT);");
        SqliteConnection.ClearAllPools();

        var state = await new DatabaseInitializer(database.Database, NullLogger<DatabaseInitializer>.Instance).VerifyDatabaseAsync();

        Assert.Equal(DatabaseState.NoError, state);
        Assert.True(File.Exists(database.FilePath + ".ef-backup"));
        Assert.Null(await database.ScalarAsync("SELECT name FROM sqlite_master WHERE name = '__EFMigrationsHistory'"));
        Assert.Equal(62L, await database.ScalarAsync("PRAGMA user_version"));
    }

    [Fact]
    public async Task FrameCounterBecomesTheStatisticsOverTheScreens()
    {
        // A database of 021, where the frame counter was a column of the debug settings
        await using var database = await TestDatabase.CreateAtVersionAsync(21);
        await database.ExecuteAsync("UPDATE DebugSettings SET ShowFrameStats = 1, LibWebRTCLogLevel = 3");

        var state = await new DatabaseInitializer(database.Database, NullLogger<DatabaseInitializer>.Instance).VerifyDatabaseAsync();

        Assert.Equal(DatabaseState.NoError, state);
        Assert.Equal(62L, await database.ScalarAsync("PRAGMA user_version"));
        Assert.Equal(1L, await database.ScalarAsync("SELECT MediaPerfOverlay FROM DebugSettings"));
        Assert.Equal(31L, await database.ScalarAsync("SELECT MediaPerfSections FROM DebugSettings"));
        Assert.Equal(3L, await database.ScalarAsync("SELECT LibWebRTCLogLevel FROM DebugSettings"));
        Assert.Equal(0L, await database.ScalarAsync(
            "SELECT COUNT(*) FROM pragma_table_info('DebugSettings') WHERE name = 'ShowFrameStats'"));
    }

    [Fact]
    public async Task ExistingCoordinatorsGainSaveOrderWithoutLosingTheirIdentities()
    {
        await using var database = await TestDatabase.CreateAtVersionAsync(22);
        await database.ExecuteAsync("""
            INSERT INTO SavedCoordinators (CoordinatorId, Address, Port)
                VALUES ('old', 'server.local', 5000), ('replacement', 'server.local', 5000);
            INSERT INTO SavedIdentities (CoordinatorId, UserId, UserIdentity, Username)
                VALUES ('old', 1, 'old-identity', 'old-user'),
                       ('replacement', 1, 'new-identity', 'new-user');
            """);

        var state = await new DatabaseInitializer(database.Database, NullLogger<DatabaseInitializer>.Instance).VerifyDatabaseAsync();

        Assert.Equal(DatabaseState.NoError, state);
        Assert.Equal(62L, await database.ScalarAsync("PRAGMA user_version"));
        var repository = new Client.Database.Sqlite.Repositories.AccountingSettingsRepository(database.Database);
        var coordinator = await repository.GetCoordinatorAsync("replacement");
        Assert.Equal("replacement", coordinator!.CoordinatorId);
        var user = Assert.Single(coordinator.Users);
        Assert.Equal("new-user", user.Username);
        // Saved for the login of protocol 3: the account stays, and logs in again
        Assert.False(user.CanLogIn);
        Assert.Equal(2L, await database.ScalarAsync("SELECT COUNT(*) FROM SavedIdentities"));
    }

    [Fact]
    public async Task RefusesADatabaseOfANewerBuild()
    {
        await using var database = await TestDatabase.CreateMigratedAsync();
        await database.ExecuteAsync("PRAGMA user_version = 99");

        var state = await new DatabaseInitializer(database.Database, NullLogger<DatabaseInitializer>.Instance).VerifyDatabaseAsync();

        Assert.Equal(DatabaseState.NewerThanApplication, state);
        Assert.Equal(99L, await database.ScalarAsync("PRAGMA user_version"));
    }

    [Fact]
    public async Task ReportsAFileThatIsNotADatabase()
    {
        await using var database = TestDatabase.CreateEmpty();
        await File.WriteAllTextAsync(database.FilePath, new string('x', 4096), TestContext.Current.CancellationToken);

        var state = await new DatabaseInitializer(database.Database, NullLogger<DatabaseInitializer>.Instance).VerifyDatabaseAsync();

        Assert.Equal(DatabaseState.Corrupted, state);
    }

    [Fact]
    public async Task ResetMovesTheFileAsideAndStartsANewOne()
    {
        await using var database = await TestDatabase.CreateMigratedAsync();
        await database.ExecuteAsync("PRAGMA user_version = 99");
        var initializer = new DatabaseInitializer(database.Database, NullLogger<DatabaseInitializer>.Instance);

        var backupPath = initializer.ResetDatabase();

        Assert.True(File.Exists(backupPath));
        Assert.StartsWith(database.FilePath + ".broken-", backupPath);
        Assert.False(File.Exists(database.FilePath));

        Assert.Equal(DatabaseState.NoError, await initializer.VerifyDatabaseAsync());
        Assert.Equal(1L, await database.ScalarAsync("SELECT COUNT(*) FROM AudioSettings"));
    }

    [Fact]
    public async Task ResetForgetsThePasswordOfTheOldFile()
    {
        await using var database = await TestDatabase.CreateMigratedAsync();
        database.Database.Configure("secret", isFileLocked: false);
        var initializer = new DatabaseInitializer(database.Database, NullLogger<DatabaseInitializer>.Instance);

        initializer.ResetDatabase();

        Assert.Null(database.Database.Password);
        Assert.Equal(DatabaseState.NoError, await initializer.VerifyDatabaseAsync());
        Assert.False(database.Database.IsFileEncrypted);
    }
}
