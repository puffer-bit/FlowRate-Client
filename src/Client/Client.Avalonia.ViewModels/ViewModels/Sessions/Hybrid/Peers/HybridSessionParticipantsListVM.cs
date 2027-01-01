using System;
using System.Collections.ObjectModel;
using System.Linq;
using Client.Core.Coordinator;
using Client.Core.Sessions;
using Client.Core.Sessions.Hybrid;
using Client.Core.Users;
using ReactiveUI;
using Shared.Enums;

using RxVoid = ReactiveUI.Primitives.RxVoid;

namespace Client.ViewModels.Sessions.Hybrid;

public sealed class HybridSessionParticipantsListVM : ReactiveObject
{
    private readonly int _currentUserId;
    private readonly Action<int> _kickPeer;
    private readonly Action<int> _approvePeer;
    private readonly Action<int> _rejectPeer;

    // What the current user may do and whether they host the session, as of the last ApplyAccess
    private CoordinatorPermissions _permissions = CoordinatorPermissions.None;
    private SessionModel? _session;

    // UI Collections
    public ObservableCollection<HybridSessionParticipantVM> Participants { get; set; } = new();

    // UI Commands
    public ReactiveCommand<HybridSessionParticipantVM, RxVoid> ApproveParticipant { get; }
    public ReactiveCommand<HybridSessionParticipantVM, RxVoid> RejectParticipant { get; }
    public ReactiveCommand<HybridSessionParticipantVM, RxVoid> KickParticipant { get; }

    /// <param name="kickPeer">Removes the user with the given id from the session.</param>
    /// <param name="approvePeer">Lets the user with the given id, who waits for it, into the session.</param>
    /// <param name="rejectPeer">Turns away the user with the given id, who waits to be let in.</param>
    public HybridSessionParticipantsListVM(int currentUserId, Action<int> kickPeer, Action<int> approvePeer,
        Action<int> rejectPeer)
    {
        _currentUserId = currentUserId;
        _kickPeer = kickPeer;
        _approvePeer = approvePeer;
        _rejectPeer = rejectPeer;
        KickParticipant = ReactiveCommand.Create<HybridSessionParticipantVM>(Kick);
        ApproveParticipant = ReactiveCommand.Create<HybridSessionParticipantVM>(Approve);
        RejectParticipant = ReactiveCommand.Create<HybridSessionParticipantVM>(Reject);
    }

    /// <summary>Tells who is blocked by the current user.</summary>
    public Func<int, bool>? IsBlocked { get; init; }

    public void RefreshBlocked()
    {
        foreach (var participant in Participants)
            participant.IsBlocked = IsBlocked?.Invoke(participant.PeerData.UserId) == true;
    }

    public void AddPeerToSession(PeerModel peerModel)
    {
        var peer = Participants.FirstOrDefault(p => p.PeerData.UserId == peerModel.UserId);
        if (peer != null)
        {
            peer.UpdatePeerModel(peerModel);
            ApplyAccess(peer);
            return;
        }

        var added = new HybridSessionParticipantVM(peerModel, peerModel.UserId == _currentUserId)
        {
            IsBlocked = IsBlocked?.Invoke(peerModel.UserId) == true
        };
        ApplyAccess(added);
        Participants.Add(added);
    }

    /// <summary>
    /// Shows what the current user may do to the participants, after their roles. Called again whenever they change.
    /// </summary>
    public void ApplyAccess(CoordinatorPermissions permissions, SessionModel? session = null)
    {
        _permissions = permissions;
        _session = session;

        foreach (var participant in Participants)
            ApplyAccess(participant);
    }

    public void RemovePeerFromSession(int userId)
    {
        var peer = Participants.FirstOrDefault(p => p.PeerData.UserId == userId);
        if (peer == null)
            return;

        Participants.Remove(peer);
    }

    /// <summary>
    /// Attaches the user data to the peer of that user. Matched by user id, since the server reuses
    /// peer ids once a peer leaves.
    /// </summary>
    public void UpdateUserModel(int userId, UserModel? userModel)
    {
        var peer = Participants.FirstOrDefault(p => p.PeerData.UserId == userId);
        if (peer == null)
            return;

        peer.UpdateUserModel(userModel);
        // Their roles may have changed with them
        ApplyAccess(peer);
    }

    public void UpdateSpeaking(int userId, bool isSpeaking)
    {
        var peer = Participants.FirstOrDefault(p => p.PeerData.UserId == userId);

        if (peer != null)
            peer.IsSpeaking = isSpeaking;
    }

    public void UpdateMicrophoneMuted(int userId, bool isMuted) =>
        Participants.FirstOrDefault(p => p.PeerData.UserId == userId)?.UpdateMicrophoneMuted(isMuted);

    public void UpdateScreenShare(int userId, bool isSharing)
    {
        var peer = Participants.FirstOrDefault(p => p.PeerData.UserId == userId);

        if (peer != null)
            peer.IsSharingScreen = isSharing;
    }

    public void UpdatePeerStatus(int userId, HybridSessionPeerState newState)
    {
        var peer = Participants.FirstOrDefault(p => p.PeerData.UserId == userId);

        if (peer == null)
            return;

        peer.UpdatePeerStatus(newState);
        // Being let in ends the decision
        ApplyAccess(peer);
    }

    private void ApplyAccess(HybridSessionParticipantVM participant)
    {
        if (_session is Client.Core.Sessions.Hybrid.HybridSessionModel { CallId: not null })
        {
            participant.IsVoiceForbidden = false;
            participant.CanKick = false;
            participant.CanApprove = false;
            return;
        }
        participant.IsVoiceForbidden = _session != null
            && (participant.IsCurrentUser || participant.UserData != null)
            && !_permissions.InSession(_session,
                    participant.IsCurrentUser ? _permissions.RoleIds : participant.UserData!.RoleIds)
                .HasFlag(Permission.Speak);
        participant.CanKick = !participant.IsCurrentUser
                              && _permissions.CanInSessionOn(Permission.KickMembers,
                                  participant.UserData?.RoleIds ?? []);
        participant.CanApprove = !participant.IsCurrentUser && participant.IsWaiting
                                 && _permissions.CanInSession(Permission.ApproveMembers);
    }

    private void Kick(HybridSessionParticipantVM participant)
    {
        if (participant.CanKick)
            _kickPeer(participant.PeerData.UserId);
    }

    private void Approve(HybridSessionParticipantVM participant)
    {
        if (participant.CanApprove)
            _approvePeer(participant.PeerData.UserId);
    }

    private void Reject(HybridSessionParticipantVM participant)
    {
        if (participant.CanApprove)
            _rejectPeer(participant.PeerData.UserId);
    }
}
