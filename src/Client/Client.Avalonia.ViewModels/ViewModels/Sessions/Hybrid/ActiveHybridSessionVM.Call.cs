using System;
using System.Collections.ObjectModel;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Client.Core.Sessions;
using Client.Services;
using Client.ViewModels.Sessions.List;
using ReactiveUI;
using Shared.Enums;
using Shared.Models.DataTransferObjects;

namespace Client.ViewModels.Sessions.Hybrid;

public partial class ActiveHybridSessionVM
{
    /// <summary>
    /// The peers of the session as the sessions list shows them, so the panel has the same rows and menus.
    /// </summary>
    public HybridSessionVM? PeerList
    {
        get;
        set => this.RaiseAndSetIfChanged(ref field, value);
    }

    /// <summary>The members of the chat who are not in its call, with a way to ring them again.</summary>
    public ObservableCollection<CallMemberVM> CallMembers { get; } = new();

    public bool HasCallMembers
    {
        get;
        private set => this.RaiseAndSetIfChanged(ref field, value);
    }

    /// <summary>The call is running, but nobody else has joined yet.</summary>
    public bool IsWaitingForMembers
    {
        get;
        private set => this.RaiseAndSetIfChanged(ref field, value);
    }

    /// <summary>Takes a member out of the group whose call this is: chat ID, user ID and name.</summary>
    public Func<int, int, string, Task>? RemoveFromGroup { get; set; }

    /// <summary>Shows the state of the chat call this session carries. Called on the UI thread.</summary>
    public void ApplyCall(ChatCallDTO call, ChatSessionModel? chat)
    {
        if (Model.CallId != call.CallId || IsClosed)
            return;
        var currentUserId = _coordinatorSession.GetCurrentUser().Id;
        var ownerId = chat is { Kind: ChatKind.Group } ? chat.OwnerUserId : null;
        var ownerChanged = Model.CallOwnerUserId != ownerId;
        Model.CallStartedAt = call.StartedAt;
        Model.CallOwnerUserId = ownerId;
        IsWaitingForMembers = call.StartedAt == null;
        UpdateCallDuration();
        if (ownerChanged && PeerList != null)
        {
            PeerList.Model = Model;
            PeerList.ApplyAccess(_coordinatorSession.Permissions);
        }

        var states = call.Participants.ToDictionary(p => p.UserId, p => p.State);
        var outside = (chat?.MemberIds ?? []).Concat(states.Keys).Distinct()
            .Where(id => id != currentUserId && states.GetValueOrDefault(id, (ChatCallParticipantState)(-1))
                != ChatCallParticipantState.Joined)
            .ToHashSet();
        for (int index = CallMembers.Count - 1; index >= 0; index--)
            if (!outside.Contains(CallMembers[index].UserId))
                CallMembers.RemoveAt(index);
        var members = CallMembers.ToDictionary(m => m.UserId);
        var isOwner = ownerId == currentUserId;
        var added = new List<CallMemberVM>();
        foreach (var userId in outside)
        {
            if (!members.TryGetValue(userId, out var member))
            {
                member = new CallMemberVM(userId, RingMember, RemoveMemberFromGroup);
                CallMembers.Add(member);
                added.Add(member);
            }
            member.State = states.TryGetValue(userId, out var state) ? state : null;
            member.IsOwner = userId == ownerId;
            member.CanRemoveFromGroup = isOwner && RemoveFromGroup != null;
        }
        HasCallMembers = CallMembers.Count > 0;
        if (added.Count > 0)
            _ = LoadMembersAsync(added);
    }

    // The users of a large group are asked for at once, not each by itself
    private async Task LoadMembersAsync(IReadOnlyList<CallMemberVM> members)
    {
        var users = await _coordinatorSession.GetUsers(members.Select(m => m.UserId).ToArray());
        await UiThread.RunAsync(() =>
        {
            foreach (var member in members)
                if (users.TryGetValue(member.UserId, out var user))
                    member.UserData = user;
        });
    }

    private void RingMember(CallMemberVM member)
    {
        if (Model.CallId is { } callId)
            _ = _coordinatorSession.ChangeChatCall(Model.Id, callId, ChatCallAction.Ring, member.UserId);
    }

    /// <summary>Rings every member not in the call.</summary>
    public void RingEveryone()
    {
        if (Model.CallId is { } callId)
            _ = _coordinatorSession.ChangeChatCall(Model.Id, callId, ChatCallAction.Ring);
    }

    private void RemoveMemberFromGroup(CallMemberVM member) =>
        _ = RemoveFromGroup?.Invoke(Model.Id, member.UserId, member.DisplayedName);
}
