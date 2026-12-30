using Client.Application.Ports.Repositories;

namespace Client.Application.Settings;

/// <summary>Removes from this device what it kept of an account that no longer exists on its server.</summary>
public sealed class DeletedAccountCleaner(IAccountingService accounting, IChatCacheRepository chatCache,
    IChatDraftsRepository drafts, IChatOutboxRepository outbox, IPushKeysRepository pushKeys)
{
    /// <param name="userId">Null for an account that was not saved, such as one of a temporary device.</param>
    public async Task CleanAsync(string coordinatorId, int? userId)
    {
        if (userId is { } id)
            await accounting.RemoveUserIdentityAsync(coordinatorId, id);

        await pushKeys.RemoveAsync(coordinatorId);
        await chatCache.RemoveExceptAsync(coordinatorId, []);

        // Drafts and waiting messages are kept by the server, not by the account: another account may need them
        var hasOtherAccounts = (await accounting.GetAllSavedCoordinatorsAsync())
            .Any(coordinator => coordinator.CoordinatorId == coordinatorId && coordinator.Users.Count > 0);
        if (hasOtherAccounts)
            return;

        foreach (var chatId in (await drafts.GetAllAsync(coordinatorId)).Keys)
            await drafts.SetAsync(coordinatorId, chatId, null);
        foreach (var message in await outbox.GetAllAsync(coordinatorId))
            await outbox.DeleteAsync(message.ClientMessageId);
    }
}
