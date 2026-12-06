using Client.Application.Coordinator;
using Client.Application.Ports;
using Client.Application.Sessions.Hybrid;
using Client.Core.Coordinator;
using Client.Core.Media;
using Client.Core.Sessions.Hybrid;
using Client.Core.Settings;
using Microsoft.Extensions.Logging;
using Shared.Enums;
using Shared.Models.Media;

namespace Client.Hybrid;

/// <summary>
/// One hybrid session a host has joined: its participants, our voice, the screens we show and watch. Keeps what
/// was asked of it: the voice, the mute, the screen and the watched screens come back on their own after the
/// transport is lost and found again, after the host lets us in, and after the media settings of the session
/// change. Made by <see cref="HybridSessions"/> or <c>client.JoinHybridSessionAsync</c>.
/// </summary>
/// <remarks>
/// What is asked before the transport is up or before the host lets us in waits for it. Events come on any
/// thread: the socket, the transport, the audio; a handler that throws is logged and the others still run.
/// Disposing leaves the session.
/// </remarks>
public sealed partial class HybridSessionConnection : IAsyncDisposable
{
    private readonly ICoordinatorSession _coordinator;
    private readonly HybridSession _session;
    private readonly VoiceActivityService _voiceActivity;
    private readonly ILogger _logger;
    private readonly int _selfId;
    private readonly Lock _lock = new();
    private readonly SemaphoreSlim _media = new(1, 1);
    private readonly Dictionary<int, PeerModel> _participants = [];
    private readonly HashSet<int> _sharingUsers = [];
    private readonly HashSet<int> _watchedUsers = [];
    private readonly HashSet<int> _unwatchedCameras = [];
    private TaskCompletionSource _ready = NewReady();
    private Action? _unsubscribe;
    private bool _isJoined;
    private int _isClosed;

    // What the host asked for, and what is started now
    private (AudioInput Input, HybridVoiceOptions Options)? _voice;
    private AudioInput? _startedVoice;
    private RequestResult? _lastVoiceResult;
    private bool _isMuted;
    private (VideoInput Input, ScreenShareSettings Settings, AudioInput? Sound)? _screen;
    private RequestResult? _lastScreenResult;
    private (VideoInput Input, ScreenShareSettings Settings)? _camera;
    private VideoInput? _startedCamera;
    private RequestResult? _lastCameraResult;
    private bool _watchesAllScreens;

    // The handlers of the decoded pictures: without any, the pictures received are not decoded at all
    private Action<int, RawVideoFrame>? _screenFrameReady;
    private Action<int, RawVideoFrame>? _cameraFrameReady;

    // Kept up to date from the events of the server
    private volatile bool _isAdmitted;
    private volatile bool _canSpeak;

    internal HybridSessionConnection(ICoordinatorSession coordinator, HybridSessionModel model,
        IWebRTCTransportFactory transports, bool playsAudio, ILoggerFactory loggers)
    {
        _coordinator = coordinator;
        _logger = loggers.CreateLogger<HybridSessionConnection>();
        _selfId = coordinator.GetCurrentUser().Id;
        _voiceActivity = new VoiceActivityService();
        Model = model;
        _session = new HybridSession(model, coordinator, transports, loggers.CreateLogger<HybridSession>(),
            playsAudio, voiceActivity: _voiceActivity, perfLogger: loggers.CreateLogger<MediaPerfJournal>());

        // Until a handler of the decoded pictures comes; the encoded ones are handed out all the same
        _session.SetVideoDecoding(false);

        // Corrected by our own peer once the server reports it
        _isAdmitted = !model.IsApprovalRequested || coordinator.Permissions.HasIn(model, Permission.ApproveMembers);
        _canSpeak = coordinator.Permissions.HasIn(model, Permission.Speak);
    }

    public HybridSessionModel Model { get; private set; }

    /// <summary>The session underneath, for what this does not cover, such as the camera or the volumes of others.
    /// Starting or stopping the voice or the screen there is not kept over reconnects.</summary>
    public HybridSession Session => _session;

    public HybridSessionState State => _session.State;

    /// <summary>Let in by the host; until then the server takes no media from us. Always true without approval.</summary>
    public bool IsAdmitted => _isAdmitted;

    /// <summary>The transport is up and we are let in: media starts now rather than later.</summary>
    public bool IsReady => State == HybridSessionState.Connected && _isAdmitted && !IsClosed;

    public bool IsClosed => Volatile.Read(ref _isClosed) == 1;

    /// <summary>Why it ended, once it did.</summary>
    public HybridSessionClosed? ClosedReason { get; private set; }

    /// <summary>Everyone in the session now, ourselves included.</summary>
    public IReadOnlyList<PeerModel> Participants
    {
        get
        {
            lock (_lock)
                return _participants.Values.ToList();
        }
    }

    /// <summary>The users showing a screen now, ourselves left out.</summary>
    public IReadOnlyCollection<int> SharingUsers
    {
        get
        {
            lock (_lock)
                return _sharingUsers.ToArray();
        }
    }

    public bool IsVoiceStarted => _session.IsVoiceStarted;

    public bool IsMicrophoneMuted => _session.IsMicrophoneMuted;

    public bool IsScreenShareStarted => _session.IsScreenShareStarted;

    public bool IsCameraStarted => _session.IsCameraStarted;

    /// <summary>The users sending a camera now, ourselves included.</summary>
    public IReadOnlyCollection<int> CameraUsers => _session.CameraUsers;

    /// <summary>Whether <see cref="VoiceAudioReceived"/> and <see cref="ScreenAudioReceived"/> run.</summary>
    public bool IsAudioReceiving => _session.IsAudioReceiving;

    /// <summary>The state of the transport: connecting, connected, reconnecting, waiting for an SFU node.</summary>
    public event Action<HybridSessionState>? StateChanged;

    /// <summary>The host let us in (true), or we wait for it (false).</summary>
    public event Action<bool>? AdmissionChanged;

    public event Action<PeerModel>? ParticipantJoined;

    /// <summary>A user left, with their id.</summary>
    public event Action<int>? ParticipantLeft;

    /// <summary>A user, ourselves included, started or stopped speaking.</summary>
    public event Action<int, bool>? SpeakingChanged;

    /// <summary>A user started or stopped showing a screen, ourselves included.</summary>
    public event Action<int, bool>? ScreenShareChanged;

    /// <summary>A user started or stopped sending a camera, ourselves included.</summary>
    public event Action<int, bool>? CameraChanged;

    /// <summary>
    /// A decoded picture of a screen we watch, or of our own, with the user who shows it. Only valid during the call.
    /// Needs a media engine that decodes, such as <c>AddGStreamerMedia</c>; the pictures are decoded only while a
    /// handler of this or of <see cref="CameraFrameReady"/> is there.
    /// </summary>
    public event Action<int, RawVideoFrame>? ScreenFrameReady
    {
        add => ChangeFrameHandlers(() => _screenFrameReady += value);
        remove => ChangeFrameHandlers(() => _screenFrameReady -= value);
    }

    /// <summary>A decoded picture of a camera we watch, or of our own; as <see cref="ScreenFrameReady"/>.</summary>
    public event Action<int, RawVideoFrame>? CameraFrameReady
    {
        add => ChangeFrameHandlers(() => _cameraFrameReady += value);
        remove => ChangeFrameHandlers(() => _cameraFrameReady -= value);
    }

    /// <summary>
    /// Every encoded picture of a screen we watch, as it came from the network, for a host that decodes or records
    /// it itself; with or without a media engine. Raised on the thread that delivers the pictures of the screen: copy
    /// what you keep, and do not block. <see cref="RequestScreenKeyFrame"/> asks for a keyframe to start at.
    /// </summary>
    public event ReceivedVideoPacketHandler? EncodedScreenFrameReceived;

    /// <summary>Every encoded picture of a camera we watch; as <see cref="EncodedScreenFrameReceived"/>.</summary>
    public event ReceivedVideoPacketHandler? EncodedCameraFrameReceived;

    /// <summary>
    /// The voice of each user as it arrives, while <see cref="SetAudioReceiving"/> asks for it: 10 ms at a time,
    /// before its playback volume. Raised on the audio thread that mixes the voices: copy what you keep, and do not
    /// block, or every voice stutters.
    /// </summary>
    public event ReceivedAudioHandler? VoiceAudioReceived;

    /// <summary>
    /// The sound of each screen we watch, by the user who shows it, in stereo, while <see cref="SetAudioReceiving"/>
    /// asks for it; raised as <see cref="VoiceAudioReceived"/> is. A screen watched without its sound brings none.
    /// </summary>
    public event ReceivedAudioHandler? ScreenAudioReceived;

    /// <summary>Something failed that was not asked for just now, such as restoring the voice after a reconnect.</summary>
    public event Action<string>? ErrorOccurred;

    /// <summary>The connection ended; raised once. Not raised by <see cref="DisposeAsync"/> after it ended.</summary>
    public event Action<HybridSessionClosed>? Closed;

    /// <summary>Completes once <see cref="IsReady"/>: at once when it is.</summary>
    /// <exception cref="InvalidOperationException">The connection ended before.</exception>
    public async Task WaitUntilReadyAsync(CancellationToken cancellationToken = default)
    {
        Task ready;

        lock (_lock)
            ready = IsReady ? Task.CompletedTask : _ready.Task;

        await ready.WaitAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Sends <paramref name="input"/> as our voice from now on, in place of one sent before: a
    /// <c>PcmAudioInput</c> the host writes, a capture device, a tone or a looped file.
    /// </summary>
    /// <returns>
    /// Whether it started; <see cref="RequestResult.Success"/> as well while we are not ready, and it starts
    /// once we are.
    /// </returns>
    public async Task<RequestResult> StartVoiceAsync(AudioInput input, HybridVoiceOptions? options = null)
    {
        options ??= HybridVoiceOptions.Default;

        lock (_lock)
        {
            _voice = (input, options);
            _isMuted = options.IsMuted;
        }

        await ApplyAsync().ConfigureAwait(false);
        return IsReady ? _lastVoiceResult ?? RequestResults.Of(_session.IsVoiceStarted) : RequestResult.Success;
    }

    public async Task<RequestResult> StopVoiceAsync()
    {
        lock (_lock)
            _voice = null;

        await ApplyAsync().ConfigureAwait(false);
        return RequestResults.Of(!_session.IsVoiceStarted);
    }

    /// <summary>Mutes or unmutes our voice, and tells the others. Kept for a voice that starts later.</summary>
    public async Task<RequestResult> SetMicrophoneMutedAsync(bool isMuted)
    {
        lock (_lock)
            _isMuted = isMuted;

        await ApplyAsync().ConfigureAwait(false);
        return RequestResult.Success;
    }

    /// <summary>The gain of the voice, 1 keeps the sound as it is; at once, without restarting it.</summary>
    public void SetVoiceVolume(double volume)
    {
        lock (_lock)
            if (_voice is { } voice)
                _voice = (voice.Input, voice.Options with { Volume = volume });

        _session.SetInputVolume(volume);
    }

    /// <summary>
    /// Shows a screen from now on, in place of one shown before: a monitor, a window, a test picture, a
    /// <c>RawVideoInput</c> the host draws, or an <see cref="EncodedVideoInput"/> it encodes itself. All but the last
    /// need a media engine, such as <c>AddGStreamerMedia</c>.
    /// </summary>
    /// <returns>Whether it started; <see cref="RequestResult.Success"/> while we are not ready, as for the voice.</returns>
    public async Task<RequestResult> StartScreenShareAsync(VideoInput input, ScreenShareSettings settings,
        AudioInput? sound = null)
    {
        lock (_lock)
            _screen = (input, settings, sound);

        // A screen shown already is replaced
        if (_session.IsScreenShareStarted)
            await StopStartedScreenAsync().ConfigureAwait(false);

        await ApplyAsync().ConfigureAwait(false);
        return IsReady ? _lastScreenResult ?? RequestResults.Of(_session.IsScreenShareStarted) : RequestResult.Success;
    }

    public async Task<RequestResult> StopScreenShareAsync()
    {
        lock (_lock)
            _screen = null;

        await ApplyAsync().ConfigureAwait(false);
        return RequestResults.Of(!_session.IsScreenShareStarted);
    }

    /// <summary>
    /// Sends <paramref name="input"/> as our camera from now on: a capture device, a <c>RawVideoInput</c> the host
    /// draws, or an <see cref="EncodedVideoInput"/> it encodes itself. A camera sent already switches to it without
    /// stopping where it can.
    /// </summary>
    /// <returns>Whether it started; <see cref="RequestResult.Success"/> while we are not ready, as for the voice.</returns>
    public async Task<RequestResult> StartCameraAsync(VideoInput input, ScreenShareSettings settings)
    {
        lock (_lock)
            _camera = (input, settings);

        await ApplyAsync().ConfigureAwait(false);
        return IsReady ? _lastCameraResult ?? RequestResults.Of(_session.IsCameraStarted) : RequestResult.Success;
    }

    public async Task<RequestResult> StopCameraAsync()
    {
        lock (_lock)
            _camera = null;

        await ApplyAsync().ConfigureAwait(false);
        return RequestResults.Of(!_session.IsCameraStarted);
    }

    /// <summary>
    /// Watches the camera of a user, or stops. Every camera is watched unless told otherwise; kept for a camera
    /// sent later and over reconnects.
    /// </summary>
    public void SetCameraWatch(int userId, bool isWatching)
    {
        lock (_lock)
        {
            if (isWatching)
                _unwatchedCameras.Remove(userId);
            else
                _unwatchedCameras.Add(userId);
        }

        _session.SetCameraWatch(userId, isWatching);
    }

    /// <summary>Watches the screen of a user, or stops; kept for a screen shown later and over reconnects.</summary>
    public async Task SetScreenWatchAsync(int userId, bool isWatching)
    {
        lock (_lock)
        {
            if (isWatching)
                _watchedUsers.Add(userId);
            else
                _watchedUsers.Remove(userId);
        }

        await ApplyAsync().ConfigureAwait(false);
    }

    /// <summary>Watch every screen shown in the session, now and later.</summary>
    public bool WatchesAllScreens
    {
        get => _watchesAllScreens;
        set
        {
            _watchesAllScreens = value;
            _ = ApplyAsync();
        }
    }

    /// <summary>
    /// Asks the user for a keyframe of the screen we watch, for a decoder of the host that starts or lost pictures.
    /// </summary>
    /// <returns>False when we do not receive the screen now.</returns>
    public bool RequestScreenKeyFrame(int userId) => _session.RequestKeyFrame(userId, MediaSourceType.Screen);

    /// <summary>Asks the user for a keyframe of the camera we watch; as <see cref="RequestScreenKeyFrame"/>.</summary>
    public bool RequestCameraKeyFrame(int userId) => _session.RequestKeyFrame(userId, MediaSourceType.Camera);

    /// <summary>Starts or stops <see cref="VoiceAudioReceived"/> and <see cref="ScreenAudioReceived"/>; kept over reconnects.</summary>
    /// <returns>False where the transport cannot hand the voices out: a libwebrtc built before 0.8.2.</returns>
    public bool SetAudioReceiving(bool isReceiving) => _session.SetAudioReceiving(isReceiving);

    /// <summary>Leaves the session; the connection ends with <see cref="HybridSessionCloseReason.Left"/>.</summary>
    public Task LeaveAsync() => CloseAsync(new HybridSessionClosed(HybridSessionCloseReason.Left), isLeaving: true);

    public async ValueTask DisposeAsync() => await LeaveAsync().ConfigureAwait(false);

    /// <summary>
    /// Joins: subscribed before the request, so that nothing the server tells in between is lost.
    /// </summary>
    internal async Task JoinAsync(CancellationToken cancellationToken)
    {
        Subscribe();

        try
        {
            var (result, parameters) = await _coordinator.JoinHybridSession(Model.Id, _session.ClientEpoch)
                .WaitAsync(cancellationToken).ConfigureAwait(false);

            if (!result.IsSuccess)
                throw new HybridSessionJoinException(Model.Name, result.Error);

            _isJoined = true;
            await LoadParticipantsAsync().ConfigureAwait(false);

            // Off the caller's thread: the first transport of a run loads the plugins of WebRTC as it starts
            await Task.Run(() => _session.Connect(parameters), CancellationToken.None).ConfigureAwait(false);
            LogJoined(Model.Id, Model.Name);
        }
        catch
        {
            await CloseAsync(new HybridSessionClosed(HybridSessionCloseReason.Left), isLeaving: _isJoined,
                isRaised: false).ConfigureAwait(false);
            throw;
        }
    }

    private async Task LoadParticipantsAsync()
    {
        var (result, peers) = await _coordinator.GetAllHybridSessionPeers(Model.Id).ConfigureAwait(false);

        if (!result.IsSuccess || peers == null)
        {
            LogParticipantsFailed(Model.Id, result.Error);
            return;
        }

        HybridSessionPeerState? ownState = null;

        lock (_lock)
        {
            foreach (var peer in peers.Values)
            {
                _participants.TryAdd(peer.UserId, peer);

                // The screens shown before we came are known from the peers only
                if (peer.IsScreenShareActive && peer.UserId != _selfId)
                    _sharingUsers.Add(peer.UserId);

                if (peer.UserId == _selfId)
                    ownState = peer.State;
            }
        }

        if (ownState is { } state)
            UpdateAdmission(state);
    }

    private void Subscribe()
    {
        var coordinator = _coordinator;
        var session = _session;

        Action<PeerJoinedEvent> joined = OnPeerJoined;
        Action<PeerLeftEvent> left = OnPeerLeft;
        Action<PeerStateChangedEvent> stateChanged = OnPeerStateChanged;
        Action<int> deleted = OnSessionDeleted;
        Action<HybridSessionModel> reconfigured = OnSessionReconfigured;
        Action<CoordinatorPermissions> permissions = OnPermissionsChanged;
        Action<HybridSessionState> transportState = OnStateChanged;
        Action<HybridSessionError> error = OnSessionError;
        Action<int, bool> screen = OnScreenShareChanged;
        Action<int, bool> camera = OnCameraChanged;
        Action<int, MediaSourceType, RawVideoFrame> frame = OnVideoFrame;
        InboundVideoPacketHandler packet = OnVideoPacket;
        ReceivedAudioHandler audio = OnAudio;
        ReceivedAudioHandler screenAudio = OnScreenAudio;
        Action<int, int, bool> speaking = OnSpeaking;

        coordinator.HybridSessionPeerJoined += joined;
        coordinator.HybridSessionPeerLeft += left;
        coordinator.HybridSessionPeerStateChanged += stateChanged;
        coordinator.HybridSessionDeleted += deleted;
        coordinator.HybridSessionReconfigured += reconfigured;
        coordinator.PermissionsChanged += permissions;
        session.StateChanged += transportState;
        session.ErrorOccurred += error;
        session.ScreenShareChanged += screen;
        session.CameraChanged += camera;
        session.VideoFrameReady += frame;
        session.EncodedVideoReceived += packet;
        session.AudioReceived += audio;
        session.ScreenAudioReceived += screenAudio;
        _voiceActivity.Changed += speaking;

        _unsubscribe = () =>
        {
            coordinator.HybridSessionPeerJoined -= joined;
            coordinator.HybridSessionPeerLeft -= left;
            coordinator.HybridSessionPeerStateChanged -= stateChanged;
            coordinator.HybridSessionDeleted -= deleted;
            coordinator.HybridSessionReconfigured -= reconfigured;
            coordinator.PermissionsChanged -= permissions;
            session.StateChanged -= transportState;
            session.ErrorOccurred -= error;
            session.ScreenShareChanged -= screen;
            session.CameraChanged -= camera;
            session.VideoFrameReady -= frame;
            session.EncodedVideoReceived -= packet;
            session.AudioReceived -= audio;
            session.ScreenAudioReceived -= screenAudio;
            _voiceActivity.Changed -= speaking;
        };
    }

    // The events of the server come on the socket thread, one after another

    private void OnPeerJoined(PeerJoinedEvent joined)
    {
        if (joined.SessionId != Model.Id || IsClosed)
            return;

        lock (_lock)
            _participants[joined.Peer.UserId] = joined.Peer;

        // We are announced again after every rejoin, with the admission the server kept
        if (joined.Peer.UserId == _selfId)
            UpdateAdmission(joined.Peer.State);
        else
            Raise(() => ParticipantJoined?.Invoke(joined.Peer), nameof(ParticipantJoined));
    }

    private void OnPeerLeft(PeerLeftEvent left)
    {
        if (left.SessionId != Model.Id || IsClosed)
            return;

        if (left.UserId == _selfId)
        {
            // The server has taken us out already: nothing to leave
            var closed = left switch
            {
                PeerKickedEvent kicked => new HybridSessionClosed(HybridSessionCloseReason.Kicked,
                    kicked.InitiatorUserId, kicked.Reason),
                PeerMovedOutEvent moved => new HybridSessionClosed(HybridSessionCloseReason.MovedOut,
                    moved.InitiatorUserId, TargetSessionId: moved.TargetSessionId),
                PeerRejectedEvent rejected => new HybridSessionClosed(HybridSessionCloseReason.Rejected,
                    rejected.InitiatorUserId),
                _ => new HybridSessionClosed(HybridSessionCloseReason.Left)
            };

            _ = CloseAsync(closed, isLeaving: false);
            return;
        }

        lock (_lock)
        {
            _participants.Remove(left.UserId);
            _sharingUsers.Remove(left.UserId);
        }

        Raise(() => ParticipantLeft?.Invoke(left.UserId), nameof(ParticipantLeft));
    }

    private void OnPeerStateChanged(PeerStateChangedEvent changed)
    {
        if (changed.SessionId != Model.Id || IsClosed)
            return;

        lock (_lock)
            if (_participants.TryGetValue(changed.UserId, out var peer))
                peer.State = changed.State;

        if (changed.UserId == _selfId)
            UpdateAdmission(changed.State);
    }

    private void UpdateAdmission(HybridSessionPeerState state)
    {
        var isAdmitted = state != HybridSessionPeerState.WaitingForApprove;

        if (_isAdmitted == isAdmitted)
            return;

        _isAdmitted = isAdmitted;
        LogAdmission(Model.Id, isAdmitted);

        if (!isAdmitted)
            ResetReady();
        Raise(() => AdmissionChanged?.Invoke(isAdmitted), nameof(AdmissionChanged));

        // A transport that is up already waited only for this
        _ = ApplyAsync();
    }

    private void OnSessionDeleted(int sessionId)
    {
        if (sessionId == Model.Id)
            _ = CloseAsync(new HybridSessionClosed(HybridSessionCloseReason.Deleted), isLeaving: false);
    }

    private void OnSessionReconfigured(HybridSessionModel model)
    {
        if (model.Id != Model.Id || IsClosed)
            return;

        var isMediaChanged = model.Media != Model.Media;
        Model = model;
        _canSpeak = _coordinator.Permissions.HasIn(model, Permission.Speak);

        // The server puts the media settings into a track only when it starts, so ours start again
        if (isMediaChanged)
            _ = RestartMediaAsync();
        else
            _ = ApplyAsync();
    }

    private void OnPermissionsChanged(CoordinatorPermissions permissions)
    {
        if (IsClosed)
            return;

        _canSpeak = permissions.HasIn(Model, Permission.Speak);
        _ = ApplyAsync();
    }

    private void OnStateChanged(HybridSessionState state)
    {
        Raise(() => StateChanged?.Invoke(state), nameof(StateChanged));

        if (state == HybridSessionState.Failed)
        {
            // The reconnect loop gave up: the join was refused in a way trying again cannot change
            _ = CloseAsync(new HybridSessionClosed(HybridSessionCloseReason.Failed, Message: "The rejoin was refused"),
                isLeaving: true);
            return;
        }

        // A new transport has none of our tracks and receives none of the screens: they start again
        if (state == HybridSessionState.Connected)
            _ = ApplyAsync();
        else
            ResetReady();
    }

    /// <summary>The next <see cref="WaitUntilReadyAsync"/> waits again, for the next time we are ready.</summary>
    private void ResetReady()
    {
        lock (_lock)
            if (_ready.Task.IsCompletedSuccessfully && !IsClosed)
                _ready = NewReady();
    }

    private void OnSessionError(HybridSessionError error) =>
        Raise(() => ErrorOccurred?.Invoke(error.Details is { } details ? $"{error.Kind}: {details}" : error.Kind.ToString()),
            nameof(ErrorOccurred));

    private void OnScreenShareChanged(int userId, bool isSharing)
    {
        if (userId != _selfId)
        {
            lock (_lock)
            {
                if (isSharing)
                    _sharingUsers.Add(userId);
                else
                    _sharingUsers.Remove(userId);
            }

            if (isSharing)
                _ = ApplyAsync();
        }

        Raise(() => ScreenShareChanged?.Invoke(userId, isSharing), nameof(ScreenShareChanged));
    }

    private void OnCameraChanged(int userId, bool isActive)
    {
        bool isUnwatched;

        lock (_lock)
            isUnwatched = _unwatchedCameras.Contains(userId);

        // A camera that comes is watched by default
        if (isActive && isUnwatched)
            _session.SetCameraWatch(userId, false);

        Raise(() => CameraChanged?.Invoke(userId, isActive), nameof(CameraChanged));
    }

    private void ChangeFrameHandlers(Action change)
    {
        bool isDecoding;

        lock (_lock)
        {
            change();
            isDecoding = _screenFrameReady != null || _cameraFrameReady != null;
        }

        _session.SetVideoDecoding(isDecoding);
    }

    private void OnVideoFrame(int userId, MediaSourceType source, RawVideoFrame frame)
    {
        var (handler, name) = source == MediaSourceType.Camera
            ? (_cameraFrameReady, nameof(CameraFrameReady))
            : (_screenFrameReady, nameof(ScreenFrameReady));

        try
        {
            handler?.Invoke(userId, frame);
        }
        catch (Exception exception)
        {
            LogHandlerFailed(exception, name);
        }
    }

    private void OnVideoPacket(int userId, MediaSourceType source, EncodedVideoPacket packet)
    {
        var (handler, name) = source == MediaSourceType.Camera
            ? (EncodedCameraFrameReceived, nameof(EncodedCameraFrameReceived))
            : (EncodedScreenFrameReceived, nameof(EncodedScreenFrameReceived));

        try
        {
            handler?.Invoke(userId, packet);
        }
        catch (Exception exception)
        {
            LogHandlerFailed(exception, name);
        }
    }

    private void OnAudio(int userId, ReadOnlySpan<short> samples, int sampleRate, int channels)
    {
        try
        {
            VoiceAudioReceived?.Invoke(userId, samples, sampleRate, channels);
        }
        catch (Exception exception)
        {
            LogHandlerFailed(exception, nameof(VoiceAudioReceived));
        }
    }

    private void OnScreenAudio(int userId, ReadOnlySpan<short> samples, int sampleRate, int channels)
    {
        try
        {
            ScreenAudioReceived?.Invoke(userId, samples, sampleRate, channels);
        }
        catch (Exception exception)
        {
            LogHandlerFailed(exception, nameof(ScreenAudioReceived));
        }
    }

    private void OnSpeaking(int sessionId, int userId, bool isSpeaking)
    {
        if (sessionId == Model.Id)
            Raise(() => SpeakingChanged?.Invoke(userId, isSpeaking), nameof(SpeakingChanged));
    }

    /// <summary>
    /// Brings the session in step with what the host asked for, once we are ready: one round at a time, so that a
    /// reconnect and a request of the host never start a track twice.
    /// </summary>
    private async Task ApplyAsync()
    {
        try
        {
            await _media.WaitAsync().ConfigureAwait(false);
        }
        catch (ObjectDisposedException)
        {
            return;
        }

        try
        {
            if (!IsReady)
                return;

            lock (_lock)
                if (IsReady)
                    _ready.TrySetResult();

            await ApplyVoiceAsync().ConfigureAwait(false);
            await ApplyScreenAsync().ConfigureAwait(false);
            await ApplyCameraAsync().ConfigureAwait(false);
            await ApplyWatchesAsync().ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            LogApplyFailed(exception, Model.Id);
            Raise(() => ErrorOccurred?.Invoke(exception.Message), nameof(ErrorOccurred));
        }
        finally
        {
            ReleaseMedia();
        }
    }

    private async Task ApplyVoiceAsync()
    {
        (AudioInput Input, HybridVoiceOptions Options)? wanted;
        bool isMuted;

        lock (_lock)
        {
            wanted = _voice;
            isMuted = _isMuted;
        }

        // Another input takes the voice over
        if (_session.IsVoiceStarted && (wanted == null || !Equals(_startedVoice, wanted.Value.Input)))
        {
            await _session.StopVoiceShareAsync().ConfigureAwait(false);
            _startedVoice = null;
        }

        if (wanted is not { } voice)
            return;

        // Without the right to speak the voice goes muted, and is heard once it is granted
        var isSilenced = isMuted || !_canSpeak;

        if (!_session.IsVoiceStarted)
        {
            var options = voice.Options;
            var result = await _session.StartVoiceShareAsync(voice.Input, options.Volume, options.VoiceGate,
                options.NoiseSuppression, options.EchoCancellation, options.AutoGainControl, isSilenced)
                .ConfigureAwait(false);

            _lastVoiceResult = result;

            if (!result.IsSuccess)
            {
                LogVoiceFailed(Model.Id, result.Error);
                Raise(() => ErrorOccurred?.Invoke($"The voice did not start: {result}"), nameof(ErrorOccurred));
                return;
            }

            _startedVoice = voice.Input;
            LogVoiceStarted(Model.Id, voice.Input.GetType().Name);
        }

        if (_session.IsMicrophoneMuted != isSilenced)
            await _session.SetMicrophoneMutedAsync(isSilenced).ConfigureAwait(false);
    }

    private async Task ApplyScreenAsync()
    {
        (VideoInput Input, ScreenShareSettings Settings, AudioInput? Sound)? wanted;

        lock (_lock)
            wanted = _screen;

        if (wanted == null)
        {
            if (_session.IsScreenShareStarted)
                await _session.StopScreenShareAsync().ConfigureAwait(false);
            return;
        }

        if (_session.IsScreenShareStarted)
            return;

        var screen = wanted.Value;
        var result = await _session.StartScreenShareAsync(screen.Input, screen.Settings, screen.Sound)
            .ConfigureAwait(false);
        _lastScreenResult = result;

        if (!result.IsSuccess)
        {
            LogScreenFailed(Model.Id, result.Error);
            Raise(() => ErrorOccurred?.Invoke($"The screen did not start: {result}"), nameof(ErrorOccurred));
        }
    }

    private async Task ApplyCameraAsync()
    {
        (VideoInput Input, ScreenShareSettings Settings)? wanted;

        lock (_lock)
            wanted = _camera;

        if (wanted is not { } camera)
        {
            if (_session.IsCameraStarted)
                await _session.StopCameraAsync().ConfigureAwait(false);
            _startedCamera = null;
            return;
        }

        RequestResult result;

        if (_session.IsCameraStarted)
        {
            if (Equals(_startedCamera, camera.Input))
                return;

            // Stops and starts again where the capture cannot switch while it runs
            result = await _session.SwitchCameraAsync(camera.Input, camera.Settings).ConfigureAwait(false);
        }
        else
            result = await _session.StartCameraAsync(camera.Input, camera.Settings).ConfigureAwait(false);

        _lastCameraResult = result;
        _startedCamera = result.IsSuccess ? camera.Input : null;

        if (!result.IsSuccess)
        {
            LogCameraFailed(Model.Id, result.Error);
            Raise(() => ErrorOccurred?.Invoke($"The camera did not start: {result}"), nameof(ErrorOccurred));
        }
    }

    private async Task ApplyWatchesAsync()
    {
        int[] watch;
        int[] unwatch;

        lock (_lock)
        {
            var wanted = _sharingUsers.Where(user => _watchesAllScreens || _watchedUsers.Contains(user)).ToHashSet();
            watch = wanted.Where(user => !_session.IsWatchingScreen(user)).ToArray();
            unwatch = _sharingUsers.Where(user => !wanted.Contains(user) && _session.IsWatchingScreen(user)).ToArray();
        }

        foreach (var user in watch)
        {
            var result = await _session.SetScreenWatchAsync(user, true).ConfigureAwait(false);
            if (!result.IsSuccess)
                LogWatchFailed(Model.Id, user, result.Error);
        }

        foreach (var user in unwatch)
            await _session.SetScreenWatchAsync(user, false).ConfigureAwait(false);
    }

    /// <summary>Stops our tracks and starts them again with the media settings the session has now.</summary>
    private async Task RestartMediaAsync()
    {
        try
        {
            await _media.WaitAsync().ConfigureAwait(false);
        }
        catch (ObjectDisposedException)
        {
            return;
        }

        try
        {
            if (_session.IsVoiceStarted)
            {
                await _session.StopVoiceShareAsync().ConfigureAwait(false);
                _startedVoice = null;
            }

            if (_session.IsScreenShareStarted)
                await _session.StopScreenShareAsync().ConfigureAwait(false);

            if (_session.IsCameraStarted)
            {
                await _session.StopCameraAsync().ConfigureAwait(false);
                _startedCamera = null;
            }
        }
        finally
        {
            ReleaseMedia();
        }

        await ApplyAsync().ConfigureAwait(false);
    }

    private async Task StopStartedScreenAsync()
    {
        await _media.WaitAsync().ConfigureAwait(false);

        try
        {
            await _session.StopScreenShareAsync().ConfigureAwait(false);
        }
        finally
        {
            ReleaseMedia();
        }
    }

    private void ReleaseMedia()
    {
        try
        {
            _media.Release();
        }
        catch (ObjectDisposedException)
        {
        }
    }

    /// <summary>Ends the connection once: the transport first, then the leave, then the event.</summary>
    internal async Task CloseAsync(HybridSessionClosed closed, bool isLeaving, bool isRaised = true)
    {
        if (Interlocked.Exchange(ref _isClosed, 1) == 1)
            return;

        ClosedReason = closed;
        _unsubscribe?.Invoke();

        lock (_lock)
            _ready.TrySetException(new InvalidOperationException($"The hybrid session ended: {closed.Reason}"));

        // Observed here, so that nobody waiting is not an unobserved exception
        _ = _ready.Task.Exception;

        // Once the server handles the leave it closes its side, and a transport still alive by then would report
        // its failure and start a reconnect
        _session.Dispose();

        if (isLeaving && _isJoined && _coordinator.ConnectionStatus == CoordinatorState.Connected)
        {
            try
            {
                await _coordinator.LeaveSession(Model.Id).ConfigureAwait(false);
            }
            catch (Exception exception)
            {
                LogLeaveFailed(exception, Model.Id);
            }
        }

        LogClosed(Model.Id, closed.Reason, closed.Message);

        if (isRaised)
            Raise(() => Closed?.Invoke(closed), nameof(Closed));
    }

    private void Raise(Action raise, string name)
    {
        try
        {
            raise();
        }
        catch (Exception exception)
        {
            LogHandlerFailed(exception, name);
        }
    }

    private static TaskCompletionSource NewReady() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    [LoggerMessage(LogLevel.Information, "[Hybrid {SessionId}] Joined \"{Name}\"")]
    private partial void LogJoined(int sessionId, string name);

    [LoggerMessage(LogLevel.Information, "[Hybrid {SessionId}] Let in by the host: {IsAdmitted}")]
    private partial void LogAdmission(int sessionId, bool isAdmitted);

    [LoggerMessage(LogLevel.Information, "[Hybrid {SessionId}] Voice started from {Input}")]
    private partial void LogVoiceStarted(int sessionId, string input);

    [LoggerMessage(LogLevel.Warning, "[Hybrid {SessionId}] The voice did not start: {Error}")]
    private partial void LogVoiceFailed(int sessionId, ErrorCode? error);

    [LoggerMessage(LogLevel.Warning, "[Hybrid {SessionId}] The screen did not start: {Error}")]
    private partial void LogScreenFailed(int sessionId, ErrorCode? error);

    [LoggerMessage(LogLevel.Warning, "[Hybrid {SessionId}] The camera did not start: {Error}")]
    private partial void LogCameraFailed(int sessionId, ErrorCode? error);

    [LoggerMessage(LogLevel.Warning, "[Hybrid {SessionId}] Watching the screen of {UserId} failed: {Error}")]
    private partial void LogWatchFailed(int sessionId, int userId, ErrorCode? error);

    [LoggerMessage(LogLevel.Warning, "[Hybrid {SessionId}] The participants did not load: {Error}")]
    private partial void LogParticipantsFailed(int sessionId, ErrorCode? error);

    [LoggerMessage(LogLevel.Error, "[Hybrid {SessionId}] Restoring the media failed")]
    private partial void LogApplyFailed(Exception exception, int sessionId);

    [LoggerMessage(LogLevel.Warning, "[Hybrid {SessionId}] Leaving failed")]
    private partial void LogLeaveFailed(Exception exception, int sessionId);

    [LoggerMessage(LogLevel.Information, "[Hybrid {SessionId}] Ended: {Reason} {Message}")]
    private partial void LogClosed(int sessionId, HybridSessionCloseReason reason, string? message);

    [LoggerMessage(LogLevel.Error, "A handler of {Event} failed")]
    private partial void LogHandlerFailed(Exception exception, string @event);
}
