using System;
using System.Collections.Generic;
using System.Linq;
using Client.Application.Coordinator;
using Client.Application.Sessions.Hybrid;
using Client.Application.Sounds;
using Client.Core.Coordinator;
using Client.Core.Media;
using Client.ViewModels.Sessions.Hybrid.Events;
using Client.ViewModels.Sessions.List;
using Microsoft.Extensions.Logging;
using ReactiveUI;
using Shared.Enums;
using RxVoid = ReactiveUI.Primitives.RxVoid;

namespace Client.ViewModels.Sessions.Hybrid;

/// <summary>
/// Who is in the session: the list of participants, whether we've been let in, and what our roles allow.
/// Our own leaving (kicked, moved, rejected) is handled by <see cref="HybridLifecycleVM"/>.
/// </summary>
public sealed partial class HybridPeersVM : ReactiveObject
{
    private readonly HybridSessionContext _context;
    private readonly ICoordinatorSession _coordinator;
    private readonly HybridSessionConnection _connection;
    private readonly ISoundService _sounds;
    private readonly HybridSessionBus _bus;
    private readonly ILogger? _logger;

    // Moved here by someone else and listed already, but their clients have not joined yet
    private readonly HashSet<int> _awaitedPeers = [];

    public HybridSessionParticipantsListVM List { get; }

    /// <summary>
    /// The peers of the session as the sessions list shows them, so the side panel has the same rows and menus.
    /// Set from outside, by whoever opened the session.
    /// </summary>
    public HybridSessionVM? PeerList
    {
        get;
        set => this.RaiseAndSetIfChanged(ref field, value);
    }

    /// <summary>Our own voice is heard by the session right now.</summary>
    public bool IsSpeaking
    {
        get;
        private set => this.RaiseAndSetIfChanged(ref field, value);
    }

    public HybridPeersVM(HybridSessionContext context, ICoordinatorSession coordinator, HybridSessionConnection connection,
        ISoundService sounds, HybridSessionBus bus, ILogger? logger,
        ReactiveCommand<(int SessionId, int UserId), RxVoid> kickPeerCommand,
        ReactiveCommand<(int SessionId, int UserId, bool IsApproved), RxVoid> admitPeerCommand)
    {
        _context = context;
        _coordinator = coordinator;
        _connection = connection;
        _sounds = sounds;
        _bus = bus;
        _logger = logger;

        List = new HybridSessionParticipantsListVM(context.CurrentUserId,
            userId => kickPeerCommand.Execute((context.Model.Id, userId)).Subscribe(),
            userId => admitPeerCommand.Execute((context.Model.Id, userId, true)).Subscribe(),
            userId => admitPeerCommand.Execute((context.Model.Id, userId, false)).Subscribe())
        {
            IsBlocked = IsBlocked
        };

        // A guess until the server tells us our own state when we join
        context.IsAdmitted = !context.Model.IsApprovalRequested
                             || coordinator.Permissions.CanInSession(Permission.ApproveMembers);
        ApplyAccess(coordinator.Permissions);
    }

    public string ResolveDisplayedName(int userId) =>
        List.Participants.FirstOrDefault(participant => participant.PeerData.UserId == userId)
            ?.DisplayedName ?? userId.ToString();

    /// <summary>The current user blocked them: nothing of theirs is shown or heard here.</summary>
    public bool IsBlocked(int userId) => _coordinator.IsBlocked(userId);

    public string? ResolveAvatarUrl(int userId) =>
        List.Participants.FirstOrDefault(participant => participant.PeerData.UserId == userId)
            ?.UserData?.AvatarUrl;

    /// <summary>How many of the others have a device that can't play the codec, among those that reported it.</summary>
    public int CountCannotDecode(VideoCodec codec) => List.Participants
        .Count(participant => !participant.IsCurrentUser && participant.PeerData.CannotDecode(codec.ToProtocol()));

    /// <summary>The owner of the call changed, which changes who may do what in the side panel.</summary>
    public void RefreshCallOwner()
    {
        if (PeerList == null)
            return;

        PeerList.Model = _context.Model;
        PeerList.ApplyAccess(_coordinator.Permissions);
    }

    private void ApplyAccess(CoordinatorPermissions permissions)
    {
        var model = _context.Model;

        // In a chat call everyone can speak, send video and share their screen, whatever their server roles
        var granted = model.CallId.HasValue
            ? Permission.ViewSessions | Permission.JoinSessions | Permission.Speak | Permission.ShareVideo
              | Permission.PokeMembers
            : permissions.InSession(model);

        // HybridVoiceVM mutes the microphone when this turns false
        _context.CanSpeak = granted.HasFlag(Permission.Speak);
        _context.CanShareVideo = granted.HasFlag(Permission.ShareVideo);
        List.ApplyAccess(permissions, model);
    }

    // The connection starts our media once the host lets us in
    private void UpdateAdmission(HybridSessionPeerState state) =>
        _context.IsAdmitted = state != HybridSessionPeerState.WaitingForApprove;
}
