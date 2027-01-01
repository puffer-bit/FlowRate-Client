using System;
using System.Linq;
using System.Reactive.Linq;
using System.Threading.Tasks;
using Client.Avalonia.Localization;
using Client.Core.Sessions;
using Client.Core.Users;
using Client.Services;
using Client.ViewModels.People;
using Client.ViewModels.Profile;
using ReactiveUI;
using Shared.Enums;
using Shared.Validation;

using RxVoid = ReactiveUI.Primitives.RxVoid;

namespace Client.ViewModels.Sessions.Create;

// The group itself: its picture, name and members, for a new one and for one that is edited
public sealed partial class CreateSessionWindowVM
{
    private (PreparedAvatar? Picked, bool Reset)? _savedAvatar;
    private bool _areMembersLoaded;

    private ChatSessionModel? EditedGroup => _options.EditedGroup;
    public bool IsEditingGroup => EditedGroup != null;

    /// <summary>May stay empty: the group is then called after its members.</summary>
    public string GroupName
    {
        get;
        set
        {
            this.RaiseAndSetIfChanged(ref field, value ?? string.Empty);
            GroupNameError = field.Trim().Length == 0 ? null : SessionRules.ValidateName(field);
            GeneralError = null;
            this.RaisePropertyChanged(nameof(ShownGroupName));
        }
    } = string.Empty;

    public string? GroupNameError { get; private set => this.RaiseAndSetIfChanged(ref field, value); }

    public string AutoName => GroupNames.FromMembers(PickedMembers.Where(member => !member.IsDeleted)
        .Select(member => member.Name).ToList());

    /// <summary>What the group will be called.</summary>
    public string ShownGroupName => GroupName.Trim() is { Length: > 0 } name ? name : AutoName;

    public string MembersText => $"{Strings.Get("privateChats.members")} — {PickedMembers.Count + 1}";

    /// <summary>The current user, who stands first among the members.</summary>
    public PersonVM CurrentMember => field ??= new PersonVM(_coordinatorSession.GetCurrentUser())
    {
        CanRemove = false,
        IsOwner = true
    };

    /// <summary>The picture of the group; null where pictures can't be picked.</summary>
    public AvatarPickerVM? AvatarPicker { get; private set; }

    /// <summary>The picture the group has now, until the user takes it off; a picked one is shown over it.</summary>
    public string? ShownAvatarUrl => IsAvatarReset ? null : EditedGroup?.AvatarUrl;

    /// <summary>The user took the current picture off; saving clears it.</summary>
    public bool IsAvatarReset
    {
        get;
        private set
        {
            this.RaiseAndSetIfChanged(ref field, value);
            this.RaisePropertyChanged(nameof(ShownAvatarUrl));
        }
    }

    /// <summary>Takes the picked image away first, and then the picture the group already has.</summary>
    public ReactiveCommand<RxVoid, RxVoid>? RemoveAvatarCommand { get; private set; }

    private bool CanSaveGroup => GroupNameError == null && ShownGroupName.Length > 0
        && (IsEditingGroup ? _areMembersLoaded : PickedMembers.Count > 0);

    private void InitializeGroup(IAvatarService? avatars)
    {
        if (EditedGroup is { } group)
            GroupName = group.Name;
        if (avatars == null)
            return;

        AvatarPicker = new AvatarPickerVM(avatars);
        var picked = AvatarPicker.WatchProperty(nameof(AvatarPickerVM.Avatar), picker => picker.Avatar);
        RemoveAvatarCommand = ReactiveCommand.Create(RemoveAvatar,
            this.WatchProperty(nameof(IsAvatarReset), vm => vm.IsAvatarReset)
                .CombineLatest(picked, (reset, image) => image != null || (!reset && EditedGroup?.AvatarUrl != null)));
        _disposables.Add(RemoveAvatarCommand);
        // A picked image replaces the reset
        _disposables.Add(picked.Where(image => image != null).Subscribe(_ => IsAvatarReset = false));
    }

    private void RemoveAvatar()
    {
        if (AvatarPicker?.Avatar != null)
            AvatarPicker.Clear();
        else
            IsAvatarReset = true;
    }

    private async Task LoadGroupMembersAsync()
    {
        if (EditedGroup is not { } group)
            return;

        var users = await _coordinatorSession.GetUsers(group.MemberIds);
        if (_disposed)
            return;

        foreach (var id in group.MemberIds.Where(id => id != CurrentMember.UserId))
            PickedMembers.Add(users.TryGetValue(id, out var user) ? _people.Get(user) : MissingMember(id));
        SetOwner(group.OwnerUserId);
        _areMembersLoaded = true;
        RaiseMembers();
        RefreshPeople();
    }

    // Deleted from the server, or the server did not tell who it is
    private PersonVM MissingMember(int userId) => new(new UserModel
    {
        Id = userId,
        CoordinatorInstanceId = _coordinatorSession.GetCurrentUser().CoordinatorInstanceId,
        Username = userId.ToString()
    })
    {
        IsDeleted = _coordinatorSession.IsUserDeleted(userId)
    };

    /// <summary>Hands the edited group over to a member; takes effect once it is saved.</summary>
    public void MakeOwner(PersonVM member) => SetOwner(member.UserId);

    /// <summary>Adding members to the group that is edited.</summary>
    public void AddMembers() => GoTo(CreateStep.Members);

    private void SetOwner(int? ownerId)
    {
        foreach (var member in PickedMembers.Prepend(CurrentMember))
        {
            member.IsOwner = member.UserId == ownerId;
            member.CanBecomeOwner = IsEditingGroup && !member.IsOwner && member is { IsDeleted: false, IsBlocked: false };
            // The owner stays; the current user leaves a group from its menu
            member.CanRemove = !member.IsOwner && member != CurrentMember;
        }
    }

    private async Task<bool> CreateGroupAsync()
    {
        // The group may be there already when only its picture was not taken
        if (CreatedSession == null)
        {
            var result = await _coordinatorSession.CreateConversation(new NewSessionModel(ShownGroupName,
                _coordinatorSession.GetCurrentUser().Id, new NewChatSessionOptions(Kind: ChatKind.Group,
                    MemberIds: PickedMembers.Select(member => member.UserId).ToArray())));
            if (!result.IsSuccess)
            {
                GeneralError = Strings.Format("createSession.chatNotCreated", ("reason", result.Result));
                return false;
            }

            CreatedSession = result.Value;
        }

        return await SaveAvatarAsync(CreatedSession!.Id);
    }

    private async Task<bool> SaveGroupAsync()
    {
        var group = EditedGroup!;
        // Before the group may change hands: only its owner sets the picture
        if (!await SaveAvatarAsync(group.Id))
            return false;

        var members = PickedMembers.Prepend(CurrentMember).ToList();
        var owner = members.FirstOrDefault(member => member.IsOwner) ?? CurrentMember;
        var result = await _coordinatorSession.ChangeGroup(group.Id, ShownGroupName,
            members.Select(member => member.UserId).ToArray(), owner.UserId);
        if (!result.IsSuccess)
            GeneralError = Strings.Format("privateChats.notSaved", ("reason", result));
        return result.IsSuccess;
    }

    /// <summary>Sends the picked picture or the reset; false when the server did not take it.</summary>
    private async Task<bool> SaveAvatarAsync(int groupId)
    {
        if (AvatarPicker == null || (AvatarPicker.Picked == null && !IsAvatarReset))
            return true;

        var change = (AvatarPicker.Picked, IsAvatarReset);
        // Saved already: a second try after a failed member change does not send it again
        if (_savedAvatar == change)
            return true;

        var result = await _coordinatorSession.SetGroupAvatar(groupId, change.Picked?.Encoded, change.Picked?.MimeType);
        AvatarPicker.ShowResult(result);
        if (!result.IsSuccess)
            return false;

        _savedAvatar = change;
        return true;
    }
}
