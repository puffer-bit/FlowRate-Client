using System;
using System.Collections.Generic;
using System.Reactive.Linq;
using System.Threading.Tasks;
using Client.Application.Coordinator;
using Client.Application.Ports.Repositories;
using Client.Avalonia.Localization;
using Client.Core.Coordinator;
using Client.Core.Users;
using Client.Services;
using Client.ViewModels.Dialogs;
using Client.ViewModels.People;
using Client.ViewModels.Profile;
using Client.ViewModels.Reports;
using ReactiveUI;
using Shared.Enums;
using Shared.Enums.User;

using Result = Client.ViewModels.Dialogs.Result;
using RxVoid = ReactiveUI.Primitives.RxVoid;

namespace Client.ViewModels.Main;

/// <summary>
/// What can be done to users of the connected coordinator: the profiles, the status, poking a peer of
/// a hybrid session or kicking it out, and banning a user.
/// </summary>
public sealed class UserActions
{
    public Func<UserModel, Task>? OpenDirectChat { get; set; }

    /// <summary>Opens the direct chat with a user and starts its call; set by the main window.</summary>
    public Func<UserModel, Task>? CallUser { get; set; }

    /// <summary>The direct chat with a user in the list, for muting it from the profile; set by the main window.</summary>
    public Func<int, Client.ViewModels.Sessions.List.ChatSessionVM?>? FindDirectChat { get; set; }

    /// <summary>Opens the form that reports a user to the moderators; set by the main window.</summary>
    public Func<ReportTarget, Task>? ReportUser { get; set; }
    public ReactiveCommand<RxVoid, RxVoid> EditProfileCommand { get; }

    /// <summary>Opens what the current user logs in with: the password, one-time codes and passkeys.</summary>
    public ReactiveCommand<RxVoid, RxVoid> ManageSecurityCommand { get; }
    public ReactiveCommand<int, RxVoid> ViewProfileCommand { get; }
    public ReactiveCommand<int, RxVoid> OpenDirectChatCommand { get; }
    public ReactiveCommand<UserStatus, RxVoid> SetStatusCommand { get; }
    public ReactiveCommand<(int SessionId, int UserId), RxVoid> KickPeerCommand { get; }

    /// <summary>Moves a peer of one hybrid session into another.</summary>
    public ReactiveCommand<(int SessionId, int UserId, int TargetSessionId), RxVoid> MovePeerCommand { get; }

    /// <summary>Bans a user from the coordinator, once the user agrees to it.</summary>
    public ReactiveCommand<(int UserId, string Name), RxVoid> BanUserCommand { get; }
    public ReactiveCommand<int, RxVoid> UnbanUserCommand { get; }

    /// <summary>Lets a peer waiting for the host into a hybrid session, or turns it away, which takes it out.</summary>
    public ReactiveCommand<(int SessionId, int UserId, bool IsApproved), RxVoid> AdmitPeerCommand { get; }

    /// <summary>Pokes a peer of the hybrid session we are in, with a message if there is one.</summary>
    public ReactiveCommand<(int SessionId, int UserId, string? Message), RxVoid> PokePeerCommand { get; }

    /// <summary>Contacts and blocking.</summary>
    public RelationActions Relations { get; }

    private readonly ReactiveCommand<string, RequestResult> _changeUsernameCommand;
    private readonly ReactiveCommand<(int UserId, string Username), RequestResult> _changeUserUsernameCommand;
    private readonly ReactiveCommand<PreparedAvatar, (RequestResult Result, string? AvatarUrl)> _setAvatarCommand;
    private readonly ReactiveCommand<int, RequestResult> _resetAvatarCommand;
    private readonly ReactiveCommand<(int UserId, int RoleId, bool Has), RequestResult<IReadOnlyList<int>>>
        _setUserRoleCommand;

    private readonly Func<ICoordinatorSession?> _session;
    private readonly Func<UserModel?> _currentUser;
    private readonly IAvatarService _avatars;
    private readonly IUserNotesRepository _userNotes;
    private readonly INotificationService _notifications;
    private readonly AccessVM _access;
    private readonly Interaction<MessageBoxVM, Result> _showMessageBox;
    private readonly Interaction<EditProfileWindowVM, RxVoid> _showEditProfile;
    private readonly Interaction<UserProfileWindowVM, RxVoid> _showUserProfile;
    private readonly Interaction<AccountSecurityVM, RxVoid> _showAccountSecurity;

    /// <param name="session">The connected coordinator session; the commands run only while there is one.</param>
    /// <param name="isConnected">Whether the commands that open something can run.</param>
    public UserActions(Func<ICoordinatorSession?> session, Func<UserModel?> currentUser, IObservable<bool> isConnected,
        IAvatarService avatars, INotificationService notifications, AccessVM access,
        Interaction<MessageBoxVM, Result> showMessageBox,
        Interaction<EditProfileWindowVM, RxVoid> showEditProfile,
        Interaction<UserProfileWindowVM, RxVoid> showUserProfile,
        Interaction<AccountSecurityVM, RxVoid> showAccountSecurity, IUserNotesRepository userNotes)
    {
        _session = session;
        Relations = new RelationActions(session, async box => await showMessageBox.Handle(box));
        _currentUser = currentUser;
        _avatars = avatars;
        _userNotes = userNotes;
        _notifications = notifications;
        _access = access;
        _showMessageBox = showMessageBox;
        _showEditProfile = showEditProfile;
        _showUserProfile = showUserProfile;
        _showAccountSecurity = showAccountSecurity;

        EditProfileCommand = ReactiveCommand.CreateFromTask(EditProfile, isConnected);
        ViewProfileCommand = ReactiveCommand.CreateFromTask<int>(ViewProfile, isConnected);
        OpenDirectChatCommand = ReactiveCommand.CreateFromTask<int>(async userId =>
        {
            if (userId != _currentUser()?.Id && OpenDirectChat != null && await Session.GetUser(userId) is { } user)
                await OpenDirectChat(user);
        }, isConnected);
        SetStatusCommand = ReactiveCommand.CreateFromTask<UserStatus>(SetStatus, isConnected);
        KickPeerCommand = ReactiveCommand.CreateFromTask<(int SessionId, int UserId)>(KickPeer, isConnected);
        MovePeerCommand = ReactiveCommand.CreateFromTask<(int SessionId, int UserId, int TargetSessionId)>(MovePeer,
            isConnected);
        BanUserCommand = ReactiveCommand.CreateFromTask<(int UserId, string Name)>(BanUser, isConnected);
        UnbanUserCommand = ReactiveCommand.CreateFromTask<int>(UnbanUser, isConnected);
        AdmitPeerCommand = ReactiveCommand.CreateFromTask<(int SessionId, int UserId, bool IsApproved)>(AdmitPeer,
            isConnected);
        PokePeerCommand = ReactiveCommand.CreateFromTask<(int SessionId, int UserId, string? Message)>(PokePeer,
            isConnected);

        _changeUsernameCommand = ReactiveCommand.CreateFromTask<string, RequestResult>(
            name => Session.ChangeUsername(name));
        _changeUserUsernameCommand = ReactiveCommand.CreateFromTask<(int UserId, string Username), RequestResult>(
            change => Session.ChangeUsername(change.UserId, change.Username));
        _setAvatarCommand = ReactiveCommand.CreateFromTask<PreparedAvatar, (RequestResult Result, string? AvatarUrl)>(
            async avatar =>
            {
                var (result, user) = await Session.SetAvatar(avatar.Encoded, avatar.MimeType);
                return (result, user?.AvatarUrl);
            });
        ManageSecurityCommand = ReactiveCommand.CreateFromTask(ManageSecurity, isConnected);
        _resetAvatarCommand = ReactiveCommand.CreateFromTask<int, RequestResult>(
            userId => Session.ResetAvatar(userId));
        _setUserRoleCommand = ReactiveCommand.CreateFromTask<(int UserId, int RoleId, bool Has), RequestResult<IReadOnlyList<int>>>(
                change => Session.SetUserRole(change.UserId, change.RoleId, change.Has));
    }

    private ICoordinatorSession Session => _session() ?? throw new InvalidOperationException("Not connected");

    private async Task EditProfile()
    {
        var user = _currentUser();
        using var vm = new EditProfileWindowVM(user?.Username ?? string.Empty, user?.Id, user?.AvatarUrl, _avatars,
            _changeUsernameCommand, _setAvatarCommand, _resetAvatarCommand);
        await _showEditProfile.Handle(vm);
    }

    private async Task ViewProfile(int userId)
    {
        var session = Session;
        var coordinatorInstanceId = session.CoordinatorModel?.Id;
        if (string.IsNullOrWhiteSpace(coordinatorInstanceId))
            return;

        var user = await session.GetUser(userId);

        if (user == null)
        {
            await _showMessageBox.Handle(new MessageBoxVM(Icon.Warning, Buttons.Ok,
                Strings.Get("main.profile.userNotReturned"), Strings.Get("main.profile.title")));
            return;
        }

        using var vm = new UserProfileWindowVM(user, user.Id == _currentUser()?.Id, _avatars, _changeUserUsernameCommand,
            _setAvatarCommand, _resetAvatarCommand, _access.Permissions, _setUserRoleCommand,
            _userNotes, coordinatorInstanceId)
        {
            DirectChat = FindDirectChat?.Invoke(user.Id), Relations = Relations,
            Report = session.HasReports && ReportUser is { } report ? () => report(ReportTarget.From(user)) : null
        };
        await vm.Note.LoadCommand.Execute();
        await _showUserProfile.Handle(vm);
        if (vm.WantsCall && CallUser != null) await CallUser(user);
        else if (vm.WantsDirectChat && OpenDirectChat != null) await OpenDirectChat(user);
    }

    /// <summary>What the account security dialog does with the recovery phrase and a logout; set by the main window.</summary>
    public AccountSecurityHooks? SecurityHooks { get; set; }

    // What the user logs in with; loaded as the dialog opens
    private Task ManageSecurity() => ManageSecurity(null);

    /// <summary>Opens the account security dialog on the approval of the new device that shows the code.</summary>
    public Task ApproveDeviceLink(string code) => ManageSecurity(code);

    private async Task ManageSecurity(string? linkCode)
    {
        var hooks = SecurityHooks;
        var vm = new AccountSecurityVM(Session)
        {
            KeepRecoveryPhrase = hooks?.KeepRecoveryPhrase,
            ConfirmRecoveryPhraseSaved = hooks?.ConfirmRecoveryPhraseSaved,
            LoadRecoveryPhrase = hooks?.LoadRecoveryPhrase,
            LoggedOut = hooks?.LoggedOut
        };
        if (linkCode != null)
            vm.StartLink(linkCode);
        else
            vm.LoadCommand.Execute().Subscribe();
        await _showAccountSecurity.Handle(vm);
    }

    // The card follows the current user, which the server sends back once the status is set
    private async Task SetStatus(UserStatus status)
    {
        var result = await Session.SetStatus(status);

        // A rejection is reported on its own
        if (result.IsSuccess || result.IsRejected)
            return;

        _notifications.Show(NotificationType.Error, Strings.Get("profile.status.failed"),
            Strings.Format("profile.status.failed.text", ("code", (int?)result.Error)));
    }

    private async Task KickPeer((int SessionId, int UserId) target)
    {
        var result = await Session.KickFromHybridSession(target.SessionId, target.UserId);

        // A rejection is reported on its own; a peer that is already gone needs no word
        if (result.IsSuccess || result.IsRejected || result.Error == ErrorCode.PeerNotFound)
            return;

        _notifications.Show(NotificationType.Error, Strings.Get("peer.kick.failed.title"),
            Strings.Format("peer.kick.failed.text", ("code", (int?)result.Error)));
    }

    private async Task MovePeer((int SessionId, int UserId, int TargetSessionId) move)
    {
        var result = await Session.MoveHybridSessionPeer(move.SessionId, move.UserId, move.TargetSessionId);

        // A rejection is reported on its own; a peer that is already gone needs no word
        if (result.IsSuccess || result.IsRejected || result.Error == ErrorCode.PeerNotFound)
            return;

        _notifications.Show(NotificationType.Error, Strings.Get("peer.move.failed.title"),
            Strings.Format("peer.kick.failed.text", ("code", (int?)result.Error)));
    }

    private async Task PokePeer((int SessionId, int UserId, string? Message) target)
    {
        var result = await Session.PokeInHybridSession(target.SessionId, target.UserId, target.Message);

        // A rejection is reported on its own; a peer that is already gone needs no word
        if (result.IsSuccess || result.IsRejected || result.Error == ErrorCode.PeerNotFound)
            return;

        _notifications.Show(NotificationType.Error, Strings.Get("peer.poke.failed.title"),
            Strings.Format("peer.poke.failed.text", ("code", (int?)result.Error)));
    }

    // The user leaves its sessions and the coordinator with the ban, as from the server settings
    private async Task BanUser((int UserId, string Name) target)
    {
        var form = new BanFormVM();
        if (await _showMessageBox.Handle(new MessageBoxVM(Icon.Warning, Buttons.YesNo,
                Strings.Format("serverSettings.users.ban.question", ("name", target.Name)),
                Strings.Get("serverSettings.users.ban.title"), form)) != Result.Yes)
            return;

        var result = await Session.BanUser(target.UserId, form.Kind, form.Reason, form.ExpiresAt, form.Address);

        // A rejection is reported on its own
        if (result.IsSuccess || result.IsRejected)
            return;

        _notifications.Show(NotificationType.Error, Strings.Get("peer.ban.failed.title"),
            Strings.Format("peer.kick.failed.text", ("code", (int?)result.Error)));
    }

    private async Task UnbanUser(int userId)
    {
        var result = await Session.UnbanUser(userId);
        if (result.IsSuccess || result.IsRejected)
            return;

        _notifications.Show(NotificationType.Error, Strings.Get("serverSettings.users.action.unban"),
            Strings.Format("serverSettings.users.error.failed", ("reason", result)));
    }

    private async Task AdmitPeer((int SessionId, int UserId, bool IsApproved) target)
    {
        // A peer that is gone, or was decided on by someone else meanwhile, needs no word
        var code = target.IsApproved
            ? await Session.ApproveInHybridSession(target.SessionId, target.UserId) switch
            {
                { IsSuccess: true } or { Error: ErrorCode.PeerNotFound } => (int?)null,
                var result => (int?)result.Error
            }
            : await Session.RejectInHybridSession(target.SessionId, target.UserId) switch
            {
                { IsSuccess: true } or { Error: ErrorCode.PeerNotFound }
                    or { Error: ErrorCode.AlreadyApproved } => (int?)null,
                var result => (int?)result.Error
            };
        if (code is not { } failure)
            return;

        _notifications.Show(NotificationType.Error, Strings.Get("peer.approve.failed"),
            Strings.Format("peer.kick.failed.text", ("code", failure)));
    }
}

/// <summary>What the account security dialog needs of the saved account of the current user.</summary>
public sealed record AccountSecurityHooks(
    Func<string, Task> KeepRecoveryPhrase,
    Func<bool, Task> ConfirmRecoveryPhraseSaved,
    Func<Task<string?>> LoadRecoveryPhrase,
    Func<Task> LoggedOut);
