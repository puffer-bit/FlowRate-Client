using Client.Core.Chat;
using Client.Database.Sqlite;
using Client.Database.Sqlite.Repositories;
using Xunit;

namespace Client.Database.Sqlite.Tests;

[Collection(DatabaseTestCollection.Name)]
public class ChatReadStateRepositoryTests
{
    [Fact]
    public async Task UpgradeAddsLocalReadsWithoutChangingExistingData()
    {
        await using var database = await TestDatabase.CreateAtVersionAsync(26);
        await database.ExecuteAsync("""
            UPDATE AudioSettings SET InputVolume = 1.5;
            """);
        var result = await new DatabaseInitializer(database.Database,
            Microsoft.Extensions.Logging.Abstractions.NullLogger<DatabaseInitializer>.Instance).VerifyDatabaseAsync();
        Assert.Equal(Client.Application.Ports.DatabaseState.NoError, result);
        Assert.Equal(51L, await database.ScalarAsync("PRAGMA user_version"));
        Assert.Equal(1.5, await database.ScalarAsync("SELECT InputVolume FROM AudioSettings"));
        var repository = new ChatReadStateRepository(database.Database);
        await repository.SetAsync("server", 1, new ChatReadState(7, 20, 0, 0));
        Assert.Equal([new ChatReadState(7, 20, 0, 0)], await repository.GetAsync("server", 1));
    }

    [Fact]
    public async Task PositionsPersistAreIsolatedAndNeverMoveBackwards()
    {
        await using var database = await TestDatabase.CreateMigratedAsync();
        var repository = new ChatReadStateRepository(database.Database);
        await repository.SetAsync("server", 1, new ChatReadState(7, 20, 2, 1));
        await repository.SetAsync("server", 1, new ChatReadState(7, 10, 0, 0));
        await repository.SetAsync("server", 2, new ChatReadState(7, 30, 0, 0));
        await repository.SetAsync("other", 1, new ChatReadState(7, 40, 0, 0));

        repository = new ChatReadStateRepository(new SqliteDatabase(database.FilePath));
        Assert.Equal([new ChatReadState(7, 20, 0, 0)], await repository.GetAsync("server", 1));
        Assert.Equal([new ChatReadState(7, 30, 0, 0)], await repository.GetAsync("server", 2));
        Assert.Equal([new ChatReadState(7, 40, 0, 0)], await repository.GetAsync("other", 1));
        Assert.Empty(await repository.GetAsync("other", 2));
    }

    [Fact]
    public async Task DeleteRemovesOnlyThePositionsOfThatAccount()
    {
        await using var database = await TestDatabase.CreateMigratedAsync();
        var repository = new ChatReadStateRepository(database.Database);
        await repository.SetAsync("server", 1, new ChatReadState(7, 20, 0, 0));
        await repository.SetAsync("server", 2, new ChatReadState(7, 30, 0, 0));

        await repository.DeleteAsync("server", 1);

        Assert.Empty(await repository.GetAsync("server", 1));
        Assert.Equal([new ChatReadState(7, 30, 0, 0)], await repository.GetAsync("server", 2));
    }
}
