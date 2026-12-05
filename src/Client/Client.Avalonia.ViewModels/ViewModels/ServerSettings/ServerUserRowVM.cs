using System.Collections.Generic;
using Client.Avalonia.Localization;
using Client.Core.Coordinator;
using Client.Core.Users;
using ReactiveUI;
using Shared.Enums.User;

using RxVoid = ReactiveUI.Primitives.RxVoid;

namespace Client.ViewModels.ServerSettings;

/// <summary>A user in the list of the users tab, with the commands of the tab for its menu.</summary>
public sealed class ServerUserRowVM(UserModel user, IReadOnlyList<RoleModel> roles, string? banDetails, bool isSelf,
    bool canEditProfile, bool canModerate, ServerUsersTabVM tab)
{
    // The menu opens in a popup, out of reach of the tab; each command takes the row
    public ReactiveCommand<ServerUserRowVM, RxVoid> EditProfileCommand => tab.EditProfileCommand;
    public ReactiveCommand<ServerUserRowVM, RxVoid> ToggleFreezeCommand => tab.ToggleFreezeCommand;
    public ReactiveCommand<ServerUserRowVM, RxVoid> ToggleBanCommand => tab.ToggleBanCommand;
    public ReactiveCommand<ServerUserRowVM, RxVoid> DeleteCommand => tab.DeleteCommand;

    public UserModel User { get; } = user;
    public string Username => User.Username;
    public string? AvatarUrl => User.AvatarUrl;
    public UserStatus Status => User.Status;
    public bool IsMobile => User.IsMobile;
    public UserKind Kind => User.Kind;
    /// <summary>Banned by account, or by IP for this user.</summary>
    public bool IsBanned => User.State == UserState.Banned || BanDetails != null;

    /// <summary>What the bans made for the user are, for users who may ban; null when there are none.</summary>
    public string? BanDetails { get; } = banDetails;
    public bool IsFrozen => User.State == UserState.Suspended;

    /// <summary>Frozen, and until when when the freeze ends by itself.</summary>
    public string FrozenDetails => User.FrozenUntil is { } until
        ? Strings.Format("serverSettings.users.frozenUntil", ("time", until.ToLocalTime().ToString("g")))
        : Strings.Get("serverSettings.users.frozen");

    /// <summary>Highest first, without the everyone role.</summary>
    public IReadOnlyList<RoleModel> Roles { get; } = roles;

    /// <summary>The current user; nothing can be done to them here.</summary>
    public bool IsSelf { get; } = isSelf;

    public bool CanEditProfile { get; } = canEditProfile;

    /// <summary>The user can be frozen, banned and deleted, and brought back.</summary>
    public bool CanModerate { get; } = canModerate;

    public bool CanFreeze => CanModerate && !IsFrozen;
    public bool CanUnfreeze => CanModerate && IsFrozen;
    public bool CanBan => CanModerate && !IsBanned;
    public bool CanUnban => CanModerate && IsBanned;

    /// <summary>The menu has something in it.</summary>
    public bool HasActions => CanEditProfile || CanModerate;
}
