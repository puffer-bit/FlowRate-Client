using Client.Application.Ports.Repositories;
using Client.Application.Security;
using Client.Application.Settings;
using Client.Core.Coordinator;
using Client.Core.Push;
using Client.Core.Settings;
using Client.Database.Sqlite.Repositories;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Client.Database.Sqlite.Tests;

[Collection(DatabaseTestCollection.Name)]
public sealed class DeletedAccountCleanerTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Clean_RemovesTheAccountAndItsChats_KeepingWhatAnotherAccountNeeds(bool hasOtherAccount)
    {
        await using var database = await TestDatabase.CreateMigratedAsync();
        var accounts = new AccountingSettingsRepository(database.Database);
        var drafts = new ChatDraftsRepository(database.Database);
        var outbox = new ChatOutboxRepository(database.Database);
        var pushKeys = new PushKeysRepository(database.Database);
        var cache = new ChatCacheRepository(database.Database);
        var vault = new DatabaseSecretVault(new SecretsRepository(database.Database));
        var accounting = new AccountingService(accounts, new TrustedCertificatesRepository(database.Database),
            vault, new VaultDeviceKeyStore(vault), NullLogger<AccountingService>.Instance);

        foreach (var server in new[] { "server", "elsewhere" })
        {
            await accounts.SaveCoordinatorAsync(new SavedCoordinatorModel
                { CoordinatorId = server, Name = server, Address = server, Port = 1 });
            await accounts.SaveUserAsync(new SavedUserModel { Id = 1, CoordinatorId = server, Username = "alice" });
            await drafts.SetAsync(server, 7, "not sent");
            await outbox.SaveAsync(new StoredOutgoingMessage(Guid.NewGuid(), server, 7, DateTimeOffset.UtcNow, "waiting",
                false, null, null, null, false, []));
            await pushKeys.SaveAsync(new PushKey(server, server, new byte[32], 1));
            await cache.ReplaceAsync(new ChatCacheKey(server, 7), [], 1, true);
        }
        if (hasOtherAccount)
            await accounts.SaveUserAsync(new SavedUserModel { Id = 2, CoordinatorId = "server", Username = "bob" });

        await new DeletedAccountCleaner(accounting, cache, drafts, outbox, pushKeys).CleanAsync("server", 1);

        Assert.Null(await accounts.GetCoordinatorInstanceAsync(("server", 1)));
        Assert.Null(await pushKeys.GetByCoordinatorAsync("server"));
        Assert.Null(await cache.GetNewestAsync(new ChatCacheKey("server", 7), 10));
        Assert.Equal(hasOtherAccount, (await drafts.GetAllAsync("server")).Count > 0);
        Assert.Equal(hasOtherAccount, (await outbox.GetAllAsync("server")).Count > 0);

        Assert.NotNull(await accounts.GetCoordinatorInstanceAsync(("elsewhere", 1)));
        Assert.NotNull(await pushKeys.GetByCoordinatorAsync("elsewhere"));
        Assert.NotNull(await cache.GetNewestAsync(new ChatCacheKey("elsewhere", 7), 10));
        Assert.Single(await drafts.GetAllAsync("elsewhere"));
        Assert.Single(await outbox.GetAllAsync("elsewhere"));
    }
}
