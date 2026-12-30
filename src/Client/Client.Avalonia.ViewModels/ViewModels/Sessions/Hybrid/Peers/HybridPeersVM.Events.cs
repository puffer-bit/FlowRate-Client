using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Client.Application.Events;
using Client.Application.Sounds;
using Client.Core.Coordinator;
using Client.ViewModels.Sessions.Hybrid.Events;
using Microsoft.Extensions.Logging;
using ReactiveUI;

namespace Client.ViewModels.Sessions.Hybrid;

// The session events this part reacts to. They arrive on the UI thread, in the order set by ActiveHybridSessionVM
public sealed partial class HybridPeersVM :
    IEventHandler<SessionJoinedEvent>, IEventHandler<PeerJoinedEvent>,
    IEventHandler<PeerLeftEvent>, IEventHandler<PeerStateChangedEvent>,
    IEventHandler<PeerMicrophoneMuteChangedEvent>, IEventHandler<SpeakingChangedEvent>,
    IEventHandler<UserUpdatedEvent>, IEventHandler<PermissionsChangedEvent>,
    IEventHandler<HybridSessionReconfiguredEvent>, IEventHandler<ParticipantsRestoredEvent>
{
    public ValueTask HandleAsync(SessionJoinedEvent evt, CancellationToken ct)
    {
        if (_context.IsClosed)
            return ValueTask.CompletedTask;

        // The connection loaded them as it joined
        var peers = _connection.Participants;

        foreach (var peer in peers)
        {
            List.AddPeerToSession(peer);
            if (peer.UserId == _context.CurrentUserId)
                UpdateAdmission(peer.State);
        }

        // The names come later on their own: the screens and our voice shouldn't wait for the server
        _ = LoadUsersAsync(peers.Select(peer => peer.UserId).ToList());
        return ValueTask.CompletedTask;
    }

    public async ValueTask HandleAsync(PeerJoinedEvent evt, CancellationToken ct)
    {
        var peer = evt.Peer;

        // Everyone is announced again after every rejoin, with the admission state the server kept
        if (peer.UserId != _context.CurrentUserId)
        {
            if (IsArrival(evt))
                _sounds.Play(SoundEvent.Join);
        }
        else
            UpdateAdmission(peer.State);

        List.AddPeerToSession(peer);
        List.UpdateUserModel(peer.UserId, await _coordinator.GetUser(peer.UserId));
    }

    // Kicks, moves and rejections arrive here too, since they are subclasses of PeerLeftEvent
    public ValueTask HandleAsync(PeerLeftEvent evt, CancellationToken ct)
    {
        if (evt.UserId == _context.CurrentUserId)
            return ValueTask.CompletedTask;

        _sounds.Play(evt is PeerKickedEvent or PeerRejectedEvent or PeerMovedOutEvent
            ? SoundEvent.UserKicked
            : SoundEvent.Leave);
        _awaitedPeers.Remove(evt.UserId);
        List.RemovePeerFromSession(evt.UserId);
        return ValueTask.CompletedTask;
    }

    /// <summary>
    /// Whether the peer has just come, and not only replaced its transport after a bad network: the server
    /// announces both the same way. A peer moved here from another session comes when its client joins.
    /// </summary>
    private bool IsArrival(PeerJoinedEvent evt)
    {
        var userId = evt.Peer.UserId;
        if (evt.MovedFromSessionId != null)
        {
            _awaitedPeers.Add(userId);
            return false;
        }

        return _awaitedPeers.Remove(userId)
               || List.Participants.All(participant => participant.PeerData.UserId != userId);
    }

    public ValueTask HandleAsync(PeerStateChangedEvent evt, CancellationToken ct)
    {
        List.UpdatePeerStatus(evt.UserId, evt.State, evt.IsReconnecting);
        if (evt.UserId == _context.CurrentUserId)
            UpdateAdmission(evt.State);
        return ValueTask.CompletedTask;
    }

    // Who came and left while the server was away is old news, so it plays no sounds
    public ValueTask HandleAsync(ParticipantsRestoredEvent evt, CancellationToken ct)
    {
        if (_context.IsClosed)
            return ValueTask.CompletedTask;

        var peers = evt.Restored.Peers;

        foreach (var userId in List.Participants.Select(participant => participant.PeerData.UserId)
                     .Where(userId => !peers.ContainsKey(userId)).ToList())
        {
            _awaitedPeers.Remove(userId);
            List.RemovePeerFromSession(userId);
        }

        foreach (var peer in peers.Values)
            List.AddPeerToSession(peer);

        if (peers.TryGetValue(_context.CurrentUserId, out var self))
            UpdateAdmission(self.State);

        _ = LoadUsersAsync(peers.Keys.ToList());
        return ValueTask.CompletedTask;
    }

    public ValueTask HandleAsync(PeerMicrophoneMuteChangedEvent evt, CancellationToken ct)
    {
        List.UpdateMicrophoneMuted(evt.UserId, evt.IsMuted);
        return ValueTask.CompletedTask;
    }

    public ValueTask HandleAsync(SpeakingChangedEvent evt, CancellationToken ct)
    {
        List.UpdateSpeaking(evt.UserId, evt.IsSpeaking);
        if (evt.UserId == _context.CurrentUserId)
            IsSpeaking = evt.IsSpeaking;
        return ValueTask.CompletedTask;
    }

    public ValueTask HandleAsync(UserUpdatedEvent evt, CancellationToken ct)
    {
        List.UpdateUserModel(evt.User.Id, evt.User);
        return ValueTask.CompletedTask;
    }

    public ValueTask HandleAsync(PermissionsChangedEvent evt, CancellationToken ct)
    {
        ApplyAccess(evt.Permissions);
        return ValueTask.CompletedTask;
    }

    // The host may have changed. HybridLifecycleVM runs first and has already put the new model in the context
    public ValueTask HandleAsync(HybridSessionReconfiguredEvent evt, CancellationToken ct)
    {
        if (_context.Model.CallId == null)
            ApplyAccess(_coordinator.Permissions);
        return ValueTask.CompletedTask;
    }

    private async Task LoadUsersAsync(List<int> userIds)
    {
        try
        {
            var users = await _coordinator.GetUsers(userIds);
            if (_context.IsClosed)
                return;

            foreach (var (userId, user) in users)
                List.UpdateUserModel(userId, user);

            await _bus.PublishAsync(new SessionUsersLoadedEvent());
        }
        catch (Exception exception)
        {
            _logger?.LogError(exception, "Loading the peers of session {SessionId} failed.", _context.Model.Id);
        }
    }
}
