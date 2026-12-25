using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Reactive.Disposables;
using System.Threading.Tasks;
using Avalonia.Threading;
using Client.Application.Coordinator;
using Client.Avalonia.Localization;
using Client.Core.Sessions;
using Client.Services;
using ReactiveUI;
using Shared.Enums;
using Shared.Models.DataTransferObjects;

namespace Client.ViewModels.Sessions.Hybrid;

/// <summary>What the status bar shows for a running chat call: waiting for the others, or how long it has run.</summary>
public static class CallStatusText
{
    /// <returns>Null when there's nothing to show: no call, or no transport yet.</returns>
    public static string? Format(bool isTransportConnected, bool isCall, DateTimeOffset? startedAt, DateTimeOffset now)
    {
        if (!isTransportConnected || !isCall)
            return null;

        if (startedAt is not { } started)
            return Strings.Get("calls.waiting");

        var elapsed = now - started;
        if (elapsed < TimeSpan.Zero)
            elapsed = TimeSpan.Zero;

        return elapsed.ToString(elapsed.TotalHours >= 1 ? @"h\:mm\:ss" : @"mm\:ss");
    }
}

/// <summary>
/// The chat call this session carries, if any: how long it has run, and the members of the chat who aren't in it,
/// with a way to ring them again. Not on the bus: the main window hands in the call's state through <see cref="Apply"/>.
/// </summary>
public sealed class HybridCallVM : ReactiveObject, IDisposable
{
    private readonly HybridSessionContext _context;
    private readonly ICoordinatorSession _coordinator;
    private readonly HybridPeersVM _peers;
    private readonly TimeProvider _time;
    private readonly DispatcherTimer? _durationTimer;
    private readonly CompositeDisposable _disposables = new();

    /// <summary>The members of the chat who aren't in its call.</summary>
    public ObservableCollection<CallMemberVM> Members { get; } = new();

    /// <summary>
    /// How long the call has been going, shown in place of the short connection state; null outside a call
    /// and before the call has a start time.
    /// </summary>
    public string? StatusText
    {
        get;
        private set => this.RaiseAndSetIfChanged(ref field, value);
    }

    public bool HasMembers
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

    public HybridCallVM(HybridSessionContext context, ICoordinatorSession coordinator,
        HybridPeersVM peers, TimeProvider? time = null)
    {
        _context = context;
        _coordinator = coordinator;
        _peers = peers;
        _time = time ?? TimeProvider.System;

        if (context.Model.CallId == null)
            return;

        _durationTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _durationTimer.Tick += (_, _) => UpdateDuration();
        _durationTimer.Start();
        _disposables.Add(context.WatchProperty(nameof(HybridSessionContext.IsTransportConnected), c => c.IsTransportConnected).Subscribe(_ => UpdateDuration()));
    }

    /// <summary>Shows the state of the call. UI thread.</summary>
    public void Apply(ChatCallDTO call, ChatSessionModel? chat)
    {
        var model = _context.Model;
        if (model.CallId != call.CallId || _context.IsClosed)
            return;

        var currentUserId = _context.CurrentUserId;
        var ownerId = chat is { Kind: ChatKind.Group } ? chat.OwnerUserId : null;
        var isOwnerChanged = model.CallOwnerUserId != ownerId;

        model.CallStartedAt = call.StartedAt;
        model.CallOwnerUserId = ownerId;
        IsWaitingForMembers = call.StartedAt == null;
        UpdateDuration();

        if (isOwnerChanged)
            _peers.RefreshCallOwner();

        var states = call.Participants.ToDictionary(p => p.UserId, p => p.State);
        var outside = (chat?.MemberIds ?? []).Concat(states.Keys).Distinct()
            .Where(id => id != currentUserId && states.GetValueOrDefault(id, (ChatCallParticipantState)(-1))
                != ChatCallParticipantState.Joined)
            .ToHashSet();

        for (var index = Members.Count - 1; index >= 0; index--)
            if (!outside.Contains(Members[index].UserId))
                Members.RemoveAt(index);

        var members = Members.ToDictionary(m => m.UserId);
        var isOwner = ownerId == currentUserId;
        var added = new List<CallMemberVM>();

        foreach (var userId in outside)
        {
            if (!members.TryGetValue(userId, out var member))
            {
                member = new CallMemberVM(userId, Ring, RemoveMemberFromGroup);
                Members.Add(member);
                added.Add(member);
            }

            member.State = states.TryGetValue(userId, out var state) ? state : null;
            member.IsOwner = userId == ownerId;
            member.CanRemoveFromGroup = isOwner && RemoveFromGroup != null;
        }

        HasMembers = Members.Count > 0;

        if (added.Count > 0)
            _ = LoadMembersAsync(added);
    }

    /// <summary>Rings every member who isn't in the call.</summary>
    public void RingEveryone()
    {
        if (_context.Model.CallId is { } callId)
            _ = _coordinator.ChangeChatCall(_context.Model.Id, callId, ChatCallAction.Ring);
    }

    public void Dispose()
    {
        _durationTimer?.Stop();
        _disposables.Dispose();
    }

    private void UpdateDuration()
    {
        var model = _context.Model;
        StatusText = CallStatusText.Format(_context.IsTransportConnected, model.CallId != null, model.CallStartedAt,
            _time.GetUtcNow());
    }

    // A large group's users are fetched in one request, not one by one
    private async Task LoadMembersAsync(IReadOnlyList<CallMemberVM> members)
    {
        var users = await _coordinator.GetUsers(members.Select(m => m.UserId).ToArray());
        await UiThread.RunAsync(() =>
        {
            foreach (var member in members)
                if (users.TryGetValue(member.UserId, out var user))
                    member.UserData = user;
        });
    }

    private void Ring(CallMemberVM member)
    {
        if (_context.Model.CallId is { } callId)
            _ = _coordinator.ChangeChatCall(_context.Model.Id, callId, ChatCallAction.Ring, member.UserId);
    }

    private void RemoveMemberFromGroup(CallMemberVM member) =>
        _ = RemoveFromGroup?.Invoke(_context.Model.Id, member.UserId, member.DisplayedName);
}
