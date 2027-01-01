using System;
using System.Threading.Tasks;
using Client.Application.Coordinator;
using Client.Avalonia.Localization;
using Client.Core.Coordinator;
using Client.ViewModels.Dialogs;

namespace Client.ViewModels.People;

/// <summary>
/// Adding a user to the contacts and blocking them, the same from every menu: the contacts, the user card,
/// a message and a peer of a voice session. Blocking asks first.
/// </summary>
/// <param name="session">The connected coordinator session, or null.</param>
/// <param name="ask">Shows a message box.</param>
public sealed class RelationActions(Func<ICoordinatorSession?> session, Func<MessageBoxVM, Task<Result>> ask)
{
    /// <summary>The server keeps contacts, and this is somebody else.</summary>
    public bool IsAvailable(int userId) =>
        userId > 0 && session() is { HasUserRelations: true } current && current.GetCurrentUser().Id != userId;

    public bool IsContact(int userId) => session()?.IsContact(userId) == true;
    public bool IsBlocked(int userId) => session()?.IsBlocked(userId) == true;

    public bool CanAddContact(int userId) => IsAvailable(userId) && !IsContact(userId) && !IsBlocked(userId);
    public bool CanRemoveContact(int userId) => IsAvailable(userId) && IsContact(userId);
    public bool CanBlock(int userId) => IsAvailable(userId) && !IsBlocked(userId);
    public bool CanUnblock(int userId) => IsAvailable(userId) && IsBlocked(userId);

    public Task AddContact(int userId) => Change(userId, "people.contact.add", current => current.SetContact(userId, true));

    public Task RemoveContact(int userId) =>
        Change(userId, "people.contact.remove", current => current.SetContact(userId, false));

    /// <returns>Whether the user is blocked now.</returns>
    public async Task<bool> Block(int userId, string? name)
    {
        if (!CanBlock(userId) || await ask(new MessageBoxVM(Icon.Block, Buttons.YesNo,
                Strings.Format("people.block.question", ("name", name ?? Strings.Get("chat.unknownUser"))),
                Strings.Get("people.block.title"))) != Result.Yes)
            return false;

        return await Change(userId, "people.block", current => current.SetBlocked(userId, true));
    }

    public Task Unblock(int userId) => Change(userId, "people.unblock", current => current.SetBlocked(userId, false));

    /// <returns>Whether the server took the change; what it refused is told in a box.</returns>
    private async Task<bool> Change(int userId, string titleKey, Func<ICoordinatorSession, Task<RequestResult>> change)
    {
        if (!IsAvailable(userId) || session() is not { } current)
            return false;

        var result = await change(current);
        // A rejection by the roles is reported on its own
        if (!result.IsSuccess && !result.IsRejected)
            await ask(new MessageBoxVM(Icon.Error, Buttons.Ok, Describe(result), Strings.Get(titleKey)));
        return result.IsSuccess;
    }

    private static string Describe(RequestResult result) => result.Error == Shared.Enums.ErrorCode.TooManyUserRelations
        ? Strings.Get("people.error.tooMany")
        : Strings.Get("people.error.failed");
}
