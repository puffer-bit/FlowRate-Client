using System;
using System.Linq;
using System.Reactive.Linq;
using System.Threading;
using System.Threading.Tasks;
using Client.Application.Events;
using Client.Core.Coordinator;
using Client.Core.Users;
using Client.ViewModels.Sessions.Hybrid.Events;
using ReactiveUI;

namespace Client.ViewModels.Sessions.Hybrid;

// The session events this part reacts to. They arrive on the UI thread, in the order set by ActiveHybridSessionVM
public sealed partial class HybridWatchVM :
    IEventHandler<SessionJoinedEvent>, IEventHandler<SessionUsersLoadedEvent>, IEventHandler<SessionMediaChangedEvent>,
    IEventHandler<PeerJoinedEvent>, IEventHandler<PeerLeftEvent>, IEventHandler<ParticipantsRestoredEvent>,
    IEventHandler<UserUpdatedEvent>, IEventHandler<ScreenShareChangedEvent>,
    IEventHandler<ScreenShareRestartingEvent>, IEventHandler<ScreenWatchChangedEvent>,
    IEventHandler<ScreenWatchRequestedEvent>, IEventHandler<CameraChangedEvent>,
    IEventHandler<CameraWatchRequestedEvent>, IEventHandler<PlaybackChangedEvent>,
    IEventHandler<AudienceChangedEvent>, IEventHandler<OwnScreenShareEndedEvent>,
    IEventHandler<StatsSampledEvent>, IEventHandler<PerfSampledEvent>,
    IEventHandler<VideoSettingsChangedEvent>, IEventHandler<LanguageChangedEvent>
{
    // Screens shared before we came are only known from the peers
    public ValueTask HandleAsync(SessionJoinedEvent evt, CancellationToken ct)
    {
        if (_context.IsClosed)
            return ValueTask.CompletedTask;

        var peers = _connection.Participants;

        foreach (var userId in _session.CameraUsers)
            ApplyCameraChanged(userId, true);

        _audience.LoadSnapshot(peers);

        foreach (var peer in peers.Where(peer => peer.IsScreenShareActive))
            AddScreenStream(peer.UserId);

        return ValueTask.CompletedTask;
    }

    // The tiles were made before the names came, so they get them now
    public ValueTask HandleAsync(SessionUsersLoadedEvent evt, CancellationToken ct)
    {
        if (_context.IsClosed)
            return ValueTask.CompletedTask;

        foreach (var peer in _connection.Participants)
            UpdateStreamNames(peer.UserId);

        return ValueTask.CompletedTask;
    }

    public ValueTask HandleAsync(PeerJoinedEvent evt, CancellationToken ct)
    {
        UpdateStreamNames(evt.Peer.UserId);
        UpdateAudienceNotes();
        return ValueTask.CompletedTask;
    }

    public ValueTask HandleAsync(PeerLeftEvent evt, CancellationToken ct)
    {
        if (evt.UserId == CurrentUserId)
            return ValueTask.CompletedTask;

        ForgetScreenRestart(evt.UserId);
        RemoveScreenStream(evt.UserId);
        RemoveCameraStream(evt.UserId);
        UpdateAudienceNotes();
        return ValueTask.CompletedTask;
    }

    // The screens and cameras that came and went follow as their own events; those of the gone users have none
    public ValueTask HandleAsync(ParticipantsRestoredEvent evt, CancellationToken ct)
    {
        if (_context.IsClosed)
            return ValueTask.CompletedTask;

        var peers = evt.Restored.Peers;
        _audience.LoadSnapshot(peers.Values);

        foreach (var userId in Streams.Select(stream => stream.UserId).Distinct()
                     .Where(userId => userId != CurrentUserId && !peers.ContainsKey(userId)).ToList())
        {
            ForgetScreenRestart(userId);
            RemoveScreenStream(userId);
            RemoveCameraStream(userId);
        }

        UpdateScreenViewers();
        UpdateAudienceNotes();
        return ValueTask.CompletedTask;
    }

    public ValueTask HandleAsync(UserUpdatedEvent evt, CancellationToken ct)
    {
        UpdateStreamNames(evt.User.Id);
        return ValueTask.CompletedTask;
    }

    // Our tracks restart with the new settings and the others restart theirs.
    // Screens we were watching get watched again once they come back
    public ValueTask HandleAsync(SessionMediaChangedEvent evt, CancellationToken ct)
    {
        foreach (var stream in Streams)
            UpdateStreamInfo(stream);

        RememberRestartingScreens([.. _screensByUser.Keys]);
        return ValueTask.CompletedTask;
    }

    // An encoder, a decoder or H.264 High may have been turned on or off, which changes what can be watched
    public ValueTask HandleAsync(VideoSettingsChangedEvent evt, CancellationToken ct)
    {
        foreach (var stream in _screensByUser.Values.Concat(_camerasByUser.Values))
            UpdateStreamInfo(stream);
        return ValueTask.CompletedTask;
    }

    public ValueTask HandleAsync(LanguageChangedEvent evt, CancellationToken ct)
    {
        foreach (var stream in Streams)
            stream.UpdateTexts();
        UpdateAudienceNotes();
        return ValueTask.CompletedTask;
    }

    public ValueTask HandleAsync(ScreenShareChangedEvent evt, CancellationToken ct)
    {
        ApplyScreenShareChanged(evt.UserId, evt.IsSharing);
        return ValueTask.CompletedTask;
    }

    // Our own share is not waited for after we stopped it; one that failed to start loses its tile right away
    public ValueTask HandleAsync(OwnScreenShareEndedEvent evt, CancellationToken ct)
    {
        ForgetScreenRestart(CurrentUserId);
        if (evt.Failed)
            ApplyScreenShareChanged(CurrentUserId, false);
        return ValueTask.CompletedTask;
    }

    // Comes before the share stops, so its tile or window can stay where it is
    public ValueTask HandleAsync(ScreenShareRestartingEvent evt, CancellationToken ct)
    {
        if (_screensByUser.ContainsKey(evt.UserId))
            RememberRestartingScreens(evt.UserId);
        return ValueTask.CompletedTask;
    }

    public async ValueTask HandleAsync(ScreenWatchRequestedEvent evt, CancellationToken ct) =>
        await SetScreenWatchedAsync(evt.UserId, evt.IsWatched);

    public ValueTask HandleAsync(ScreenWatchChangedEvent evt, CancellationToken ct)
    {
        ApplyScreenWatchChanged(evt.UserId, evt.IsWatched);
        return ValueTask.CompletedTask;
    }

    // Can also come from the volume slider on a tile of this very session.
    // A screen tile only controls the screen's sound; the voice is set in the peer lists
    public ValueTask HandleAsync(PlaybackChangedEvent evt, CancellationToken ct)
    {
        if (evt.Channel == PeerAudioChannel.Screen && _screensByUser.TryGetValue(evt.UserId, out var stream))
            stream.ApplyPlayback(evt.Playback);
        return ValueTask.CompletedTask;
    }

    public ValueTask HandleAsync(AudienceChangedEvent evt, CancellationToken ct)
    {
        _audience.Apply(evt.Event);
        UpdateScreenViewers();
        return ValueTask.CompletedTask;
    }

    public ValueTask HandleAsync(CameraChangedEvent evt, CancellationToken ct)
    {
        ApplyCameraChanged(evt.UserId, evt.IsActive);
        return ValueTask.CompletedTask;
    }

    public ValueTask HandleAsync(CameraWatchRequestedEvent evt, CancellationToken ct)
    {
        if (_camerasByUser.TryGetValue(evt.UserId, out var stream) && stream.IsWatched != evt.IsWatched)
            SetCameraWatched(stream, evt.IsWatched);
        return ValueTask.CompletedTask;
    }

    public ValueTask HandleAsync(StatsSampledEvent evt, CancellationToken ct)
    {
        var now = TimeSpan.FromMilliseconds(Environment.TickCount64);

        foreach (var stream in Streams)
            stream.Analyze(evt.Sample, !stream.IsCamera && _session.HasWatchedScreenAudio(stream.UserId), now);

        return ValueTask.CompletedTask;
    }

    public ValueTask HandleAsync(PerfSampledEvent evt, CancellationToken ct)
    {
        var now = TimeSpan.FromMilliseconds(Environment.TickCount64);

        foreach (var stream in Streams)
        {
            stream.PushPerf(evt.Report, now);

            if (!stream.IsSelf && stream.ReadFrameStats?.Invoke() is { } frames)
                _session.ReportShown(stream.UserId, stream.SourceType, frames);
        }

        return ValueTask.CompletedTask;
    }
}
