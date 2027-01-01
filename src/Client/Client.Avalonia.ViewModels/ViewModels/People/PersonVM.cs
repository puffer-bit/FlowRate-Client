using System;
using System.Threading.Tasks;
using Client.Avalonia.Localization;
using Client.Core.Users;
using Client.ViewModels.Profile;
using ReactiveUI;
using Shared.Enums.User;

namespace Client.ViewModels.People;

/// <summary>The title of a group of people in a list: "Online", "Other users".</summary>
public sealed class PersonGroupVM(string titleKey) : ReactiveObject
{
    public string TitleKey { get; } = titleKey;

    /// <summary>How many people stand under the title; null where the number says nothing.</summary>
    public int? Count
    {
        get;
        set
        {
            this.RaiseAndSetIfChanged(ref field, value);
            this.RaisePropertyChanged(nameof(Title));
        }
    }

    public string Title => Count is { } count ? $"{Strings.Get(TitleKey)} — {count}" : Strings.Get(TitleKey);

    public void UpdateTexts() => this.RaisePropertyChanged(nameof(Title));
}

/// <summary>
/// A user of the server in a list of people: among the contacts, or among those a chat can be created with.
/// </summary>
public sealed class PersonVM(UserModel user, RelationActions? relations = null) : ReactiveObject
{
    public int UserId { get; } = user.Id;

    public UserModel User
    {
        get;
        set
        {
            if (ReferenceEquals(field, value))
                return;
            field = value;
            RaiseAll();
        }
    } = user;

    public string Name => IsDeleted ? Strings.Get("chat.deletedUser") : User.DisplayName ?? User.Username;
    public string? AvatarUrl => User.AvatarUrl;
    public UserKind Kind => User.Kind;
    public bool IsMobile => User.IsMobile;

    /// <summary>Null for a deleted user, who has no status to show.</summary>
    public UserStatus? Status => IsDeleted ? null : User.Status;

    /// <summary>A member of a group who was deleted from the server and is kept until the owner removes them.</summary>
    public bool IsDeleted { get; init; }

    public bool IsContact
    {
        get;
        set
        {
            this.RaiseAndSetIfChanged(ref field, value);
            RaiseAll();
        }
    }

    public bool IsBlocked
    {
        get;
        set
        {
            this.RaiseAndSetIfChanged(ref field, value);
            RaiseAll();
        }
    }

    public string StatusText => IsBlocked ? Strings.Get("people.blocked")
        : IsDeleted ? string.Empty
        : UserStatusText.Of(User.Status);

    // The menu of a person among the contacts
    public bool CanWrite => !IsBlocked;
    public bool CanAddContact => relations?.CanAddContact(UserId) == true;
    public bool CanRemoveContact => relations?.CanRemoveContact(UserId) == true;
    public bool CanBlock => relations?.CanBlock(UserId) == true;
    public bool CanUnblock => relations?.CanUnblock(UserId) == true;

    public Task AddContact() => relations?.AddContact(UserId) ?? Task.CompletedTask;
    public Task RemoveContact() => relations?.RemoveContact(UserId) ?? Task.CompletedTask;
    public Task Block() => relations?.Block(UserId, Name) ?? Task.CompletedTask;
    public Task Unblock() => relations?.Unblock(UserId) ?? Task.CompletedTask;

    // Picking members of a group

    /// <summary>The user is among the picked members.</summary>
    public bool IsPicked { get; set => this.RaiseAndSetIfChanged(ref field, value); }

    /// <summary>Members are picked now, so a check stands at the end of the row.</summary>
    public bool ShowsCheck { get; set => this.RaiseAndSetIfChanged(ref field, value); }

    /// <summary>A click does something: a blocked user can't be picked, nor one over the limit of a group.</summary>
    public bool CanPick { get; set => this.RaiseAndSetIfChanged(ref field, value); } = true;

    /// <summary>The owner of the group that is edited.</summary>
    public bool IsOwner
    {
        get;
        set
        {
            this.RaiseAndSetIfChanged(ref field, value);
            this.RaisePropertyChanged(nameof(MemberText));
        }
    }

    /// <summary>The group being edited can be given to this member.</summary>
    public bool CanBecomeOwner { get; set => this.RaiseAndSetIfChanged(ref field, value); }

    public bool CanRemove { get; set => this.RaiseAndSetIfChanged(ref field, value); } = true;

    /// <summary>What stands under the name in the list of members.</summary>
    public string MemberText => IsOwner ? Strings.Get("privateChats.owner") : StatusText;

    public void RaiseAll() => this.RaisePropertyChanged(string.Empty);
}
