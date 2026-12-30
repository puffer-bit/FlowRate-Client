using Client.Application.Coordinator;
using Client.Application.Ports;
using Client.Core.Coordinator;
using Client.Core.Media;
using Client.Core.Sessions.Hybrid;
using Client.Core.Settings;
using Microsoft.Extensions.Logging;
using Shared.Enums;
using Shared.Models.Media;

namespace Client.Application.Sessions.Hybrid;

/// <summary>
/// One hybrid session joined: its participants, our voice, the screens and the camera we show and watch. Keeps what
/// was asked of it: the voice, the mutes, being away, the screen, the camera and the watched screens come back on
/// their own after the transport is lost and found again, after the host lets us in, and after the media settings
/// of the session change. Made by <c>HybridSessions</c> or <c>client.JoinHybridSessionAsync</c> of the SDK, or by
/// <see cref="Create"/> and <see cref="JoinAsync"/>; the desktop client wraps the session it made itself.
/// </summary>
/// <remarks>
/// What is asked before the transport is up or before the host lets us in waits for it. Events come on any
/// thread: the socket, the transport, the audio; a handler that throws is logged and the others still run.
/// Disposing leaves the session, unless <see cref="HybridSessionConnectionOptions.LeavesOnClose"/> is off.
/// </remarks>
public sealed partial class HybridSessionConnection : IAsyncDisposable
{
    private readonly ICoordinatorSession _coordinator;
    private readonly IHybridSession _session;
    private readonly IVoiceActivityService? _voiceActivity;
    private readonly HybridSessionConnectionOptions _options;
    private readonly ILogger _logger;
    private readonly int _selfId;
    private readonly Lock _lock = new();
    private readonly SemaphoreSlim _media = new(1, 1);
    private readonly Dictionary<int, PeerModel> _participants = [];
    private readonly HashSet<int> _sharingUsers = [];
    private readonly Dictionary<int, bool> _watchRequests = [];
    private readonly Dictionary<int, RequestResult> _watchResults = [];
    private readonly HashSet<int> _unwatchedCameras = [];
    private TaskCompletionSource _ready = NewReady();
    private Action? _unsubscribe;
    private bool _isJoined;
    private int _isClosed;

    // What the host asked for, and what is started now
    private (AudioInput Input, HybridVoiceOptions Options)? _voice;
    private (AudioInput Input, HybridVoiceOptions Options)? _startedVoice;
    private RequestResult? _lastVoiceResult;
    private RequestResult? _lastMuteResult;
    private bool _isMuted;

    // The server forgets these with the transport: told again on every new one. Null while not told on this one
    private bool _isSoundMuted;
    private bool? _toldSoundMuted;
    private RequestResult? _lastSoundResult;
    private (bool IsAway, string? Reason) _afk;
    private (bool IsAway, string? Reason)? _toldAfk;
    private RequestResult? _lastAfkResult;

    // The voices and cameras asked of the server; null leaves its default: a person receives them, a bot not
    private (bool Voices, bool Cameras)? _mediaSubscription;
    private (bool Voices, bool Cameras)? _toldMediaSubscription;
    private bool _isMediaSubscriptionChosen;
    private RequestResult? _lastMediaSubscriptionResult;
    private (VideoInput Input, ScreenShareSettings Settings, AudioInput? Sound)? _screen;
    private RequestResult? _lastScreenResult;
    private (VideoInput Input, ScreenShareSettings Settings)? _camera;
    private VideoInput? _startedCamera;
    private RequestResult? _lastCameraResult;
    private bool _watchesAllScreens;

    // The handlers of the decoded pictures: see HybridSessionConnectionOptions.DecodesOnlyForHandlers
    private Action<int, RawVideoFrame>? _screenFrameReady;
    private Action<int, RawVideoFrame>? _cameraFrameReady;

    // Kept up to date from the events of the server
    private volatile bool _isAdmitted;
    private volatile bool _canSpeak;

    /// <summary>Wraps a session made by the host, before it joins: <see cref="JoinAsync"/> joins it.</summary>
    /// <param name="session">Disposed with the connection.</param>
    /// <param name="voiceActivity">The speaking of the session, for <see cref="SpeakingChanged"/>; the one the session
    /// was made with.</param>
    public HybridSessionConnection(ICoordinatorSession coordinator, IHybridSession session, HybridSessionModel model,
        ILogger<HybridSessionConnection>? logger = null, IVoiceActivityService? voiceActivity = null,
        HybridSessionConnectionOptions? options = null)
    {
        _coordinator = coordinator;
        _session = session;
        _voiceActivity = voiceActivity;
        _options = options ?? HybridSessionConnectionOptions.Default;
        _logger = (ILogger?)logger ?? Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance;
        _selfId = coordinator.GetCurrentUser().Id;
        Model = model;

        // Until a handler of the decoded pictures comes
        if (_options.DecodesOnlyForHandlers)
            _session.SetVideoDecoding(false);

        // Corrected by our own peer once the server reports it
        _isAdmitted = !model.IsApprovalRequested || coordinator.Permissions.HasIn(model, Permission.ApproveMembers);
        _canSpeak = CanSpeakIn(model);
    }

    /// <summary>
    /// A connection over a session of its own, as a host without a session of its own makes it: the voices are played
    /// on the default output device only with <paramref name="playsAudio"/>.
    /// </summary>
    public static HybridSessionConnection Create(ICoordinatorSession coordinator, HybridSessionModel model,
        IWebRTCTransportFactory transports, bool playsAudio, ILoggerFactory loggers)
    {
        var voiceActivity = new VoiceActivityService();
        var session = new HybridSession(model, coordinator, transports, loggers.CreateLogger<HybridSession>(),
            playsAudio, voiceActivity: voiceActivity, perfLogger: loggers.CreateLogger<MediaPerfJournal>());

        return new HybridSessionConnection(coordinator, session, model, loggers.CreateLogger<HybridSessionConnection>(),
            voiceActivity, new HybridSessionConnectionOptions { DecodesOnlyForHandlers = true });
    }

    // Members of a chat call speak whatever their roles on the server
    private bool CanSpeakIn(HybridSessionModel model) =>
        model.CallId.HasValue || _coordinator.Permissions.HasIn(model, Permission.Speak);

    public HybridSessionModel Model { get; private set; }

    /// <summary>The session underneath, for what this does not cover, such as the volumes of others. Starting or
    /// stopping the voice, the screen or the camera there is not kept over reconnects.</summary>
    public IHybridSession Session => _session;

    public HybridSessionState State => _session.State;

    /// <summary>Let in by the host; until then the server takes no media from us. Always true without approval.</summary>
    public bool IsAdmitted => _isAdmitted;

    /// <summary>The transport is up and we are let in: media starts now rather than later.</summary>
    public bool IsReady => State == HybridSessionState.Connected && _isAdmitted && !IsClosed;

    public bool IsClosed => Volatile.Read(ref _isClosed) == 1;

    /// <inheritdoc cref="IHybridSession.IsServerAway"/>
    public bool IsServerAway => _session.IsServerAway;

    /// <summary>The microphone was asked to come back on while the server was away, and does once we are back.</summary>
    public bool IsUnmutePending => IsServerAway && _session.IsVoiceStarted && _session.IsMicrophoneMuted && !_isMuted && _canSpeak;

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

    /// <inheritdoc cref="IHybridSession.LastCaptureFailure"/>
    public string? LastCaptureFailure => _session.LastCaptureFailure;

    public bool IsCameraStarted => _session.IsCameraStarted;

    /// <summary>The users sending a camera now, ourselves included.</summary>
    public IReadOnlyCollection<int> CameraUsers => _session.CameraUsers;

    /// <summary>Whether <see cref="VoiceAudioReceived"/> and <see cref="ScreenAudioReceived"/> run.</summary>
    public bool IsAudioReceiving => _session.IsAudioReceiving;

    /// <summary>The voices of the others are silenced for us, as asked; the others see it.</summary>
    public bool IsSoundMuted => _isSoundMuted;

    /// <summary>We are away from the keyboard, as asked; the others see it with <see cref="AfkReason"/>.</summary>
    public bool IsAfk => _afk.IsAway;

    public string? AfkReason => _afk.Reason;

    /// <summary>The state of the transport: connecting, connected, reconnecting, waiting for an SFU node.</summary>
    public event Action<HybridSessionState>? StateChanged;

    /// <summary>The host let us in (true), or we wait for it (false).</summary>
    public event Action<bool>? AdmissionChanged;

    public event Action<PeerModel>? ParticipantJoined;

    /// <summary>A user left, with their id.</summary>
    public event Action<int>? ParticipantLeft;

    /// <summary>
    /// The server is back after a loss, with everyone in the session now. <see cref="ParticipantJoined"/> and
    /// <see cref="ParticipantLeft"/> tell who came and left meanwhile, after this.
    /// </summary>
    public event Action<HybridSessionPeersRestored>? ParticipantsRestored;

    /// <summary><see cref="IsServerAway"/> may have changed.</summary>
    public event Action? ServerAwayChanged;

    /// <summary>A user, ourselves included, started or stopped speaking.</summary>
    public event Action<int, bool>? SpeakingChanged;

    /// <summary>A user started or stopped showing a screen, ourselves included.</summary>
    public event Action<int, bool>? ScreenShareChanged;

    /// <summary>A user started or stopped sending a camera, ourselves included.</summary>
    public event Action<int, bool>? CameraChanged;

    /// <summary>
    /// A decoded picture of a screen we watch, or of our own, with the user who shows it. Only valid during the call.
    /// Needs a media engine that decodes, such as <c>AddGStreamerMedia</c>. The pictures are decoded only while a
    /// handler of this or of <see cref="CameraFrameReady"/> is there, see
    /// <see cref="HybridSessionConnectionOptions.DecodesOnlyForHandlers"/>.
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

    /// <summary>
    /// Our voice, screen or camera did not start, with the answer: asked just now or brought back by itself. The
    /// connection tries again on the next transport; stop it to give up. The text tells why a capture did not
    /// start, such as the error of its encoder; null when not known.
    /// </summary>
    public event Action<HybridMediaKind, RequestResult, string?>? MediaFailed;

    /// <summary>
    /// A round of bringing our media in step with what was asked ended, once we are ready: after a request, a new
    /// transport, the host letting us in. Read the state of the voice, the screen and the camera here.
    /// </summary>
    public event Action? MediaApplied;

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

    /// <summary>
    /// Sends <paramref name="input"/> from now on, as <see cref="StartVoiceAsync"/> does, but keeps the mute: for a
    /// change of the device or of its processing. A capture device another one replaces is switched on the running
    /// voice, without stopping it. Nothing while no voice was asked for.
    /// </summary>
    public async Task ChangeVoiceAsync(AudioInput input, HybridVoiceOptions options)
    {
        lock (_lock)
        {
            if (_voice == null)
                return;

            _voice = (input, options with { IsMuted = _isMuted });
        }

        await ApplyAsync().ConfigureAwait(false);
    }

    public async Task<RequestResult> StopVoiceAsync()
    {
        lock (_lock)
            _voice = null;

        await ApplyAsync().ConfigureAwait(false);
        return RequestResults.Of(!_session.IsVoiceStarted);
    }

    /// <summary>Mutes or unmutes our voice, and tells the others. Kept for a voice that starts later.</summary>
    /// <returns>
    /// The answer of the server to a running voice; <see cref="RequestResult.Success"/> otherwise. An unmute while
    /// <see cref="IsServerAway"/> is <see cref="ErrorCode.NotConnected"/>, and comes true once we are back.
    /// </returns>
    public async Task<RequestResult> SetMicrophoneMutedAsync(bool isMuted)
    {
        lock (_lock)
        {
            _isMuted = isMuted;
            _lastMuteResult = null;
        }

        await ApplyAsync().ConfigureAwait(false);
        return _lastMuteResult ?? RequestResult.Success;
    }

    /// <summary>Silences the voices of the others for us, or brings them back; the others see it. Kept over reconnects.</summary>
    /// <returns>The answer of the server while we are ready; <see cref="RequestResult.Success"/> otherwise.</returns>
    public async Task<RequestResult> SetSoundMutedAsync(bool isMuted)
    {
        lock (_lock)
        {
            _isSoundMuted = isMuted;
            _lastSoundResult = null;
        }

        await ApplyAsync().ConfigureAwait(false);
        return _lastSoundResult ?? RequestResult.Success;
    }

    /// <summary>Goes away from the keyboard with a reason, or comes back; the others see it. Kept over reconnects.</summary>
    /// <returns>The answer of the server while we are ready; <see cref="RequestResult.Success"/> otherwise.</returns>
    public async Task<RequestResult> SetAfkAsync(bool isAway, string? reason)
    {
        lock (_lock)
        {
            _afk = (isAway, isAway && !string.IsNullOrWhiteSpace(reason) ? reason.Trim() : null);
            _lastAfkResult = null;
        }

        await ApplyAsync().ConfigureAwait(false);
        return _lastAfkResult ?? RequestResult.Success;
    }

    /// <summary>The gain of the voice, 1 keeps the sound as it is; at once, without restarting it.</summary>
    public void SetVoiceVolume(double volume)
    {
        lock (_lock)
            if (_voice is { } voice)
                _voice = (voice.Input, voice.Options with { Volume = volume });

        _session.SetInputVolume(volume);
    }

    /// <summary>The voice gate of the voice, or none; at once, without restarting it.</summary>
    public void SetVoiceGate(VoiceGateOptions? voiceGate)
    {
        lock (_lock)
            if (_voice is { } voice)
                _voice = (voice.Input, voice.Options with { VoiceGate = voiceGate });

        _session.SetVoiceGate(voiceGate);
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
        if (IsServerAway)
            return ErrorCode.NotConnected;

        lock (_lock)
            _screen = (input, settings, sound);

        // A screen shown already is replaced
        if (_session.IsScreenShareStarted)
            await StopStartedScreenAsync().ConfigureAwait(false);

        await ApplyAsync().ConfigureAwait(false);
        return IsReady ? _lastScreenResult ?? RequestResults.Of(_session.IsScreenShareStarted) : RequestResult.Success;
    }

    /// <summary>
    /// Changes what the running screen shows and how, on the same track: those who watch it keep watching. Starts it
    /// when none runs.
    /// </summary>
    public async Task<RequestResult> ChangeScreenShareAsync(VideoInput input, ScreenShareSettings settings,
        AudioInput? sound = null)
    {
        if (IsServerAway)
            return ErrorCode.NotConnected;

        lock (_lock)
            _screen = (input, settings, sound);

        if (!_session.IsScreenShareStarted)
        {
            await ApplyAsync().ConfigureAwait(false);
            return IsReady ? _lastScreenResult ?? RequestResults.Of(_session.IsScreenShareStarted) : RequestResult.Success;
        }

        await _media.WaitAsync().ConfigureAwait(false);

        try
        {
            var result = await _session.ChangeScreenShareAsync(input, settings, sound).ConfigureAwait(false);
            _lastScreenResult = result;
            return result;
        }
        finally
        {
            ReleaseMedia();
        }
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
        if (IsServerAway)
            return ErrorCode.NotConnected;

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

    /// <summary>
    /// Watches the screen of a user, or stops; kept for a screen shown later and over reconnects. A screen nobody
    /// asked about is left as it is, unless <see cref="WatchesAllScreens"/>.
    /// </summary>
    /// <returns>
    /// The answer of the server to a screen shown now, while we are ready; <see cref="RequestResult.Success"/>
    /// otherwise. A watch the server refused is forgotten.
    /// </returns>
    public async Task<RequestResult> SetScreenWatchAsync(int userId, bool isWatching)
    {
        if (isWatching && IsServerAway)
            return ErrorCode.NotConnected;

        lock (_lock)
        {
            _watchRequests[userId] = isWatching;
            _watchResults.Remove(userId);
        }

        await ApplyAsync().ConfigureAwait(false);

        lock (_lock)
            return _watchResults.Remove(userId, out var result) ? result : RequestResult.Success;
    }

    /// <summary>
    /// Forgets what was asked for the screen of a user, without changing what is watched now: a screen that stopped,
    /// which is not to be watched by itself when it is shown again.
    /// </summary>
    public void ForgetScreenWatch(int userId)
    {
        lock (_lock)
        {
            _watchRequests.Remove(userId);
            _watchResults.Remove(userId);
        }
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

    /// <summary>
    /// Starts or stops <see cref="VoiceAudioReceived"/> and <see cref="ScreenAudioReceived"/>; kept over reconnects.
    /// A bot that has not chosen with <see cref="SetMediaReceivingAsync"/> also asks the server for the voices, or
    /// gives them up: the others see the bot as recording while it receives them.
    /// </summary>
    /// <returns>False where the transport cannot hand the voices out: a libwebrtc built before 0.8.2.</returns>
    public bool SetAudioReceiving(bool isReceiving)
    {
        var isSupported = _session.SetAudioReceiving(isReceiving);

        if (_coordinator.GetCurrentUser().IsBot)
        {
            lock (_lock)
            {
                if (!_isMediaSubscriptionChosen)
                    _mediaSubscription = (isReceiving, _mediaSubscription?.Cameras ?? false);
            }

            _ = ApplyAsync();
        }

        return isSupported;
    }

    /// <summary>
    /// Whether the server sends us the voices and the cameras of the others; kept over reconnects. A person receives
    /// them from joining on, a bot only after asking, here or by <see cref="SetAudioReceiving"/>. While a bot receives
    /// any media of the session (a voice, a camera, a watched screen), the others see it as recording. Screens are
    /// asked for apart, with <see cref="SetScreenWatchAsync"/>.
    /// </summary>
    /// <returns>The answer of the server while we are ready; <see cref="RequestResult.Success"/> otherwise.</returns>
    public async Task<RequestResult> SetMediaReceivingAsync(bool voices, bool cameras)
    {
        lock (_lock)
        {
            _mediaSubscription = (voices, cameras);
            _isMediaSubscriptionChosen = true;
            _lastMediaSubscriptionResult = null;
        }

        await ApplyAsync().ConfigureAwait(false);
        return _lastMediaSubscriptionResult ?? RequestResult.Success;
    }

    /// <summary>
    /// Ends the connection without leaving the session, with <paramref name="closed"/>: the server has taken us out
    /// already, or cannot be told any more, such as when the client stopped.
    /// </summary>
    public Task CloseAsync(HybridSessionClosed closed) => CloseAsync(closed, isLeaving: false);

    /// <summary>Leaves the session; the connection ends with <see cref="HybridSessionCloseReason.Left"/>.</summary>
    public Task LeaveAsync() => CloseAsync(new HybridSessionClosed(HybridSessionCloseReason.Left), isLeaving: true);

    public async ValueTask DisposeAsync() => await LeaveAsync().ConfigureAwait(false);

    /// <summary>
    /// Joins, loads the participants and connects the transport: subscribed before the request, so that nothing the
    /// server tells in between is lost. Once only.
    /// </summary>
    /// <exception cref="HybridSessionJoinException">The server refused.</exception>
    /// <exception cref="OperationCanceledException">The connection was left while the server answered.</exception>
    /// <exception cref="TimeoutException">The server did not answer.</exception>
    public async Task JoinAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(IsClosed, this);
        Subscribe();

        try
        {
            // Off the caller's thread: a platform lists its decoders slowly the first time
            var decodedCodecs = await Task.Run(() => _session.DecodedCodecs, cancellationToken).ConfigureAwait(false);
            var (result, parameters) = await _coordinator.JoinHybridSession(Model.Id, _session.ClientEpoch,
                    _session.IsCameraOnDemand, decodedCodecs, _session.ReceiveSettings, _session.IsResumable)
                .WaitAsync(cancellationToken).ConfigureAwait(false);

            // Left before the server answered: only the join itself is undone
            if (IsClosed)
            {
                if (result.IsSuccess && _options.LeavesOnClose)
                    _ = _coordinator.LeaveSession(Model.Id);

                throw new OperationCanceledException("The hybrid session was left while joining");
            }

            if (!result.IsSuccess)
                throw new HybridSessionJoinException(Model.Name, result);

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
                {
                    _sharingUsers.Add(peer.UserId);
                    _session.SetVideoStream(peer.UserId, MediaSourceType.Screen, peer.ScreenShareStream);
                }

                if (peer.IsCameraActive && peer.UserId != _selfId)
                    _session.SetVideoStream(peer.UserId, MediaSourceType.Camera, peer.CameraStream);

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
        Action<HybridSessionPeersRestored> restored = OnPeersRestored;
        Action resumed = OnResumed;
        Action serverAway = OnServerAwayChanged;
        Action<int, bool> screen = OnScreenShareChanged;
        Action<int, bool> camera = OnCameraChanged;
        Action<int, MediaSourceType, RawVideoFrame> frame = OnVideoFrame;
        InboundVideoPacketHandler packet = OnVideoPacket;
        ReceivedAudioHandler audio = OnAudio;
        ReceivedAudioHandler screenAudio = OnScreenAudio;
        Action<int, int, bool> speaking = OnSpeaking;
        var voiceActivity = _voiceActivity;

        coordinator.HybridSessionPeerJoined += joined;
        coordinator.HybridSessionPeerLeft += left;
        coordinator.HybridSessionPeerStateChanged += stateChanged;
        coordinator.HybridSessionDeleted += deleted;
        coordinator.HybridSessionReconfigured += reconfigured;
        coordinator.PermissionsChanged += permissions;
        session.StateChanged += transportState;
        session.ErrorOccurred += error;
        session.PeersRestored += restored;
        session.Resumed += resumed;
        session.ServerAwayChanged += serverAway;
        session.ScreenShareChanged += screen;
        session.CameraChanged += camera;
        session.VideoFrameReady += frame;
        session.EncodedVideoReceived += packet;
        session.AudioReceived += audio;
        session.ScreenAudioReceived += screenAudio;
        if (voiceActivity != null)
            voiceActivity.Changed += speaking;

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
            session.PeersRestored -= restored;
            session.Resumed -= resumed;
            session.ServerAwayChanged -= serverAway;
            session.ScreenShareChanged -= screen;
            session.CameraChanged -= camera;
            session.VideoFrameReady -= frame;
            session.EncodedVideoReceived -= packet;
            session.AudioReceived -= audio;
            session.ScreenAudioReceived -= screenAudio;
            if (voiceActivity != null)
                voiceActivity.Changed -= speaking;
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
            {
                peer.State = changed.State;
                peer.IsReconnecting = changed.IsReconnecting;
            }

        if (changed.UserId == _selfId)
            UpdateAdmission(changed.State);
    }

    // On the socket thread, as the events of the server
    private void OnPeersRestored(HybridSessionPeersRestored restored)
    {
        if (IsClosed)
            return;

        List<PeerModel> joined;
        List<int> left;
        var self = restored.Peers.GetValueOrDefault(_selfId);

        lock (_lock)
        {
            joined = restored.Peers.Values.Where(peer => !_participants.ContainsKey(peer.UserId)).ToList();
            left = _participants.Keys.Where(userId => !restored.Peers.ContainsKey(userId)).ToList();
            _participants.Clear();

            foreach (var peer in restored.Peers.Values)
                _participants[peer.UserId] = peer;

            foreach (var userId in left)
                _sharingUsers.Remove(userId);

            // The server kept what it was told; the rest is told again
            if (restored.IsResumed && self != null)
            {
                _toldSoundMuted = self.IsSoundMuted;
                _toldAfk = (self.IsAfk, self.AfkReason);
                _toldMediaSubscription = null;
            }
        }

        Raise(() => ParticipantsRestored?.Invoke(restored), nameof(ParticipantsRestored));

        foreach (var peer in joined.Where(peer => peer.UserId != _selfId))
            Raise(() => ParticipantJoined?.Invoke(peer), nameof(ParticipantJoined));

        foreach (var userId in left.Where(userId => userId != _selfId))
            Raise(() => ParticipantLeft?.Invoke(userId), nameof(ParticipantLeft));

        if (self != null)
            UpdateAdmission(self.State);
    }

    // Our own tracks may have stopped here or there meanwhile: brought in step before anything is started
    private void OnResumed() => _ = RestoreOwnMediaAsync();

    private async Task RestoreOwnMediaAsync()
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
            await _session.RestoreOwnTracksAsync().ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            LogApplyFailed(exception, Model.Id);
        }
        finally
        {
            ReleaseMedia();
        }

        await ApplyAsync().ConfigureAwait(false);
    }

    private void OnServerAwayChanged()
    {
        if (!IsClosed)
            Raise(() => ServerAwayChanged?.Invoke(), nameof(ServerAwayChanged));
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

    /// <summary>
    /// Takes the session as it is now, for a host that loaded the sessions again after the server was away: a change
    /// made meanwhile was told to nobody.
    /// </summary>
    public void UpdateModel(HybridSessionModel model) => OnSessionReconfigured(model);

    private void OnSessionReconfigured(HybridSessionModel model)
    {
        // A call session follows its call: the model of the server has neither the call nor its name
        if (model.Id != Model.Id || IsClosed || Model.CallId != null)
            return;

        var isMediaChanged = model.Media != Model.Media;
        Model = model;
        _session.SetModel(model);
        _canSpeak = CanSpeakIn(model);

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

        _canSpeak = CanSpeakIn(Model);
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
        {
            ResetReady();

            // Nor does the server remember what it was told on the old one
            lock (_lock)
            {
                _toldSoundMuted = null;
                _toldAfk = null;
                _toldMediaSubscription = null;
            }
        }
    }

    /// <summary>The next <see cref="WaitUntilReadyAsync"/> waits again, for the next time we are ready.</summary>
    private void ResetReady()
    {
        lock (_lock)
            if (_ready.Task.IsCompletedSuccessfully && !IsClosed)
                _ready = NewReady();
    }

    private void OnSessionError(HybridSessionError error)
    {
        // A camera that failed while it ran is not tried again: it is likely gone, or taken by another program
        if (error.Kind == HybridSessionErrorKind.CameraCaptureFailed)
            lock (_lock)
                _camera = null;

        // Nor is a screen: its window is closed, or the encoder would fail again
        if (error.Kind == HybridSessionErrorKind.ScreenCaptureFailed)
            lock (_lock)
                _screen = null;

        Raise(() => ErrorOccurred?.Invoke(error.Details is { } details ? $"{error.Kind}: {details}" : error.Kind.ToString()),
            nameof(ErrorOccurred));
    }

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

        if (_options.DecodesOnlyForHandlers)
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

            // Away and the silenced voices first: the voice then starts the way they leave it
            await ApplySoundAndAfkAsync().ConfigureAwait(false);
            await ApplyVoiceAsync().ConfigureAwait(false);
            await ApplyScreenAsync().ConfigureAwait(false);
            await ApplyCameraAsync().ConfigureAwait(false);
            await ApplyMediaSubscriptionAsync().ConfigureAwait(false);
            _session.WatchCameras();
            await ApplyWatchesAsync().ConfigureAwait(false);

            if (IsReady)
                Raise(() => MediaApplied?.Invoke(), nameof(MediaApplied));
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

    private async Task ApplySoundAndAfkAsync()
    {
        bool isSoundMuted;
        bool? toldSoundMuted;
        (bool IsAway, string? Reason) afk;
        (bool IsAway, string? Reason)? toldAfk;

        lock (_lock)
        {
            (isSoundMuted, toldSoundMuted, afk, toldAfk) = (_isSoundMuted, _toldSoundMuted, _afk, _toldAfk);
        }

        // A new transport starts heard and present: only the opposite is told
        if (toldSoundMuted != isSoundMuted && (isSoundMuted || toldSoundMuted == true))
        {
            var result = await _session.SetSoundMutedAsync(isSoundMuted).ConfigureAwait(false);
            _lastSoundResult = result;

            lock (_lock)
                _toldSoundMuted = isSoundMuted;
        }

        if (toldAfk != afk && (afk.IsAway || toldAfk?.IsAway == true))
        {
            var result = await _session.SetAfkAsync(afk.IsAway, afk.Reason).ConfigureAwait(false);
            _lastAfkResult = result;

            lock (_lock)
                _toldAfk = afk;
        }
    }

    // The server starts every join from its default: only what was asked is told, again on every new transport
    private async Task ApplyMediaSubscriptionAsync()
    {
        (bool Voices, bool Cameras)? wanted;
        (bool Voices, bool Cameras)? told;

        lock (_lock)
            (wanted, told) = (_mediaSubscription, _toldMediaSubscription);

        if (wanted is not { } subscription || told == subscription || IsServerAway)
            return;

        var result = await _session.SetMediaSubscriptionAsync(subscription.Voices, subscription.Cameras)
            .ConfigureAwait(false);
        _lastMediaSubscriptionResult = result;

        if (result.IsSuccess)
        {
            lock (_lock)
                _toldMediaSubscription = subscription;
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

        if (_session.IsVoiceStarted && _startedVoice is { } started && wanted is { } next && started != next)
        {
            // A capture device another replaces, or the processing of the same, is switched without stopping
            if (started.Input is DeviceAudioInput && next.Input is DeviceAudioInput device)
            {
                var options = next.Options;

                if (started.Input != next.Input || started.Options.NoiseSuppression != options.NoiseSuppression
                    || started.Options.EchoCancellation != options.EchoCancellation
                    || started.Options.AutoGainControl != options.AutoGainControl)
                    _session.SetMicrophoneInput(device.DeviceId, options.NoiseSuppression, options.EchoCancellation,
                        options.AutoGainControl);

                _session.SetInputVolume(options.Volume);
                _session.SetVoiceGate(options.VoiceGate);
                _startedVoice = next;
            }
            else if (started.Input == next.Input && started.Options with { IsMuted = false, Volume = 1, VoiceGate = null }
                     == next.Options with { IsMuted = false, Volume = 1, VoiceGate = null })
            {
                // Only what changes at once
                _session.SetInputVolume(next.Options.Volume);
                _session.SetVoiceGate(next.Options.VoiceGate);
                _startedVoice = next;
            }
        }

        // Another input takes the voice over
        if (_session.IsVoiceStarted && (wanted == null || (_startedVoice != wanted && !IsServerAway)))
        {
            await _session.StopVoiceShareAsync().ConfigureAwait(false);
            _startedVoice = null;
        }

        // Without the right to speak there is no voice to send: it starts once the right is granted
        if (wanted is not { } voice || (!_canSpeak && !_session.IsVoiceStarted))
            return;

        // Taken away while the voice runs: it goes muted
        var isSilenced = isMuted || !_canSpeak;

        if (!_session.IsVoiceStarted)
        {
            // Nothing starts without the server: it does once we are back
            if (IsServerAway)
                return;

            var options = voice.Options;
            var result = await _session.StartVoiceShareAsync(voice.Input, options.Volume, options.VoiceGate,
                options.NoiseSuppression, options.EchoCancellation, options.AutoGainControl, isSilenced)
                .ConfigureAwait(false);

            _lastVoiceResult = result;

            if (!result.IsSuccess)
            {
                LogVoiceFailed(Model.Id, result.Error);
                RaiseFailed(HybridMediaKind.Voice, result, $"The voice did not start: {result}");
                return;
            }

            _startedVoice = voice;
            LogVoiceStarted(Model.Id, voice.Input.GetType().Name);
        }

        if (_session.IsMicrophoneMuted != isSilenced)
            _lastMuteResult = await _session.SetMicrophoneMutedAsync(isSilenced).ConfigureAwait(false);
    }

    private void RaiseFailed(HybridMediaKind kind, RequestResult result, string message)
    {
        // A capture that did not start tells why, such as the error of its encoder
        var details = kind != HybridMediaKind.Voice && result.Error == ErrorCode.UnsupportedMedia
            ? _session.LastCaptureFailure
            : null;
        if (details != null)
            message = $"{message} ({details})";

        Raise(() => MediaFailed?.Invoke(kind, result, details), nameof(MediaFailed));
        Raise(() => ErrorOccurred?.Invoke(message), nameof(ErrorOccurred));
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

        if (_session.IsScreenShareStarted || IsServerAway)
            return;

        var screen = wanted.Value;
        var result = await _session.StartScreenShareAsync(screen.Input, screen.Settings, screen.Sound)
            .ConfigureAwait(false);
        _lastScreenResult = result;

        if (!result.IsSuccess)
        {
            LogScreenFailed(Model.Id, result.Error);
            RaiseFailed(HybridMediaKind.Screen, result, $"The screen did not start: {result}");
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

        if (IsServerAway)
            return;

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
            RaiseFailed(HybridMediaKind.Camera, result, $"The camera did not start: {result}");
        }
    }

    private async Task ApplyWatchesAsync()
    {
        List<(int UserId, bool IsWatching)> changes;

        lock (_lock)
        {
            changes = [];

            foreach (var user in _sharingUsers)
            {
                // A screen nobody asked about is left to whoever watches it through the session
                var isAsked = _watchRequests.TryGetValue(user, out var isRequested);
                if (!isAsked && !_watchesAllScreens)
                    continue;

                var isWanted = _watchesAllScreens || isRequested;
                if (isWanted != _session.IsWatchingScreen(user))
                    changes.Add((user, isWanted));
            }

            // Our own screen is not among the sharing users: it is watched as its local preview, only when asked
            // for, since watching every screen does not mean paying for a preview of our own
            if (_watchRequests.TryGetValue(_selfId, out var isOwnRequested))
            {
                var isOwnWanted = isOwnRequested && _session.IsScreenShareStarted;
                if (isOwnWanted != _session.IsWatchingScreen(_selfId))
                    changes.Add((_selfId, isOwnWanted));
            }
        }

        foreach (var (user, isWatching) in changes)
        {
            if (isWatching && IsServerAway)
                continue;

            var result = await _session.SetScreenWatchAsync(user, isWatching).ConfigureAwait(false);

            lock (_lock)
            {
                _watchResults[user] = result;

                // Refused: not asked again and again on every round
                if (!result.IsSuccess && isWatching)
                    _watchRequests.Remove(user);
            }

            if (!result.IsSuccess && isWatching)
                LogWatchFailed(Model.Id, user, result.Error);
        }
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
            // Disposed already, which releases the media too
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

        // Our place is kept while the server is away, so it has to learn that we gave it up
        if (isLeaving && _isJoined && _options.LeavesOnClose
            && (_coordinator.ConnectionStatus == CoordinatorState.Connected || _session.IsResumable))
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
