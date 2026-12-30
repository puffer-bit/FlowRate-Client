using System;
using System.Threading;
using Avalonia.Threading;
using Client.Application.Coordinator;
using Client.Application.Coordinator.Users;
using Client.Application.Ports;
using Client.Application.Sessions.Hybrid;
using Client.Application.Settings;
using Client.Avalonia.Localization;
using Client.Core.Coordinator;
using Client.Core.Media;
using Client.Core.Sessions.Hybrid;
using Client.Core.Settings;
using Client.Core.Users;
using Client.Services;

namespace Client.ViewModels.Sessions.Hybrid.Events;

/// <summary>
/// The single place where a hybrid session subscribes to the outside world. It listens to the connection,
/// the transport, the coordinator and a few app services, drops events that belong to other sessions,
/// moves everything to the UI thread and publishes it to the session's bus.
/// </summary>
/// <remarks>
/// Once disposed, events that are still queued on the UI thread are dropped, so handlers never run
/// for a closed session.
/// <para>
/// Hot per-frame events (video frames, surfaces, decoder state) and the muted-speech warning don't go through here:
/// <see cref="HybridWatchVM"/> and <see cref="HybridVoiceVM"/> subscribe to those directly.
/// </para>
/// </remarks>
public sealed class HybridSessionEventSource : IDisposable
{
    private readonly int _sessionId;
    private readonly HybridSessionBus _bus;
    private readonly HybridSessionConnection _connection;
    private readonly EventSubscriptions _subscriptions = new();
    private int _isDisposed;

    public HybridSessionEventSource(
        int sessionId,
        HybridSessionBus bus,
        ICoordinatorSession coordinator,
        IHybridSession session,
        HybridSessionConnection connection,
        IAudioService audio,
        IVoiceActivityService voiceActivity,
        IScreenWatchService screenWatch,
        IPeerPlaybackService playback,
        IScreenCastClient? screenCast)
    {
        _sessionId = sessionId;
        _bus = bus;
        _connection = connection;

        // The transport state and errors are subscribed first, so that an early failure of the transport isn't lost
        _subscriptions
            .Add(() => session.StateChanged += OnStateChanged, () => session.StateChanged -= OnStateChanged)
            .Add(() => session.ErrorOccurred += OnError, () => session.ErrorOccurred -= OnError)
            .Add(() => connection.MediaFailed += OnMediaFailed, () => connection.MediaFailed -= OnMediaFailed)
            .Add(() => connection.MediaApplied += OnMediaApplied, () => connection.MediaApplied -= OnMediaApplied)
            .Add(() => connection.ServerAwayChanged += OnServerAwayChanged,
                () => connection.ServerAwayChanged -= OnServerAwayChanged)
            .Add(() => connection.ParticipantsRestored += OnParticipantsRestored,
                () => connection.ParticipantsRestored -= OnParticipantsRestored)
            .Add(() => session.CameraChanged += OnCameraChanged, () => session.CameraChanged -= OnCameraChanged)
            .Add(() => session.ScreenShareRestarting += OnScreenShareRestarting,
                () => session.ScreenShareRestarting -= OnScreenShareRestarting)
            .Add(() => session.ScreenShareChanged += OnScreenShareChanged,
                () => session.ScreenShareChanged -= OnScreenShareChanged)
            .Add(() => session.ScreenWatchChanged += OnScreenWatchChanged,
                () => session.ScreenWatchChanged -= OnScreenWatchChanged)
            .Add(() => session.StatsSampled += OnStatsSampled, () => session.StatsSampled -= OnStatsSampled)
            .Add(() => session.PerfSampled += OnPerfSampled, () => session.PerfSampled -= OnPerfSampled)
            // Peers are subscribed before the join, so that a peer who joins before we get the list of peers isn't missed
            .Add(() => coordinator.HybridSessionPeerJoined += OnPeerJoined,
                () => coordinator.HybridSessionPeerJoined -= OnPeerJoined)
            .Add(() => coordinator.HybridSessionPeerLeft += OnPeerLeft,
                () => coordinator.HybridSessionPeerLeft -= OnPeerLeft)
            .Add(() => coordinator.HybridSessionPeerStateChanged += OnPeerStateChanged,
                () => coordinator.HybridSessionPeerStateChanged -= OnPeerStateChanged)
            .Add(() => coordinator.HybridSessionPeerMicrophoneMuteChanged += OnMicrophoneMuteChanged,
                () => coordinator.HybridSessionPeerMicrophoneMuteChanged -= OnMicrophoneMuteChanged)
            .Add(() => coordinator.HybridSessionPeerPoked += OnPoked,
                () => coordinator.HybridSessionPeerPoked -= OnPoked)
            .Add(() => coordinator.HybridSessionUpdated += OnPeerEvent,
                () => coordinator.HybridSessionUpdated -= OnPeerEvent)
            .Add(() => coordinator.HybridSessionReconfigured += OnReconfigured,
                () => coordinator.HybridSessionReconfigured -= OnReconfigured)
            .Add(() => coordinator.UserUpdated += OnUserUpdated, () => coordinator.UserUpdated -= OnUserUpdated)
            .Add(() => coordinator.PermissionsChanged += OnPermissionsChanged,
                () => coordinator.PermissionsChanged -= OnPermissionsChanged)
            .Add(() => audio.SettingsChanged += OnAudioSettingsChanged, () => audio.SettingsChanged -= OnAudioSettingsChanged)
            .Add(() => voiceActivity.Changed += OnSpeakingChanged, () => voiceActivity.Changed -= OnSpeakingChanged)
            .Add(() => screenWatch.Requested += OnScreenWatchRequested, () => screenWatch.Requested -= OnScreenWatchRequested)
            .Add(() => screenWatch.CameraRequested += OnCameraWatchRequested,
                () => screenWatch.CameraRequested -= OnCameraWatchRequested)
            .Add(() => playback.Changed += OnPlaybackChanged, () => playback.Changed -= OnPlaybackChanged)
            .Add(() => VideoSettings.Changed += OnVideoSettingsChanged, () => VideoSettings.Changed -= OnVideoSettingsChanged)
            .Add(() => Strings.LanguageChanged += OnLanguageChanged, () => Strings.LanguageChanged -= OnLanguageChanged);

        if (screenCast != null)
            _subscriptions.Add(() => screenCast.Closed += OnScreenCastClosed, () => screenCast.Closed -= OnScreenCastClosed);
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _isDisposed, 1) == 1)
            return;

        _subscriptions.Dispose();
    }

    // Most sources raise their events on their own threads (sockets, libwebrtc, timers), so everything is posted.
    // Posts run in order, so events keep the order they were raised in.
    private void Publish<TEvent>(TEvent evt) => Dispatcher.UIThread.Post(async () =>
    {
        if (Volatile.Read(ref _isDisposed) == 1)
            return;

        await _bus.PublishAsync(evt);
    });

    private void OnStateChanged(HybridSessionState state) => Publish(new SessionStateChangedEvent(state));
    private void OnError(HybridSessionError error) => Publish(new SessionErrorEvent(error));
    private void OnMediaFailed(HybridMediaKind kind, RequestResult result, string? details) =>
        Publish(new MediaFailedEvent(kind, result, details));
    private void OnMediaApplied() => Publish(new MediaAppliedEvent());
    private void OnServerAwayChanged() => Publish(new ServerAwayChangedEvent(_connection.IsServerAway));
    private void OnParticipantsRestored(HybridSessionPeersRestored restored) => Publish(new ParticipantsRestoredEvent(restored));
    private void OnCameraChanged(int userId, bool isActive) => Publish(new CameraChangedEvent(userId, isActive));
    private void OnScreenShareRestarting(int userId) => Publish(new ScreenShareRestartingEvent(userId));
    private void OnScreenShareChanged(int userId, bool isSharing) => Publish(new ScreenShareChangedEvent(userId, isSharing));
    private void OnScreenWatchChanged(int userId, bool isWatched) => Publish(new ScreenWatchChangedEvent(userId, isWatched));
    private void OnStatsSampled(TransportStatsSample sample) => Publish(new StatsSampledEvent(sample));
    private void OnPerfSampled(MediaPerfReport report) => Publish(new PerfSampledEvent(report));
    private void OnScreenCastClosed() => Publish(new ScreenCastClosedEvent());

    private void OnPeerJoined(PeerJoinedEvent evt)
    {
        if (evt.SessionId == _sessionId)
            Publish(evt);
    }

    // Published as PeerLeftEvent: kicks, moves and rejections are subclasses and go to the same handler
    private void OnPeerLeft(PeerLeftEvent evt)
    {
        if (evt.SessionId == _sessionId)
            Publish(evt);
    }

    private void OnPeerStateChanged(PeerStateChangedEvent evt)
    {
        if (evt.SessionId == _sessionId)
            Publish(evt);
    }

    private void OnMicrophoneMuteChanged(PeerMicrophoneMuteChangedEvent evt)
    {
        if (evt.SessionId == _sessionId)
            Publish(evt);
    }

    private void OnPoked(PeerPokedEvent evt)
    {
        if (evt.SessionId == _sessionId)
            Publish(evt);
    }

    private void OnPeerEvent(HybridSessionPeerEvent evt)
    {
        if (evt.SessionId == _sessionId)
            Publish(new AudienceChangedEvent(evt));
    }

    /// <summary>
    /// The session as it was loaded again after the server was away. A change made meanwhile was told to nobody,
    /// so it is handled as one told now.
    /// </summary>
    public void UpdateModel(HybridSessionModel model)
    {
        _connection.UpdateModel(model);
        OnReconfigured(model);
    }

    private void OnReconfigured(HybridSessionModel model)
    {
        if (model.Id == _sessionId)
            Publish(new HybridSessionReconfiguredEvent(model));
    }

    private void OnUserUpdated(UserModel user) => Publish(new UserUpdatedEvent(user));
    private void OnPermissionsChanged(CoordinatorPermissions permissions) => Publish(new PermissionsChangedEvent(permissions));
    private void OnAudioSettingsChanged(AudioSettings settings) => Publish(new AudioSettingsChangedEvent(settings));

    private void OnSpeakingChanged(int sessionId, int userId, bool isSpeaking)
    {
        if (sessionId == _sessionId)
            Publish(new SpeakingChangedEvent(userId, isSpeaking));
    }

    private void OnScreenWatchRequested(int sessionId, int userId, bool isWatched)
    {
        if (sessionId == _sessionId)
            Publish(new ScreenWatchRequestedEvent(userId, isWatched));
    }

    private void OnCameraWatchRequested(int sessionId, int userId, bool isWatched)
    {
        if (sessionId == _sessionId)
            Publish(new CameraWatchRequestedEvent(userId, isWatched));
    }

    private void OnPlaybackChanged(int userId, PeerAudioChannel channel, PeerPlayback playback) =>
        Publish(new PlaybackChangedEvent(userId, channel, playback));

    private void OnVideoSettingsChanged() => Publish(new VideoSettingsChangedEvent());
    private void OnLanguageChanged() => Publish(new LanguageChangedEvent());
}
