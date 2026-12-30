using System.Collections.Concurrent;
using Client.Application.Ports;
using Client.Core.Coordinator;
using Client.Core.Sessions.Hybrid;
using Microsoft.Extensions.Logging;
using Shared.Enums;
using Shared.Models.DataTransferObjects;
using Shared.Models.Media;
using Shared.Protocol;

namespace Client.Application.Sessions.Hybrid;

/// <summary>
/// Outliving the connection to the server. The media goes straight to the SFU, so the voice goes on without the
/// server, which keeps our place for a while. Once it is back we return to that place on the same transport and
/// catch up with what changed meanwhile. The reconnect loop does it, so that it never crosses a rejoin.
/// </summary>
public sealed partial class HybridSession
{
    private enum ResumeOutcome
    {
        Resumed,

        /// <summary>No answer: the place may still be ours, so it is asked for again.</summary>
        Unanswered,

        /// <summary>The place is gone, or the server does not keep them: the session is joined again.</summary>
        Refused,

        /// <summary>We are in the call from another device of ours, which came in meanwhile.</summary>
        TakenOver
    }

    /// <summary>What the server had of our own tracks when we came back, next to what we were sending then.</summary>
    private sealed record OwnTracks(IWebRTCTransport Transport, IReadOnlyList<OutboundTrack> OnServer,
        bool? IsMutedOnServer, OutboundTrack? Voice, OutboundTrack? Screen, OutboundTrack? ScreenAudio,
        OutboundTrack? Camera);

    // Counted on every loss of the server, and caught up with by a resume or a rejoin
    private int _serverLosses;
    private int _handledServerLosses;

    // The session was joined as one we can return to
    private volatile bool _isResumable;

    private OwnTracks? _ownTracksToRestore;

    // The tracks the SFU has not been asked to start yet: a request may be lost with the connection
    private readonly ConcurrentDictionary<string, bool> _unstartedInbounds = new();

    public event Action<HybridSessionPeersRestored>? PeersRestored;

    public event Action? Resumed;

    public bool IsResumable => HasServerFeature(ServerFeatures.SessionResume);

    private bool IsServerConnected => _coordinatorSession.ConnectionStatus == CoordinatorState.Connected;

    public bool IsServerAway => _isResumable && (!IsServerConnected || IsServerLossUnhandled);

    public event Action? ServerAwayChanged;

    private void CompleteServerLosses(int losses)
    {
        Volatile.Write(ref _handledServerLosses, losses);
        ServerAwayChanged?.Invoke();
    }

    private bool IsServerLossUnhandled =>
        Volatile.Read(ref _serverLosses) != Volatile.Read(ref _handledServerLosses);

    /// <summary>We are back at the server, which does not know it of this session yet.</summary>
    private bool IsResumeDue => !IsDisposed && _isResumable && IsServerLossUnhandled && IsServerConnected
                                && State != HybridSessionState.Failed;

    private async Task<ResumeOutcome> ResumeAsync(CancellationToken cancellationToken)
    {
        var transport = _webRTCService;
        var losses = Volatile.Read(ref _serverLosses);
        Task restoring = Task.CompletedTask;
        RequestResult result;

        try
        {
            result = await _coordinatorSession.ResumeHybridSession(Model.Id, ClientEpoch, snapshot =>
            {
                if (IsDisposed || transport != _webRTCService)
                    return;

                // Queued here, on the socket thread: the events that come after the snapshot are handled after it
                var self = snapshot.Peers.GetValueOrDefault(_coordinatorSession.GetCurrentUser().Id);
                Volatile.Write(ref _ownTracksToRestore, new OwnTracks(transport, snapshot.Outbounds,
                    self?.IsMicrophoneMuted, _voiceOutbound, _screenOutbound, _screenAudioOutbound, _cameraOutbound));
                PeersRestored?.Invoke(new HybridSessionPeersRestored(snapshot.Peers, IsResumed: true));
                restoring = RestoreReceivedTracksAsync(transport, snapshot);
            });
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            LogResumeFailed(Model.Id, exception.Message);
            return ResumeOutcome.Unanswered;
        }

        cancellationToken.ThrowIfCancellationRequested();

        if (!result.IsSuccess)
        {
            LogResumeFailed(Model.Id, result.ToString());

            return result.Error switch
            {
                ErrorCode.TimedOut or ErrorCode.RateLimited => ResumeOutcome.Unanswered,
                ErrorCode.CallAnsweredElsewhere => ResumeOutcome.TakenOver,
                _ => ResumeOutcome.Refused
            };
        }

        await restoring;
        CompleteServerLosses(losses);
        LogResumed(Model.Id);
        Resumed?.Invoke();

        return ResumeOutcome.Resumed;
    }

    /// <summary>
    /// Takes part in the call again after our place in it was given up. The media session of a call lets in only
    /// those who are in the call.
    /// </summary>
    /// <returns>Why the call cannot be entered, or null.</returns>
    private async Task<RequestResult?> ReenterCallAsync(Guid callId)
    {
        var result = await _coordinatorSession.ChangeChatCall(Model.Id, callId, ChatCallAction.Join);

        if (!result.IsSuccess)
            return result.Error ?? ErrorCode.Internal;

        return result.Value is { State: ChatCallState.Active } ? null : ErrorCode.CallNotFound;
    }

    /// <summary>
    /// Learns who is in the session after a rejoin that followed a lost connection: nobody told us who came and
    /// left meanwhile. The tracks need nothing of it, a new transport gets them all.
    /// </summary>
    private async Task ReloadPeersAsync()
    {
        var (result, _) = await _coordinatorSession.GetAllHybridSessionPeers(Model.Id, peers =>
        {
            if (IsDisposed)
                return;

            PeersRestored?.Invoke(new HybridSessionPeersRestored(peers, IsResumed: false));
            _ = EnqueueRestore(() =>
            {
                RestoreScreens(peers);
                return Task.CompletedTask;
            });
        });

        if (!result.IsSuccess)
            LogPeersReloadFailed(Model.Id, result.Error);
    }

    private Task RestoreReceivedTracksAsync(IWebRTCTransport transport, HybridSessionSnapshot snapshot) =>
        EnqueueRestore(async () =>
        {
            if (IsDisposed || transport != _webRTCService)
                return;

            ForgetGonePeers(transport, snapshot.Peers);
            RestoreScreens(snapshot.Peers);
            await RestoreInboundsAsync(transport, snapshot.Inbounds);
            RestoreCameras(snapshot);
            await RestoreScreenWatchesAsync(snapshot.Peers);

            // Asked of the server before it was lost, or never: silent until it is asked again
            var unstarted = snapshot.Inbounds.Select(inbound => inbound.Id).Where(_unstartedInbounds.ContainsKey).ToList();
            if (unstarted.Count > 0)
                ResumeInbounds(transport, unstarted);
        });

    /// <summary>Runs in the chain of the peer events. A failure is logged and does not stop those behind it.</summary>
    private Task EnqueueRestore(Func<Task> restore) => EnqueuePeerWork(async () =>
    {
        try
        {
            await restore();
        }
        catch (Exception exception)
        {
            LogPeerEventFailed(exception, Model.Id, nameof(HybridSessionSnapshot));
        }

        return true;
    });

    private void ForgetGonePeers(IWebRTCTransport transport, IReadOnlyDictionary<int, PeerModel> peers)
    {
        var known = _receivedTracks.Select(track => track.UserId)
            .Concat(_cameraUsers.Keys)
            .Concat(_receivedCameras.Keys)
            .Concat(_watchedScreens.Keys)
            .Concat(_videoStreams.Keys.Select(stream => stream.UserId))
            .Distinct()
            .Where(userId => !peers.ContainsKey(userId))
            .ToList();

        foreach (var userId in known)
        {
            ForgetPeer(transport, userId);
            _videoStreams.TryRemove((userId, MediaSourceType.Camera), out _);
        }
    }

    // The screens are only announced: who watches them asks for their tracks
    private void RestoreScreens(IReadOnlyDictionary<int, PeerModel> peers)
    {
        var selfId = _coordinatorSession.GetCurrentUser().Id;

        foreach (var (userId, source) in _videoStreams.Keys)
        {
            if (source != MediaSourceType.Screen || userId == selfId
                || peers.GetValueOrDefault(userId) is { IsScreenShareActive: true })
                continue;

            _videoStreams.TryRemove((userId, source), out _);
            SetScreenWatched(userId, false);
            ScreenShareChanged?.Invoke(userId, false);
        }

        foreach (var peer in peers.Values.Where(peer => peer.IsScreenShareActive && peer.UserId != selfId))
        {
            SetVideoStream(peer.UserId, MediaSourceType.Screen, peer.ScreenShareStream);
            ScreenShareChanged?.Invoke(peer.UserId, true);
        }
    }

    // The voices, and the cameras where the server sends them all. A track the transport already has is left alone,
    // so nothing is heard of it
    private async Task RestoreInboundsAsync(IWebRTCTransport transport, IReadOnlyList<InboundTrack> inbounds)
    {
        var sent = inbounds.Select(inbound => (inbound.UserId, inbound.MediaType, inbound.SourceType)).ToHashSet();

        foreach (var track in _receivedTracks.Where(track => !sent.Contains(track)).ToList())
        {
            transport.UnregisterInbound(track.UserId, track.MediaType, track.SourceType);
            _receivedTracks.Remove(track);
        }

        foreach (var inbound in inbounds)
        {
            var isAsked = inbound.SourceType == MediaSourceType.Screen
                          || (inbound.SourceType == MediaSourceType.Camera && IsCameraOnDemand);
            if (isAsked)
                continue;

            transport.RegisterInbound(inbound, await GetPeerVolumeAsync(inbound.UserId, ChannelOf(inbound.SourceType)));
            _receivedTracks.Add((inbound.UserId, inbound.MediaType, inbound.SourceType));
        }
    }

    private void RestoreCameras(HybridSessionSnapshot snapshot)
    {
        var selfId = _coordinatorSession.GetCurrentUser().Id;
        var sent = snapshot.Inbounds.Where(inbound => inbound.SourceType == MediaSourceType.Camera)
            .Select(inbound => inbound.UserId).ToHashSet();

        foreach (var peer in snapshot.Peers.Values.Where(peer => peer.UserId != selfId))
        {
            // Turned off, or off and on again: then it is another track, asked for anew
            if (!peer.IsCameraActive || !sent.Contains(peer.UserId))
                _receivedCameras.Remove(peer.UserId);

            if (!peer.IsCameraActive)
            {
                SetCameraActive(peer.UserId, false);
                continue;
            }

            SetVideoStream(peer.UserId, MediaSourceType.Camera, peer.CameraStream);
            SetCameraActive(peer.UserId, true);
            RequestCamera(peer.UserId);
        }
    }

    // A screen shown anew has to be asked for again, and one we closed meanwhile is still sent to us
    private async Task RestoreScreenWatchesAsync(IReadOnlyDictionary<int, PeerModel> peers)
    {
        var selfId = _coordinatorSession.GetCurrentUser().Id;

        if (peers.GetValueOrDefault(selfId) is not { } self)
            return;

        foreach (var userId in _watchedScreens.Keys.Where(userId => userId != selfId))
        {
            if (!self.WatchedScreenShares.Contains(userId))
                SetScreenWatched(userId, false);
        }

        foreach (var userId in self.WatchedScreenShares.Where(userId => userId != selfId))
        {
            if (!_watchedScreens.ContainsKey(userId))
                await _coordinatorSession.SetVideoWatchInHybridSession(Model.Id, userId, MediaSourceType.Screen, false);
        }
    }

    public async Task RestoreOwnTracksAsync()
    {
        if (Interlocked.Exchange(ref _ownTracksToRestore, null) is not { } own || IsDisposed
            || own.Transport != _webRTCService)
            return;

        await RestoreOwnVoiceAsync(own);
        await RestoreOwnScreenAsync(own);
        await RestoreOwnCameraAsync(own);
    }

    // Compared with what we were sending as the server answered: a track started since is not in its answer
    private static bool IsLost(OwnTracks own, OutboundTrack? sentThen, OutboundTrack? sentNow) =>
        sentNow != null && sentNow.Id == sentThen?.Id && own.OnServer.All(track => track.Id != sentNow.Id);

    private static bool IsLeftOnServer(OwnTracks own, MediaSourceType source) =>
        own.OnServer.Any(track => track.SourceType == source);

    private async Task RestoreOwnVoiceAsync(OwnTracks own)
    {
        if (_voiceOutbound is not { } voice)
        {
            if (IsLeftOnServer(own, MediaSourceType.Microphone))
                await _coordinatorSession.StopVoiceShareInHybridSession(Model.Id);
            return;
        }

        if (IsLost(own, own.Voice, voice))
        {
            _voiceOutbound = null;
            IsMicrophoneMuted = true;
            own.Transport.StopOutbound(voice.Id);
            return;
        }

        // Muted while the server was away: the others still see it on
        if (voice.Id == own.Voice?.Id && own.IsMutedOnServer != IsMicrophoneMuted)
            await _coordinatorSession.SetMicrophoneMuteInHybridSession(Model.Id, IsMicrophoneMuted);
    }

    private async Task RestoreOwnScreenAsync(OwnTracks own)
    {
        if (_screenOutbound is not { } screen)
        {
            if (IsLeftOnServer(own, MediaSourceType.Screen))
                await _coordinatorSession.StopScreenShareInHybridSession(Model.Id);
            return;
        }

        var audio = _screenAudioOutbound;
        var isScreenLost = IsLost(own, own.Screen, screen);

        if (audio != null && (isScreenLost || IsLost(own, own.ScreenAudio, audio)))
        {
            _screenAudioOutbound = null;
            own.Transport.StopOutbound(audio.Id);
        }

        if (!isScreenLost)
            return;

        _screenOutbound = null;
        _screenOffer = null;
        own.Transport.StopOutbound(screen.Id);
        SetScreenWatched(screen.UserId, false);
        ScreenShareChanged?.Invoke(screen.UserId, false);
    }

    private async Task RestoreOwnCameraAsync(OwnTracks own)
    {
        await _cameraChange.WaitAsync();

        try
        {
            if (_cameraOutbound is not { } camera)
            {
                if (IsLeftOnServer(own, MediaSourceType.Camera))
                    await _coordinatorSession.StopVideoShareInHybridSession(Model.Id);
                return;
            }

            if (!IsLost(own, own.Camera, camera))
                return;

            _cameraOutbound = null;
            own.Transport.StopOutbound(camera.Id);
            SetCameraActive(camera.UserId, false);
        }
        finally
        {
            _cameraChange.Release();
        }
    }

    /// <summary>
    /// Tells the server of something that already holds on this side. While the server is away it holds all the
    /// same, and is told once we are back, so there is no failure to report.
    /// </summary>
    private async Task<RequestResult> TellServerAsync(Func<Task<RequestResult>> request)
    {
        if (IsServerAway)
            return RequestResult.Success;

        var result = await request();

        // Lost while it answered
        return !result.IsSuccess && IsServerAway ? RequestResult.Success : result;
    }

    [LoggerMessage(LogLevel.Information, "[Session {SessionId}] Returned to the session, the transport went on")]
    private partial void LogResumed(int sessionId);

    [LoggerMessage(LogLevel.Warning, "[Session {SessionId}] Returning to the session failed: {Error}")]
    private partial void LogResumeFailed(int sessionId, string error);

    [LoggerMessage(LogLevel.Warning, "[Session {SessionId}] The peers did not load after a rejoin: {Error}")]
    private partial void LogPeersReloadFailed(int sessionId, ErrorCode? error);
}
