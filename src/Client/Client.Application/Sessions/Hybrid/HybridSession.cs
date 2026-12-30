using System.Collections.Concurrent;
using Client.Core.Settings;
using Shared.Protocol;
using Shared.Enums;
using Shared.Enums.WebRTC;
using Shared.Models.Media;
using Client.Core.Media;
using Client.Core.Coordinator;
using Client.Core.Sessions.Hybrid;
using Client.Core.Users;
using Client.Application.Coordinator;
using Client.Application.Coordinator.Users;
using Client.Application.Ports;
using Microsoft.Extensions.Logging;

namespace Client.Application.Sessions.Hybrid;

public sealed partial class HybridSession : IHybridSession
{
    public HybridSessionModel Model { get; private set; }

    public void SetModel(HybridSessionModel model) => Model = model;

    public HybridSessionState State
    {
        get;
        private set
        {
            // The transport and the reconnect loop both report a connection, from threads of their
            // own. A state raised twice would make the owner start the voice and the screen twice.
            lock (_stateLock)
            {
                if (_isStateSet && field == value)
                    return;

                _isStateSet = true;
                field = value;
            }

            StateChanged?.Invoke(value);
            LogStateChanged(Model.Id, value);
        }
    }

    private readonly Lock _stateLock = new();
    private bool _isStateSet;

    public event Action<HybridSessionState>? StateChanged;

    public event Action<HybridSessionError>? ErrorOccurred;

    private bool IsDisposed { get; set; }

    private readonly IWebRTCTransportFactory _transportFactory;
    private readonly bool _isPlaybackEnabled;
    private IWebRTCTransport _webRTCService;

    /// <summary>
    /// Identifies the DTLS context of this session for the SFU. It changes whenever the local
    /// transport is rebuilt, which is what tells the SFU to recreate its own side.
    /// </summary>
    public string ClientEpoch { get; private set; } = null!;

    private readonly ICoordinatorSession _coordinatorSession;
    private readonly IPeerPlaybackService? _peerPlayback;
    private readonly IVoiceActivityService? _voiceActivity;
    private readonly IScreenWatchService? _screenWatch;

    // Who the transport hears speaking, muted locally or not; the indicator leaves out the muted ones
    private readonly HashSet<int> _speakingUsers = [];
    private readonly Lock _speakingLock = new();

    // Kept here and not in the transport, which is replaced on a reconnect
    private volatile bool _isSoundMuted;
    private readonly ILogger<HybridSession> _logger;

    // The producer our microphone is sent to, or null while the microphone is off
    private OutboundTrack? _voiceOutbound;

    // The producer our screen is sent to, or null while it is not shown
    private OutboundTrack? _screenOutbound;

    // The height our own screen is shown at, 0 while unknown; a capture that starts later gets it too
    private int _screenPreviewHeight;

    // The producer the sound of our screen is sent to, or null while it is not shown or shown silent
    private OutboundTrack? _screenAudioOutbound;

    // What the picture of the running share was offered as: asking to add its sound repeats it
    private OutboundOffer? _screenOffer;

    public event Action<int, bool>? ScreenShareChanged;
    public event Action<int>? ScreenShareRestarting;

    // Users whose screen we watch, ourselves included; read for every frame on the threads of the tracks
    // The screens we watch, each with whether it comes with its sound
    private readonly ConcurrentDictionary<int, bool> _watchedScreens = new();

    // How the screens and cameras of others are sent, as announced, and our own as the SFU took them
    private readonly ConcurrentDictionary<(int UserId, MediaSourceType Source), VideoStreamInfo> _videoStreams = new();

    public event Action<int, bool>? ScreenWatchChanged;

    public event Action<int, MediaSourceType, RawVideoFrame>? VideoFrameReady;

    public event Action<int, MediaSourceType, VideoDecoding>? VideoDecodingChanged;

    public event Action<int, MediaSourceType, IVideoSurface?>? VideoSurfaceChanged;

    public event Action<TransportStatsSample>? StatsSampled;

    public event Action<MediaPerfReport>? PerfSampled;

    /// <summary>
    /// The sound of each voice we receive, by user, while <see cref="SetAudioReceiving"/> asks for it: kept over
    /// the reconnects. Raised on the audio thread of the transport, which plays the voices: a handler must not
    /// block.
    /// </summary>
    public event ReceivedAudioHandler? AudioReceived;

    /// <summary>
    /// The sound of each screen we watch, by the user who shows it, in stereo, while <see cref="SetAudioReceiving"/>
    /// asks for it; raised as <see cref="AudioReceived"/> is.
    /// </summary>
    public event ReceivedAudioHandler? ScreenAudioReceived;

    /// <summary>
    /// Every encoded picture of a screen or a camera we watch, before its decoder. Raised on the thread that delivers
    /// them; the data is only valid during the call.
    /// </summary>
    public event InboundVideoPacketHandler? EncodedVideoReceived;

    // Kept here and not in the transport, which is replaced on a reconnect
    private volatile bool _isAudioReceiving;
    private volatile bool _isVideoDecoding = true;

    public bool IsAudioReceiving => _isAudioReceiving;

    private readonly MediaPerfJournal _perfJournal;

    // What the views counted since the last report, see ReportShown
    private readonly ConcurrentDictionary<(int UserId, MediaSourceType Source), FrameStats> _shown = new();

    private static readonly TimeSpan ReconnectConnectTimeout = TimeSpan.FromSeconds(15);

    // Coming back on its own costs a disconnected transport a moment of silence, a rejoin restarts every stream
    private static readonly TimeSpan TransportRecoveryDelay = TimeSpan.FromSeconds(3);

    private const int ResumeInboundsAttempts = 3;
    private static readonly TimeSpan ResumeInboundsRetryDelay = TimeSpan.FromSeconds(1);

    private readonly Lock _reconnectLock = new();
    private readonly CancellationTokenSource _lifetime = new();

    // The reconnect loop runs; changed under the lock, so that nothing is left to a loop that is just ending
    private volatile bool _isReconnecting;

    // Set from the notifications of the server about the SFU node of the session
    private volatile bool _isWaitingForNode;
    private volatile bool _isRejoinRequired;

    // Set while the reconnect loop gives a disconnected transport the time to come back
    private volatile bool _isRecoveryAwaited;

    // Set when the coordinator is back, so that the attempts start over
    private volatile bool _isCoordinatorRestored;

    // Completed when the node of the session comes back or is replaced, or the coordinator is back, so the
    // reconnect loop does not sit out its pause
    private TaskCompletionSource _reconnectWake = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public HybridSession(
        HybridSessionModel sessionModel,
        ICoordinatorSession coordinatorSession,
        IWebRTCTransportFactory transportFactory,
        ILogger<HybridSession> logger,
        bool isPlaybackEnabled = true,
        IPeerPlaybackService? peerPlayback = null,
        IVoiceActivityService? voiceActivity = null,
        IScreenWatchService? screenWatch = null,
        ILogger<MediaPerfJournal>? perfLogger = null,
        IMediaPerfRecords? perfRecords = null,
        IMediaCapabilities? capabilities = null)
    {
        _capabilities = capabilities;
        Model = sessionModel;
        _perfJournal = new MediaPerfJournal(sessionModel.Id, (ILogger?)perfLogger ?? logger, perfRecords);
        _coordinatorSession = coordinatorSession;
        _transportFactory = transportFactory;
        _logger = logger;
        _isPlaybackEnabled = isPlaybackEnabled;
        _peerPlayback = peerPlayback;
        _voiceActivity = voiceActivity;
        _screenWatch = screenWatch;
        _videoPauses = new HiddenVideoPauses(ApplyVideoPause);
        _webRTCService = CreateTransport();

        _coordinatorSession.HybridSessionUpdated += HandleHybridSessionEvent;
        _coordinatorSession.HybridSessionNodeChanged += HandleNodeEvent;
        _coordinatorSession.StateChanged += OnCoordinatorStateChanged;

        if (_peerPlayback != null)
            _peerPlayback.Changed += OnPeerPlaybackChanged;

        State = HybridSessionState.WaitingForConnection;
    }

    public void Connect(TransportParameters? transportParameters)
    {
        _isResumable = IsResumable;

        if (transportParameters == null)
        {
            _isWaitingForNode = true;
            _isRejoinRequired = true;
            State = HybridSessionState.WaitingForSfuNode;
            ScheduleReconnect("joined while waiting for an SFU node");
            return;
        }

        if (_webRTCService.Connect(transportParameters))
        {
            // Lost and back again while we were joining
            ScheduleResume();
            return;
        }

        State = HybridSessionState.Failed;
        ErrorOccurred?.Invoke(new HybridSessionError(HybridSessionErrorKind.TransportStartFailed));
    }

    /// <summary>
    /// Every transport gets an epoch of its own: the peer connection creates a new certificate with it,
    /// and transport.connect of the SFU accepts a fingerprint only once.
    /// </summary>
    private IWebRTCTransport CreateTransport()
    {
        var transport = _transportFactory.Create(Model.Id, _isPlaybackEnabled);

        // The sender is captured, so that late notifications of a replaced transport are recognized
        transport.ConnectionStateChanged += state => HandleConnectionStatus(transport, state);
        transport.LocalDtlsParametersReady += parameters => SendLocalDtlsParameters(transport, parameters);
        transport.InboundsReady += inboundIds => ResumeInbounds(transport, inboundIds);
        transport.VideoCaptureFailed += (outboundId, reason) =>
        {
            _ = Task.Run(() => HandleCameraCaptureFailedAsync(transport, outboundId, reason));
            OnScreenCaptureFailed(transport, outboundId, reason);
        };
        transport.ScreenSoundFailed += outboundId =>
        {
            if (transport == _webRTCService && !IsDisposed && _screenAudioOutbound?.Id == outboundId)
                ErrorOccurred?.Invoke(new HybridSessionError(HybridSessionErrorKind.ScreenSoundFailed));
        };
        transport.SpeakingChanged += (userId, isSpeaking) => OnSpeakingChanged(transport, userId, isSpeaking);
        transport.MutedSpeakingChanged += isSpeaking =>
        {
            if (transport == _webRTCService && !IsDisposed)
                MutedSpeakingChanged?.Invoke(isSpeaking);
        };
        transport.StatsSampled += sample =>
        {
            if (transport == _webRTCService && !IsDisposed)
                StatsSampled?.Invoke(sample);
        };
        transport.PerfSampled += report =>
        {
            if (transport != _webRTCService || IsDisposed)
                return;

            _perfJournal.Add(WithShown(report));
            PerfSampled?.Invoke(report);
        };
        transport.VideoFrameReady += (userId, source, frame) =>
        {
            if (transport != _webRTCService || IsDisposed)
                return;

            // A paused screen still delivers the frames that were on their way, and our own
            // preview runs whether it is watched or not
            if (source == MediaSourceType.Screen && !_watchedScreens.ContainsKey(userId))
                return;

            if (source == MediaSourceType.Camera && !IsWatchingCamera(userId))
                return;
            VideoFrameReady?.Invoke(userId, source, frame);
        };
        transport.VideoDecodingChanged += (userId, source, decoding) =>
        {
            if (transport == _webRTCService && !IsDisposed)
                VideoDecodingChanged?.Invoke(userId, source, decoding);
        };
        transport.VideoSurfaceChanged += (userId, source, surface) =>
        {
            if (transport == _webRTCService && !IsDisposed)
                VideoSurfaceChanged?.Invoke(userId, source, surface);
        };

        transport.AudioReceived += (userId, samples, sampleRate, channels) =>
        {
            if (transport == _webRTCService && !IsDisposed)
                AudioReceived?.Invoke(userId, samples, sampleRate, channels);
        };
        transport.ScreenAudioReceived += (userId, samples, sampleRate, channels) =>
        {
            if (transport == _webRTCService && !IsDisposed && _watchedScreens.ContainsKey(userId))
                ScreenAudioReceived?.Invoke(userId, samples, sampleRate, channels);
        };
        transport.EncodedVideoReceived += (userId, source, packet) =>
        {
            if (transport != _webRTCService || IsDisposed)
                return;

            // As for the decoded pictures: a stream let go still delivers what was on its way
            if (source == MediaSourceType.Screen && !_watchedScreens.ContainsKey(userId))
                return;

            if (source == MediaSourceType.Camera && !IsWatchingCamera(userId))
                return;

            EncodedVideoReceived?.Invoke(userId, source, packet);
        };

        if (!_isVideoDecoding)
            transport.SetVideoDecoding(false);

        // A new transport plays everything, while the user may have silenced the voices
        transport.SetInboundVoiceMuted(_isSoundMuted);

        if (_isAudioReceiving)
            transport.SetAudioReceiving(true);

        ClientEpoch = Guid.NewGuid().ToString("N");

        return transport;
    }

    /// <summary>
    /// Hands our certificate fingerprint to the SFU. The transport stays unusable until this
    /// reaches the server, because the SFU verifies the peer certificate against it.
    /// </summary>
    private async void SendLocalDtlsParameters(IWebRTCTransport transport, DtlsParameters dtlsParameters)
    {
        try
        {
            var result = await _coordinatorSession.ConnectHybridSessionTransport(Model.Id, dtlsParameters);

            if (transport != _webRTCService)
                return;

            if (result.IsSuccess)
            {
                LogDtlsAccepted(Model.Id);
                return;
            }

            // A rejection is reported to the user by the subscriber of RequestRejected
            if (!result.IsRejected && IsServerConnected)
                ErrorOccurred?.Invoke(new HybridSessionError(HybridSessionErrorKind.DtlsParametersRejected, result.Error.ToString()));

            ScheduleReconnect($"the SFU rejected the DTLS parameters: {result.Error}");
        }
        catch (Exception exception)
        {
            if (transport != _webRTCService)
                return;

            ErrorOccurred?.Invoke(new HybridSessionError(HybridSessionErrorKind.DtlsParametersSendFailed, exception.Message));
            ScheduleReconnect($"failed to send the DTLS parameters: {exception.Message}");
        }
    }

    /// <summary>
    /// Lets the SFU start the tracks the transport is ready for. A track stays silent until this
    /// reaches the server, so a request that got no answer is repeated.
    /// </summary>
    private async void ResumeInbounds(IWebRTCTransport transport, IReadOnlyList<string> inboundIds)
    {
        foreach (var inboundId in inboundIds)
            _unstartedInbounds[inboundId] = true;

        try
        {
            for (var attempt = 1; attempt <= ResumeInboundsAttempts; attempt++)
            {
                // The tracks of a replaced transport are gone on the SFU as well
                if (transport != _webRTCService || IsDisposed)
                    return;

                var result = await _coordinatorSession.ResumeInboundsInHybridSession(Model.Id, inboundIds);

                if (result.IsSuccess)
                {
                    foreach (var inboundId in inboundIds)
                        _unstartedInbounds.TryRemove(inboundId, out _);
                    return;
                }

                LogResumeInboundsFailed(Model.Id, result.Error, attempt);

                if (result.Error is not (ErrorCode.TimedOut or ErrorCode.SFUError or ErrorCode.Internal))
                    return;

                await Task.Delay(ResumeInboundsRetryDelay, _lifetime.Token);
            }
        }
        catch (OperationCanceledException)
        {
            // Cancelled on purpose: nothing is left to do
        }
        catch (Exception exception)
        {
            // Raised from an event of the transport, where nobody would see the failure
            LogResumeInboundsStopped(exception, Model.Id);
        }
    }

    public Task<RequestResult> StartVoiceShareAsync(string? inputDeviceId, double inputVolume,
        VoiceGateOptions? voiceGate, NoiseSuppressionLevel noiseSuppression, bool isEchoCancellationEnabled,
        bool isAutoGainControlEnabled, bool isMuted = false) =>
        StartVoiceShareAsync(new DeviceAudioInput(inputDeviceId), inputVolume, voiceGate, noiseSuppression,
            isEchoCancellationEnabled, isAutoGainControlEnabled, isMuted);

    /// <summary>
    /// Offers a voice, has the SFU make its producer and starts sending <paramref name="input"/> to it.
    /// Besides the microphone this takes a looped file or a tone, which is what the test bot sends.
    /// </summary>
    public async Task<RequestResult> StartVoiceShareAsync(AudioInput input, double inputVolume,
        VoiceGateOptions? voiceGate = null, NoiseSuppressionLevel noiseSuppression = NoiseSuppressionLevel.Moderate,
        bool isEchoCancellationEnabled = false, bool isAutoGainControlEnabled = true, bool isMuted = false)
    {
        if (_voiceOutbound != null)
            return RequestResult.Success;

        var transport = _webRTCService;
        var (result, outbound) = await StartOutboundAsync(transport,
            new AudioOutboundStart(MediaSourceType.Microphone, input, inputVolume, voiceGate, noiseSuppression,
                isEchoCancellationEnabled, isAutoGainControlEnabled),
            offer => _coordinatorSession.StartVoiceShareInHybridSession(Model.Id,
                offer with { Settings = SoundSettingsOf(MediaSourceType.Microphone) }),
            () => _coordinatorSession.StopVoiceShareInHybridSession(Model.Id));

        if (outbound == null)
        {
            LogStartSendingFailed(Model.Id, input);
            return result.IsSuccess ? ErrorCode.Internal : result;
        }

        _voiceOutbound = outbound;
        IsMicrophoneMuted = false;
        ApplyOutboundMute();
        LogVoiceStarted(Model.Id, outbound.SSRC);

        // Silenced here whatever the server answers, the others only see it later in that case
        if (isMuted)
            await SetMicrophoneMutedAsync(true);

        return RequestResult.Success;
    }

    public async Task<RequestResult> StopVoiceShareAsync()
    {
        var outbound = _voiceOutbound;

        if (outbound == null)
            return RequestResult.Success;

        _voiceOutbound = null;
        IsMicrophoneMuted = true;
        _webRTCService.StopOutbound(outbound.Id);
        LogVoiceStopped(Model.Id);

        return await _coordinatorSession.StopVoiceShareInHybridSession(Model.Id);
    }

    /// <summary>Starts or stops <see cref="AudioReceived"/>.</summary>
    /// <returns>False where the transport cannot hand the voices out, such as a libwebrtc built before 0.8.2.</returns>
    public bool SetAudioReceiving(bool isReceiving)
    {
        _isAudioReceiving = isReceiving;
        var isSupported = _webRTCService.SetAudioReceiving(isReceiving);

        if (!isSupported)
            _isAudioReceiving = false;

        return isSupported;
    }

    /// <summary>
    /// Decodes the screens and cameras we watch into <see cref="VideoFrameReady"/>, or only hands them out encoded
    /// (<see cref="EncodedVideoReceived"/>); kept over the reconnects. On by default.
    /// </summary>
    public void SetVideoDecoding(bool isDecoding)
    {
        _isVideoDecoding = isDecoding;
        _webRTCService.SetVideoDecoding(isDecoding);
    }

    /// <summary>Asks the user for a keyframe of their screen or camera, for a decoder of the host that starts.</summary>
    /// <returns>False when we do not receive it.</returns>
    public bool RequestKeyFrame(int userId, MediaSourceType sourceType) =>
        _webRTCService.RequestKeyFrame(userId, sourceType);

    public bool IsVoiceStarted => _voiceOutbound != null;

    public bool IsScreenShareStarted => _screenOutbound != null;

    public string? LastCaptureFailure => _webRTCService.LastCaptureFailure;

    public async Task<RequestResult> StartScreenShareAsync(VideoInput input, ScreenShareSettings settings,
        AudioInput? audioInput = null)
    {
        if (_screenOutbound != null)
            return RequestResult.Success;

        Interlocked.Exchange(ref _failedScreenId, null);
        var transport = _webRTCService;
        RequestResult result = ErrorCode.UnsupportedMedia;
        var isPublished = false;
        OutboundStart[] starts = audioInput != null
            ? [ScreenStart(input, settings), new AudioOutboundStart(MediaSourceType.Screen, audioInput)]
            : [ScreenStart(input, settings)];

        var tracks = await transport.StartOutboundsAsync(starts, async offers =>
        {
            // Without the picture there is no share; the sound alone goes out with it or not at all
            if (offers[0] is not { } offer)
                return null;

            offer = offer with { Settings = StreamSettingsOf(MediaSourceType.Screen, input, settings) };
            var (requestResult, outbounds) = await _coordinatorSession.StartScreenShareInHybridSession(Model.Id, offer,
                offers.Count > 1 && offers[1] is { } audioOffer
                    ? audioOffer with { Settings = SoundSettingsOf(MediaSourceType.Screen) }
                    : null);
            result = requestResult;

            if (!requestResult.IsSuccess || outbounds == null)
                return null;

            isPublished = true;
            _screenOffer = offer;
            return [outbounds.Video, outbounds.Audio];
        });

        // The transport was rebuilt in the meantime, and the rejoin released the producer with it
        if (tracks[0] is not { } outbound || transport != _webRTCService)
        {
            LogScreenShareStartFailed(Model.Id, input);

            if (isPublished)
                await _coordinatorSession.StopScreenShareInHybridSession(Model.Id);

            return result.IsSuccess ? ErrorCode.UnsupportedMedia : result;
        }

        SetVideoStream(outbound.UserId, MediaSourceType.Screen, outbound.ToStreamInfo());
        _screenOutbound = outbound;
        LogScreenShareStarted(Model.Id, outbound.SSRC);
        transport.SetOutboundPreviewShown(outbound.Id, IsScreenPreviewWanted(outbound.UserId));
        transport.SetOutboundPreviewHeight(outbound.Id, Volatile.Read(ref _screenPreviewHeight));

        // The picture goes out without the sound rather than not at all
        if (audioInput != null)
        {
            if (tracks.Count > 1 && tracks[1] is { } audioOutbound)
            {
                _screenAudioOutbound = audioOutbound;
                LogScreenAudioStarted(Model.Id, audioOutbound.SSRC);
            }
            else
                LogScreenAudioStartFailed(Model.Id, audioInput);
        }

        ScreenShareChanged?.Invoke(outbound.UserId, true);

        // Failed before it was known here as our screen
        if (TakeScreenFailure())
        {
            await StopScreenShareAsync();
            return ErrorCode.UnsupportedMedia;
        }

        return RequestResult.Success;
    }

    // The video whose capture failed, until the share it belongs to is stopped
    private string? _failedScreenId;

    // Why it failed, told with the stop
    private string? _failedScreenReason;

    // Noted on the thread of the transport: a share that is still starting then finds it and stops itself
    private void OnScreenCaptureFailed(IWebRTCTransport transport, string outboundId, string? reason)
    {
        if (IsDisposed || transport != _webRTCService)
            return;

        // Before the id, which the one who takes the failure reads first
        Volatile.Write(ref _failedScreenReason, reason);
        Interlocked.Exchange(ref _failedScreenId, outboundId);

        if (TakeScreenFailure())
            _ = Task.Run(StopFailedScreenAsync);
    }

    private async Task StopFailedScreenAsync()
    {
        try
        {
            await StopScreenShareAsync();
        }
        catch (Exception exception)
        {
            _logger.LogWarning(exception, "Failed to stop the failed screen share in session {SessionId}", Model.Id);
        }

        ErrorOccurred?.Invoke(new HybridSessionError(HybridSessionErrorKind.ScreenCaptureFailed,
            Volatile.Read(ref _failedScreenReason)));
    }

    /// <summary>Whether our running screen has failed; true for one caller alone, who then stops it.</summary>
    private bool TakeScreenFailure() =>
        Volatile.Read(ref _failedScreenId) is { } failed && failed == _screenOutbound?.Id &&
        Interlocked.CompareExchange(ref _failedScreenId, null, failed) == failed;

    private VideoOutboundStart ScreenStart(VideoInput input, ScreenShareSettings settings) =>
        new(MediaSourceType.Screen, SendCodecOf(MediaSourceType.Screen, input, settings), input,
            ForStart(MediaSourceType.Screen, input, settings, VideoSettings.Current));

    /// <summary>
    /// The settings of a start with H.264 High allowed where the user keeps it on and the server takes it;
    /// the encoder then makes it if it can.
    /// </summary>
    public void ReportShown(int userId, MediaSourceType source, FrameStats frames) => _shown[(userId, source)] = frames;

    // Each count is taken once: a picture that is no longer drawn leaves none behind
    private MediaPerfReport WithShown(MediaPerfReport report) => report with
    {
        Streams = report.Streams.Select(stream =>
            !stream.IsOwn && _shown.TryRemove((stream.UserId, stream.SourceType), out var frames)
                ? stream with { Shown = frames }
                : stream).ToList()
    };

    // With the codec it really goes out in, which the automatic bitrate depends on
    private ScreenShareSettings ForStart(MediaSourceType source, VideoInput input, ScreenShareSettings settings,
        VideoSettings preferences) => settings with
    {
        Codec = SendCodecOf(source, input, settings),
        IsH264HighAllowed = preferences.IsH264HighEncodingEnabled && HasServerFeature(ServerFeatures.H264High)
    };

    /// <summary>
    /// Offers one track, has the SFU make its producer by <paramref name="request"/> and starts sending it.
    /// A producer the transport then could not send to is stopped on the server.
    /// </summary>
    private static async Task<(RequestResult Result, OutboundTrack? Outbound)> StartOutboundAsync(
        IWebRTCTransport transport, OutboundStart start,
        Func<OutboundOffer, Task<RequestResult<OutboundTrack>>> request, Func<Task<RequestResult>> stop)
    {
        RequestResult result = ErrorCode.UnsupportedMedia;
        var isPublished = false;

        var tracks = await transport.StartOutboundsAsync([start], async offers =>
        {
            if (offers[0] is not { } offer)
                return null;

            var (requestResult, outbound) = await request(offer);
            result = requestResult;

            if (!requestResult.IsSuccess || outbound == null)
                return null;

            isPublished = true;
            return [outbound];
        });

        if (tracks[0] is { } started)
            return (RequestResult.Success, started);

        if (isPublished)
            await stop();

        return (result.IsSuccess ? ErrorCode.UnsupportedMedia : result, null);
    }

    public async Task<RequestResult> ChangeScreenShareAsync(VideoInput input, ScreenShareSettings settings,
        AudioInput? audioInput = null)
    {
        var outbound = _screenOutbound;
        var audioOutbound = _screenAudioOutbound;

        if (outbound == null)
            return await StartScreenShareAsync(input, settings, audioInput);

        var transport = _webRTCService;

        // The branch is built anew on the same producer, so the viewers keep receiving it. One it cannot take,
        // as the encoder or its H.264 profile changed, starts the share anew; so does another codec or resending
        if (_screenOffer?.Settings != StreamSettingsOf(MediaSourceType.Screen, input, settings) ||
            !transport.ReplaceOutbound(outbound, input,
                ForStart(MediaSourceType.Screen, input, settings, VideoSettings.Current)))
        {
            LogScreenShareStartFailed(Model.Id, input);
            await StopScreenShareAsync(isRestarting: true);
            return await StartScreenShareAsync(input, settings, audioInput);
        }

        LogScreenShareChanged(Model.Id, outbound.SSRC);
        transport.SetOutboundPreviewShown(outbound.Id, IsScreenPreviewWanted(outbound.UserId));
        transport.SetOutboundPreviewHeight(outbound.Id, Volatile.Read(ref _screenPreviewHeight));

        // A sound that is dropped stays muted on its producer until the share ends
        if (audioOutbound != null)
        {
            if (audioInput != null)
                transport.SetOutboundInput(audioOutbound.Id, audioInput, NoiseSuppressionLevel.Off, false, false);

            transport.SetOutboundMuted(audioOutbound.Id, audioInput == null);
        }
        else if (audioInput != null)
            await AddScreenAudioAsync(outbound, audioInput);

        return RequestResult.Success;
    }

    /// <summary>
    /// Gives a running share the sound it was started without: offered in a section of its own, the server
    /// adds it to the share and hands it to those who watch, so the picture goes on meanwhile.
    /// </summary>
    private async Task AddScreenAudioAsync(OutboundTrack outbound, AudioInput audioInput)
    {
        var transport = _webRTCService;

        if (_screenOffer is not { } screenOffer)
        {
            LogScreenAudioStartFailed(Model.Id, audioInput);
            return;
        }

        var tracks = await transport.StartOutboundsAsync([new AudioOutboundStart(MediaSourceType.Screen, audioInput)],
            async offers =>
            {
                // Stopped, or moved to a new transport that starts it anew, in the meantime
                if (offers[0] is not { } offer || _screenOutbound != outbound || transport != _webRTCService)
                    return null;

                var (result, outbounds) = await _coordinatorSession.StartScreenShareInHybridSession(Model.Id,
                    screenOffer, offer with { Settings = SoundSettingsOf(MediaSourceType.Screen) });

                // A server that cannot add it leaves the share silent rather than restarting it under its viewers
                return result.IsSuccess && outbounds?.Audio is { } audio ? [audio] : null;
            });

        if (tracks[0] is not { } audioOutbound)
        {
            LogScreenAudioStartFailed(Model.Id, audioInput);
            return;
        }

        // Stopped meanwhile: the sound goes with the share
        if (_screenOutbound != outbound || transport != _webRTCService)
        {
            transport.StopOutbound(audioOutbound.Id);
            return;
        }

        _screenAudioOutbound = audioOutbound;
        LogScreenAudioStarted(Model.Id, audioOutbound.SSRC);
    }

    public Task<RequestResult> StopScreenShareAsync() => StopScreenShareAsync(isRestarting: false);

    private async Task<RequestResult> StopScreenShareAsync(bool isRestarting)
    {
        var outbound = _screenOutbound;

        if (outbound == null)
            return RequestResult.Success;

        _screenOutbound = null;
        _webRTCService.StopOutbound(outbound.Id);

        if (Interlocked.Exchange(ref _screenAudioOutbound, null) is { } audioOutbound)
            _webRTCService.StopOutbound(audioOutbound.Id);

        LogScreenShareStopped(Model.Id);
        if (isRestarting)
            ScreenShareRestarting?.Invoke(outbound.UserId);

        SetScreenWatched(outbound.UserId, false);
        ScreenShareChanged?.Invoke(outbound.UserId, false);

        return await _coordinatorSession.StopScreenShareInHybridSession(Model.Id, isRestarting);
    }

    public bool IsWatchingScreen(int userId) => _watchedScreens.ContainsKey(userId);

    public VideoStreamInfo GetVideoStream(int userId, MediaSourceType source)
    {
        var stream = _videoStreams.GetValueOrDefault((userId, source)) ?? new VideoStreamInfo();

        // An older server does not tell the codec: there it is the one of the session
        return stream.Codec != WebRTCVideoCodecs.Undefined
            ? stream
            : stream with { Codec = source == MediaSourceType.Camera ? Model.Media.CameraCodec : Model.Media.ScreenCodec };
    }

    public void SetVideoStream(int userId, MediaSourceType source, VideoStreamInfo? stream) =>
        _videoStreams[(userId, source)] = stream ?? new VideoStreamInfo();

    /// <summary>
    /// Tells the height our own screen is shown at, in pixels, so that its preview is made no larger;
    /// 0 for the size of the capture.
    /// </summary>
    public void SetScreenPreviewHeight(int height)
    {
        if (Interlocked.Exchange(ref _screenPreviewHeight, height) == height)
            return;

        if (_screenOutbound is { } screen)
            _webRTCService.SetOutboundPreviewHeight(screen.Id, height);
    }

    public bool HasWatchedScreenAudio(int userId) => _watchedScreens.TryGetValue(userId, out var hasAudio) && hasAudio;

    public Task<RequestResult> SetScreenWatchAsync(int userId, bool isWatching)
    {
        if (userId != _coordinatorSession.GetCurrentUser().Id)
            return EnqueuePeerWork(() => SetPeerScreenWatchAsync(userId, isWatching));

        // Our own screen is not received from the SFU, the frames come from the branch that sends it
        if (isWatching && _screenOutbound == null)
            return Task.FromResult<RequestResult>(ErrorCode.MediaNotActive);

        SetScreenWatched(userId, isWatching);

        return Task.FromResult(RequestResult.Success);
    }

    /// <summary>
    /// Runs in the chain of the peer events, so that a stop of the same screen cannot be handled
    /// while the answer of the server is on its way.
    /// </summary>
    private async Task<RequestResult> SetPeerScreenWatchAsync(int userId, bool isWatching)
    {
        if (IsDisposed)
            return ErrorCode.Internal;

        if (isWatching == _watchedScreens.ContainsKey(userId))
            return RequestResult.Success;

        if (IsServerAway)
        {
            if (isWatching)
                return ErrorCode.NotConnected;

            // The server is told once we are back, see RestoreScreenWatchesAsync
            SetScreenWatched(userId, false);
            return RequestResult.Success;
        }

        var transport = _webRTCService;
        var (result, inbounds) = await _coordinatorSession.SetVideoWatchInHybridSession(Model.Id, userId,
            MediaSourceType.Screen, isWatching);

        if (!isWatching)
        {
            // Hidden whatever the server said: the user asked not to see it
            SetScreenWatched(userId, false);
            LogScreenWatchChanged(Model.Id, userId, false);

            return result;
        }

        if (!result.IsSuccess)
            return result;

        // The transport was rebuilt in the meantime, and the rejoin released the consumer with it
        if (inbounds == null || transport != _webRTCService)
            return ErrorCode.Internal;

        // A track the transport already knows is left alone, which is the case when a paused
        // screen is watched again
        var volume = await GetPeerVolumeAsync(userId, PeerAudioChannel.Screen);
        transport.RegisterInbound(inbounds.Video, volume);

        if (inbounds.Audio != null)
            transport.RegisterInbound(inbounds.Audio, volume);

        SetScreenWatched(userId, true, inbounds.Audio != null);
        LogScreenWatchChanged(Model.Id, userId, true);

        return RequestResult.Success;
    }

    private void SetScreenWatched(int userId, bool isWatched, bool hasAudio = false)
    {
        var isChanged = isWatched ? _watchedScreens.TryAdd(userId, hasAudio) : _watchedScreens.TryRemove(userId, out _);

        if (!isChanged)
            return;

        _screenWatch?.Set(Model.Id, userId, isWatched);

        if (_screenOutbound is { } screen && screen.UserId == userId)
            _webRTCService.SetOutboundPreviewShown(screen.Id, IsScreenPreviewWanted(userId));

        ScreenWatchChanged?.Invoke(userId, isWatched);
    }

    /// <summary>
    /// Forgets what is watched, when the transport that received it goes away.
    /// </summary>
    private void ClearWatchedScreens()
    {
        foreach (var userId in _watchedScreens.Keys)
            SetScreenWatched(userId, false);
    }

    public bool IsMicrophoneMuted { get; private set; } = true;

    public async Task<RequestResult> SetMicrophoneMutedAsync(bool isMuted)
    {
        var outbound = _voiceOutbound;

        if (outbound == null)
            return ErrorCode.MediaNotActive;

        if (isMuted)
        {
            // Silenced locally first: the microphone must go quiet at once, even if the server is slow
            _webRTCService.SetOutboundMuted(outbound.Id, true);
            IsMicrophoneMuted = true;

            return await TellServerAsync(() => _coordinatorSession.SetMicrophoneMuteInHybridSession(Model.Id, true));
        }

        // The SFU drops the voice until the server tells it otherwise
        if (IsServerAway)
            return ErrorCode.NotConnected;

        // Resumed on the server first, so the first words after unmuting are not dropped by a paused producer
        var result = await _coordinatorSession.SetMicrophoneMuteInHybridSession(Model.Id, false);

        if (!result.IsSuccess)
            return result;

        IsMicrophoneMuted = false;
        ApplyOutboundMute();

        return RequestResult.Success;
    }

    public event Action<bool>? MutedSpeakingChanged;

    public bool IsPushToTalkEnabled
    {
        get;
        set
        {
            field = value;
            ApplyOutboundMute();
        }
    }

    public bool IsPushToTalkHeld
    {
        get;
        set
        {
            field = value;
            ApplyOutboundMute();
        }
    }

    /// <summary>
    /// Silences the running microphone here while it is muted, or while push to talk is on and its key is not held.
    /// </summary>
    private void ApplyOutboundMute()
    {
        if (_voiceOutbound is { } outbound)
            _webRTCService.SetOutboundMuted(outbound.Id, IsMicrophoneMuted || (IsPushToTalkEnabled && !IsPushToTalkHeld));
    }

    public bool IsSoundMuted => _isSoundMuted;

    public bool IsAfk { get; private set; }
    public string? AfkReason { get; private set; }

    public async Task<RequestResult> SetAfkAsync(bool isAfk, string? reason)
    {
        IsAfk = isAfk;
        AfkReason = isAfk && !string.IsNullOrWhiteSpace(reason) ? reason.Trim() : null;

        return await TellServerAsync(() => _coordinatorSession.SetAfkInHybridSession(Model.Id, isAfk, AfkReason));
    }

    public async Task<RequestResult> SetMediaSubscriptionAsync(bool voices, bool cameras)
    {
        // Cameras asked for one by one are given up the same way, rather than sent to us all at once
        if (IsCameraOnDemand)
        {
            SetCamerasWanted(cameras);
            cameras = false;
        }

        var result = await _coordinatorSession.SetMediaSubscriptionInHybridSession(Model.Id, voices, cameras);

        // The server drops the inbounds given up without telling: their tracks stop here
        if (result.IsSuccess && (!voices || !cameras))
            await EnqueuePeerWork(() =>
            {
                DropReceivedTracks(voices ? null : MediaSourceType.Microphone, cameras || IsCameraOnDemand ? null : MediaSourceType.Camera);
                return Task.FromResult(true);
            });

        return result;
    }

    public Task<RequestResult> PokeAsync(int userId, string? message) =>
        _coordinatorSession.PokeInHybridSession(Model.Id, userId,
            string.IsNullOrWhiteSpace(message) ? null : message.Trim());

    public async Task<RequestResult> SetSoundMutedAsync(bool isMuted)
    {
        _isSoundMuted = isMuted;
        _webRTCService.SetInboundVoiceMuted(isMuted);

        lock (_speakingLock)
        {
            foreach (var userId in _speakingUsers)
                PublishSpeaking(userId);
        }

        return await TellServerAsync(() => _coordinatorSession.SetSoundMuteInHybridSession(Model.Id, isMuted));
    }

    private void OnSpeakingChanged(IWebRTCTransport transport, int userId, bool isSpeaking)
    {
        if (transport != _webRTCService || IsDisposed)
            return;

        lock (_speakingLock)
        {
            if (isSpeaking)
                _speakingUsers.Add(userId);
            else
                _speakingUsers.Remove(userId);

            PublishSpeaking(userId);
        }
    }

    /// <summary>
    /// Shows a user as speaking unless we muted them or all the voices: a muted user is not heard,
    /// so the indicator would point at nothing. Called under <see cref="_speakingLock"/>.
    /// </summary>
    private void PublishSpeaking(int userId)
    {
        var isMuted = _isSoundMuted || _peerPlayback?.Get(userId, PeerAudioChannel.Voice).IsMuted == true;

        _voiceActivity?.Set(Model.Id, userId, _speakingUsers.Contains(userId) && !isMuted);
    }

    /// <summary>
    /// Forgets who speaks, when the transport that heard it goes away.
    /// </summary>
    private void ClearSpeaking()
    {
        lock (_speakingLock)
        {
            _speakingUsers.Clear();
            _voiceActivity?.Clear(Model.Id);
        }
    }

    public void SetInputVolume(double volume)
    {
        if (_voiceOutbound is { } outbound)
            _webRTCService.SetOutboundVolume(outbound.Id, volume);
    }

    public void SetMicrophoneInput(string? inputDeviceId, NoiseSuppressionLevel noiseSuppression,
        bool isEchoCancellationEnabled, bool isAutoGainControlEnabled)
    {
        if (_voiceOutbound is { } outbound)
            _webRTCService.SetOutboundInput(outbound.Id, new DeviceAudioInput(inputDeviceId), noiseSuppression,
                isEchoCancellationEnabled, isAutoGainControlEnabled);
    }

    public void SetVoiceGate(VoiceGateOptions? voiceGate)
    {
        if (_voiceOutbound is { } outbound)
            _webRTCService.SetVoiceGate(outbound.Id, voiceGate);
    }

    private void HandleConnectionStatus(IWebRTCTransport transport, WebRTCConnectionState state)
    {
        if (IsDisposed || transport != _webRTCService)
            return;

        if (state == WebRTCConnectionState.Connected)
        {
            State = HybridSessionState.Connected;
            return;
        }

        // While reconnecting the loop owns the state, the attempts only report their success
        if (_isReconnecting)
        {
            // Nothing is left to wait for
            if (_isRecoveryAwaited && state is WebRTCConnectionState.Failed or WebRTCConnectionState.Fatal
                    or WebRTCConnectionState.Closed)
                WakeReconnect();
            return;
        }

        switch (state)
        {
            case WebRTCConnectionState.Connecting:
                State = HybridSessionState.WaitingForNegotiation;
                break;
            // ICE often gets over a disconnect by itself, so the first attempt waits for it
            case WebRTCConnectionState.Disconnected:
                ScheduleReconnect($"peer connection state {state}", waitForRecovery: true);
                break;
            case WebRTCConnectionState.Failed:
            case WebRTCConnectionState.Fatal:
            case WebRTCConnectionState.Closed:
                ScheduleReconnect($"peer connection state {state}");
                break;
        }
    }

    /// <summary>
    /// Starts the reconnect loop unless it already runs. Does nothing once the session is closed.
    /// </summary>
    /// <param name="waitForRecovery">
    /// The first attempt waits its pause, for a transport that may come back on its own; otherwise
    /// nothing is left to wait for and it starts at once.
    /// </param>
    private void ScheduleReconnect(string reason, bool waitForRecovery = false)
    {
        lock (_reconnectLock)
        {
            if (IsDisposed || _isReconnecting)
                return;

            LogTransportLost(Model.Id, reason);
            StartReconnectLoop(waitForRecovery);
        }
    }

    /// <summary>
    /// Has the reconnect loop return to our place in the session, if we are back at the server after losing it. A loop
    /// that already runs does it on its next round, or once it ends.
    /// </summary>
    private void ScheduleResume()
    {
        lock (_reconnectLock)
        {
            if (_isReconnecting || !IsResumeDue)
                return;

            StartReconnectLoop(waitForRecovery: false);
        }
    }

    // Called under the lock
    private void StartReconnectLoop(bool waitForRecovery)
    {
        _isReconnecting = true;
        var cancellationToken = _lifetime.Token;
        _ = Task.Run(() => RunReconnectAsync(waitForRecovery, cancellationToken), CancellationToken.None);
    }

    private async Task RunReconnectAsync(bool waitForRecovery, CancellationToken cancellationToken)
    {
        while (true)
        {
            await ReconnectLoopAsync(waitForRecovery, cancellationToken);
            waitForRecovery = false;

            lock (_reconnectLock)
            {
                // The server came back while the loop was ending, or was lost again as we returned
                if (IsResumeDue)
                    continue;

                _isReconnecting = false;
                return;
            }
        }
    }

    private async Task ReconnectLoopAsync(bool waitForRecovery, CancellationToken cancellationToken)
    {
        // The media went on without the server: nothing of it changes while we return to our place
        if (!IsResumeDue || !IsTransportAlive)
            State = _isWaitingForNode ? HybridSessionState.WaitingForSfuNode : HybridSessionState.Reconnecting;

        try
        {
            var wake = _reconnectWake.Task;

            for (var attempt = 1; ; attempt++)
            {
                if (_isWaitingForNode)
                {
                    // The old node may still carry our media, while the server already dropped us from it
                    if (_webRTCService.ConnectionState != WebRTCConnectionState.New)
                        ReplaceTransport(cancellationToken);

                    LogWaitingForNode(Model.Id);
                    State = HybridSessionState.WaitingForSfuNode;

                    // Notifications wake us immediately; periodically recheck in case recovery
                    // arrived before the initial join response or another notification was missed.
                    await PauseAsync(ReconnectBackoff.LongestDelay, wake, cancellationToken);
                    wake = _reconnectWake.Task;

                    // A node that came back starts the attempts over, the first one at once
                    _isWaitingForNode = false;
                    attempt = 1;
                    waitForRecovery = false;
                }

                // Every second of the pause is a second of silence
                var delay = attempt > 1 ? ReconnectBackoff.GetSpreadDelay(attempt)
                    : waitForRecovery ? TransportRecoveryDelay
                    : TimeSpan.Zero;
                _isRecoveryAwaited = attempt == 1 && waitForRecovery;
                await PauseAsync(delay, wake, cancellationToken);
                _isRecoveryAwaited = false;

                if (_isCoordinatorRestored)
                {
                    _isCoordinatorRestored = false;
                    attempt = 1;
                }

                // Taken before the attempt, so that a node coming back during it cuts the next pause short
                wake = _reconnectWake.Task;

                if (_isWaitingForNode)
                    continue;

                if (IsTransportAlive && IsResumeDue)
                {
                    LogReconnectAttemptStarted(Model.Id, attempt);

                    switch (await ResumeAsync(cancellationToken))
                    {
                        case ResumeOutcome.Unanswered:
                            continue;
                        case ResumeOutcome.Refused:
                            _isRejoinRequired = true;
                            break;
                        // Our call goes on from another device of ours: joining would take it back from there
                        case ResumeOutcome.TakenOver:
                            State = HybridSessionState.Failed;
                            return;
                        // Failed meanwhile, which was left to this loop
                        case ResumeOutcome.Resumed when !IsTransportAlive:
                            waitForRecovery = _webRTCService.ConnectionState == WebRTCConnectionState.Disconnected;
                            attempt = 0;
                            continue;
                        case ResumeOutcome.Resumed:
                            State = HybridSessionState.Connected;
                            return;
                    }
                }

                // A disconnected transport may come back on its own during the first pause, unless
                // the server dropped what the node held for us. Without the server it just goes on,
                // and we return to our place once the server is back
                if (IsTransportAlive)
                {
                    LogTransportRecovered(Model.Id);
                    State = HybridSessionState.Connected;
                    return;
                }

                if (State != HybridSessionState.WaitingForSfuNode)
                    State = HybridSessionState.Reconnecting;

                // The coordinator reconnects on its own, and wakes the loop once it is back
                if (_coordinatorSession.ConnectionStatus != CoordinatorState.Connected)
                {
                    LogReconnectAttemptSkipped(Model.Id, attempt);
                    continue;
                }

                LogReconnectAttemptStarted(Model.Id, attempt);

                var (isConnected, fatalResult) = await RejoinAsync(cancellationToken);

                if (isConnected)
                {
                    _isRejoinRequired = false;
                    LogReconnected(Model.Id, attempt);
                    State = HybridSessionState.Connected;
                    return;
                }

                if (fatalResult is { } fatal)
                {
                    // A rejection is reported to the user by the subscriber of RequestRejected
                    if (!fatal.IsRejected)
                        ErrorOccurred?.Invoke(new HybridSessionError(HybridSessionErrorKind.RejoinFailed, fatal.Error.ToString()));

                    State = HybridSessionState.Failed;
                    return;
                }
            }
        }
        catch (OperationCanceledException)
        {
            LogReconnectCanceled(Model.Id);
        }
        catch (Exception exception)
        {
            // Nobody awaits the loop, so a failure would go unnoticed
            LogReconnectStopped(exception, Model.Id);
            State = HybridSessionState.Failed;
        }
    }

    /// <summary>
    /// Waits for <paramref name="delay"/>, or less if <paramref name="wake"/> completes first.
    /// </summary>
    private static async Task PauseAsync(TimeSpan delay, Task wake, CancellationToken cancellationToken)
    {
        using var pause = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);

        await Task.WhenAny(Task.Delay(delay, pause.Token), wake);
        pause.Cancel();

        cancellationToken.ThrowIfCancellationRequested();
    }

    /// <summary>Our tracks and those of the others go on over the transport, and the server has not dropped them.</summary>
    private bool IsTransportAlive => !_isRejoinRequired && !_isWaitingForNode
                                     && _webRTCService.ConnectionState == WebRTCConnectionState.Connected;

    private void OnCoordinatorStateChanged(CoordinatorState state)
    {
        if (state != CoordinatorState.Connected)
        {
            Interlocked.Increment(ref _serverLosses);
            ServerAwayChanged?.Invoke();
            return;
        }

        // An attempt needs the coordinator, so the loop has been skipping them until now
        if (_isReconnecting)
        {
            _isCoordinatorRestored = true;
            WakeReconnect();
        }

        // The loop may be ending just now
        ScheduleResume();
    }

    /// <summary>
    /// Lets the reconnect loop try again right away instead of finishing its pause.
    /// </summary>
    private void WakeReconnect() =>
        Interlocked.Exchange(ref _reconnectWake, new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously))
            .TrySetResult();

    /// <summary>
    /// Replaces the transport and joins again with its new epoch. The server releases our producers
    /// and consumers on a rejoin and creates the consumers again once the new transport connects.
    /// </summary>
    /// <returns>Whether the new transport connected, or the join result that retrying cannot fix.</returns>
    private async Task<(bool IsConnected, RequestResult? FatalResult)> RejoinAsync(
        CancellationToken cancellationToken)
    {
        var transport = ReplaceTransport(cancellationToken);

        var losses = Volatile.Read(ref _serverLosses);
        RequestResult result;
        TransportParameters? parameters;

        try
        {
            if (Model.CallId is { } callId && IsServerLossUnhandled
                && await ReenterCallAsync(callId) is { } refusal)
                (result, parameters) = (refusal, null);
            else
                (result, parameters) = await _coordinatorSession.JoinHybridSession(Model.Id, ClientEpoch,
                    IsCameraOnDemand, DecodedCodecs, ReceiveSettings, IsResumable);

            if (result.IsSuccess)
            {
                _isResumable = IsResumable;

                if (IsServerLossUnhandled)
                    await ReloadPeersAsync();

                CompleteServerLosses(losses);
            }
        }
        catch (Exception exception)
        {
            LogRejoinFailed(Model.Id, exception.Message);
            return (false, null);
        }

        cancellationToken.ThrowIfCancellationRequested();

        if (result.IsSuccess && parameters == null)
        {
            _isWaitingForNode = true;
            State = HybridSessionState.WaitingForSfuNode;
            return (false, null);
        }

        if (!result.IsSuccess || parameters == null)
        {
            LogRejoinRejected(Model.Id, result.Error);

            return result.Error is null or ErrorCode.Internal or ErrorCode.TimedOut or ErrorCode.SFUError
                or ErrorCode.SFUUnavailable
                ? (false, null)
                : (false, result);
        }

        if (!transport.Connect(parameters))
        {
            LogNewTransportFailed(Model.Id);
            return (false, null);
        }

        return (await transport.WaitUntilConnectedAsync(ReconnectConnectTimeout, cancellationToken), null);
    }

    private IWebRTCTransport ReplaceTransport(CancellationToken cancellationToken)
    {
        IWebRTCTransport previous;
        IWebRTCTransport transport;

        lock (_reconnectLock)
        {
            // Checked under the lock, so that a transport is never created after Dispose took the last one
            cancellationToken.ThrowIfCancellationRequested();

            previous = _webRTCService;
            transport = CreateTransport();
            _webRTCService = transport;
        }

        ReplayVideoPauses(transport);
        _unstartedInbounds.Clear();

        // The producer belonged to the old transport, the owner starts the voice again once connected
        _voiceOutbound = null;
        IsMicrophoneMuted = true;

        // Same for the screen: the owner shows it again once connected
        _screenAudioOutbound = null;
        _screenOffer = null;
        _cameraOutbound = null;
        foreach (var userId in _cameraUsers.Keys)
            SetCameraActive(userId, false);

        if (Interlocked.Exchange(ref _screenOutbound, null) is { } screen)
            ScreenShareChanged?.Invoke(screen.UserId, false);

        // The consumers of the screens we watched are gone as well, the owner asks for them again
        ClearWatchedScreens();

        previous.Dispose();

        // The old transport reports its silence after it was replaced, which is ignored
        ClearSpeaking();

        return transport;
    }

    public void Dispose()
    {
        IWebRTCTransport transport;

        lock (_reconnectLock)
        {
            if (IsDisposed)
                return;

            IsDisposed = true;
            _lifetime.Cancel();
            transport = _webRTCService;
        }

        // Otherwise a closed session keeps handling notifications against a disposed transport
        _coordinatorSession.HybridSessionUpdated -= HandleHybridSessionEvent;
        _coordinatorSession.HybridSessionNodeChanged -= HandleNodeEvent;
        _coordinatorSession.StateChanged -= OnCoordinatorStateChanged;

        if (_peerPlayback != null)
            _peerPlayback.Changed -= OnPeerPlaybackChanged;

        transport.Dispose();
        _videoPauses.Dispose();
        ClearSpeaking();
        ClearWatchedScreens();
        ForgetCameras();
        LogClosed(Model.Id);
    }
}
