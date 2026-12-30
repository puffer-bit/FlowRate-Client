using Client.Core.Coordinator;
using Client.Core.Settings;
using Shared.Models.Media;
using Client.Core.Media;
using Client.Core.Sessions.Hybrid;
using Client.Application.Ports;

namespace Client.Application.Sessions.Hybrid;

public interface IHybridSession : IDisposable
{
    HybridSessionModel Model { get; }

    /// <summary>Takes the session as the server changed it: the tracks started after it follow its media settings.</summary>
    void SetModel(HybridSessionModel model);
    
    HybridSessionState State { get; }
    
    event Action<HybridSessionState> StateChanged;
    
    event Action<HybridSessionError>? ErrorOccurred;
    
    /// <summary>
    /// Identifies the DTLS context of this session, sent with the join request. It changes when the
    /// session rebuilds its transport after a failure and rejoins on its own.
    /// </summary>
    string ClientEpoch { get; }

    /// <summary>
    /// The session goes on without the server for a while: it is joined as one we return to, and after a lost
    /// connection we take our place there again on the same transport.
    /// </summary>
    bool IsResumable { get; }

    /// <summary>
    /// The server is lost, or back without knowing it of this session yet, while the media goes on. Stops and mutes
    /// hold here at once and reach it later; whatever needs its answer, such as a start or an unmute, is refused with
    /// <see cref="Shared.Enums.ErrorCode.NotConnected"/>. Always false when <see cref="IsResumable"/> is.
    /// </summary>
    bool IsServerAway { get; }

    /// <summary>Raised when <see cref="IsServerAway"/> may have changed, on any thread.</summary>
    event Action? ServerAwayChanged;

    /// <summary>
    /// Raised once the server is back after a loss, with everyone in the session now. Whatever the server tells later
    /// comes after it. Raised on the socket thread.
    /// </summary>
    event Action<HybridSessionPeersRestored>? PeersRestored;

    /// <summary>
    /// Raised after we returned to our place in the session, and the tracks of the others are in step with the server.
    /// Ours are brought in step by <see cref="RestoreOwnTracksAsync"/>. Raised on any thread.
    /// </summary>
    event Action? Resumed;

    /// <summary>
    /// Compares our tracks with those the server had as we returned: one it has lost stops here, one we stopped
    /// meanwhile stops there, and it learns of a microphone muted meanwhile. Not to be run next to a start or a stop.
    /// </summary>
    Task RestoreOwnTracksAsync();

    /// <summary>A join without transport enters the session while waiting for an SFU node.</summary>
    void Connect(TransportParameters? transportParameters);
    
    /// <summary>
    /// Asks the SFU for a voice producer and starts sending the microphone to it.
    /// </summary>
    /// <param name="inputDeviceId">Capture device, or null for the system default one.</param>
    /// <param name="inputVolume">Gain applied to the microphone before encoding.</param>
    /// <param name="voiceGate">
    /// How the voice gate of the microphone decides, or null to send it all the time.
    /// </param>
    /// <param name="noiseSuppression">How much background noise is taken out of the microphone.</param>
    /// <param name="isEchoCancellationEnabled">
    /// Whether the voices played on the speakers are taken out of the microphone.
    /// </param>
    /// <param name="isAutoGainControlEnabled">Whether a quiet microphone is brought up to the level of speech.</param>
    /// <param name="isMuted">Starts muted, so that nothing is heard before the mute is put back.</param>
    Task<RequestResult> StartVoiceShareAsync(string? inputDeviceId, double inputVolume,
        VoiceGateOptions? voiceGate, NoiseSuppressionLevel noiseSuppression, bool isEchoCancellationEnabled,
        bool isAutoGainControlEnabled, bool isMuted = false);

    /// <summary>
    /// Same as the microphone overload, but sends any <paramref name="input"/>: a looped file or a tone as well.
    /// </summary>
    Task<RequestResult> StartVoiceShareAsync(AudioInput input, double inputVolume,
        VoiceGateOptions? voiceGate = null, NoiseSuppressionLevel noiseSuppression = NoiseSuppressionLevel.Moderate,
        bool isEchoCancellationEnabled = false, bool isAutoGainControlEnabled = true, bool isMuted = false);

    Task<RequestResult> StopVoiceShareAsync();

    /// <summary>
    /// Whether our microphone has a producer on the SFU, muted or not.
    /// </summary>
    bool IsVoiceStarted { get; }

    bool IsMicrophoneMuted { get; }

    /// <summary>
    /// Mutes or unmutes the microphone. The producer is paused on the SFU rather than closed, so
    /// unmuting is instant and the listeners keep their consumers.
    /// </summary>
    Task<RequestResult> SetMicrophoneMutedAsync(bool isMuted);

    /// <summary>
    /// Push to talk: the microphone, on as the server sees it, sends only while <see cref="IsPushToTalkHeld"/>.
    /// The others see it on and hear silence, as with a closed voice gate.
    /// </summary>
    bool IsPushToTalkEnabled { get; set; }

    /// <summary>The key of push to talk is held.</summary>
    bool IsPushToTalkHeld { get; set; }

    /// <summary>
    /// Raised with true when we keep talking while the microphone is muted or push to talk is not held,
    /// and with false once we stop. Raised on any thread.
    /// </summary>
    event Action<bool>? MutedSpeakingChanged;

    /// <summary>
    /// Whether the voices of the session are silenced. Kept over a reconnect, unlike the server,
    /// which has to be told again.
    /// </summary>
    bool IsSoundMuted { get; }

    /// <summary>
    /// Silences or brings back the voices of everybody, and tells the server, which shows it to the
    /// others. The sound of a shown screen plays on. The voices change here whatever the server answers.
    /// </summary>
    Task<RequestResult> SetSoundMutedAsync(bool isMuted);

    /// <summary>
    /// Whether we are away from the keyboard, and the reason we gave. Kept over a reconnect, unlike the server,
    /// which has to be told again.
    /// </summary>
    bool IsAfk { get; }
    string? AfkReason { get; }

    /// <summary>Tells the others that we are away, and why, or that we are back; kept here whatever the server answers.</summary>
    Task<RequestResult> SetAfkAsync(bool isAfk, string? reason);

    /// <summary>
    /// Asks the server for the voices and the cameras of the others, or gives them up: a person receives them from
    /// joining on, a bot only after asking. The tracks of a kind given up stop here once the server answers. The
    /// server forgets it with the transport, so it is asked again after a rejoin.
    /// </summary>
    Task<RequestResult> SetMediaSubscriptionAsync(bool voices, bool cameras);

    /// <summary>Pokes another peer of the session, with a message if there is one.</summary>
    Task<RequestResult> PokeAsync(int userId, string? message);

    /// <summary>
    /// Asks the SFU for a screen producer and starts sending <paramref name="input"/> to it.
    /// </summary>
    /// <param name="settings">The size and the frame rate the picture is sent with.</param>
    /// <param name="audioInput">
    /// The sound sent along with the picture, or null to share it silent. A sound that cannot be
    /// captured is left out, and the picture is sent anyway.
    /// </param>
    Task<RequestResult> StartScreenShareAsync(VideoInput input, ScreenShareSettings settings,
        AudioInput? audioInput = null);

    /// <summary>
    /// Shows another source or with other settings on the producer of the running share, so that
    /// the viewers keep watching it. Starts a new share where there is none, or where a sound is
    /// added to a share that went out silent.
    /// </summary>
    /// <param name="audioInput">The sound sent along, or null to mute it.</param>
    Task<RequestResult> ChangeScreenShareAsync(VideoInput input, ScreenShareSettings settings,
        AudioInput? audioInput = null);

    Task<RequestResult> StopScreenShareAsync();

    /// <summary>
    /// Whether our screen has a producer on the SFU. A transport that is rebuilt takes it away.
    /// </summary>
    bool IsScreenShareStarted { get; }

    /// <summary>
    /// Why the last capture of our screen or camera failed to start, such as the error of the encoder; null when
    /// not known. Read right after a start that failed with <see cref="Client.Core.Coordinator.ErrorCode.UnsupportedMedia"/>.
    /// </summary>
    string? LastCaptureFailure => null;

    bool IsCameraStarted { get; }
    IReadOnlyCollection<int> CameraUsers { get; }
    event Action<int, bool>? CameraChanged;
    Task<RequestResult> StartCameraAsync(VideoInput input, ScreenShareSettings settings);
    Task<RequestResult> StopCameraAsync();

    /// <summary>
    /// Sends another camera instead of the one sent now, such as the other side of a phone. Where the
    /// capture cannot switch while it runs, the camera is stopped and started again with
    /// <paramref name="settings"/>.
    /// </summary>
    Task<RequestResult> SwitchCameraAsync(VideoInput input, ScreenShareSettings settings);

    /// <summary>
    /// Whether the camera of the user is received and shown. One that comes is watched, unless this device does not
    /// decode it.
    /// </summary>
    bool IsWatchingCamera(int userId);

    /// <summary>
    /// Shows the camera of a user or hides it: the server stops sending a hidden one where it has cameras on request
    /// (<see cref="IsCameraOnDemand"/>).
    /// </summary>
    void SetCameraWatch(int userId, bool isWatching);

    /// <summary>
    /// We ask for each camera we watch rather than get them all: the server can, and we are not a bot, which gets the
    /// cameras by <see cref="SetMediaSubscriptionAsync"/>. Told to the server with each join.
    /// </summary>
    bool IsCameraOnDemand => false;

    /// <summary>
    /// The video codecs this device decodes, whatever the settings, told to the others with each join; null when not
    /// known. The first call may take a while.
    /// </summary>
    IReadOnlyList<Shared.Enums.WebRTC.WebRTCVideoCodecs>? DecodedCodecs => null;

    /// <summary>How the server sends us the streams of the others, told when we join.</summary>
    Shared.Models.Media.InboundStreamSettings ReceiveSettings => new();

    /// <summary>
    /// The server sends our streams the way we ask, so the codec and the resending are ours to choose; otherwise they
    /// are those of the session.
    /// </summary>
    bool CanChooseStreamSettings => false;

    /// <summary>The codec a screen or a camera of ours would be sent in with the settings.</summary>
    VideoCodec GetSendCodec(MediaSourceType source, ScreenShareSettings settings) => VideoCodec.H264;

    /// <summary>
    /// Asks for the cameras that are on, once the transport is up and we are let in; again on each new transport.
    /// Nothing without <see cref="IsCameraOnDemand"/>.
    /// </summary>
    void WatchCameras() { }

    /// <summary>
    /// Raised with a user id when the user starts or stops showing a screen, ourselves included.
    /// Raised on any thread.
    /// </summary>
    event Action<int, bool>? ScreenShareChanged;

    /// <summary>
    /// Raised with a user id before the share of the user stops only to start again at once, in another codec.
    /// Raised on any thread.
    /// </summary>
    event Action<int>? ScreenShareRestarting;

    /// <summary>
    /// Starts or stops watching the screen a user shows. Nobody's screen is received until it is
    /// asked for; a screen that is no longer watched is paused on the SFU, so watching it again is
    /// quick. Our own screen is watched as a local preview.
    /// </summary>
    /// <returns><see cref="Shared.Enums.ErrorCode.MediaNotActive"/> if the user shows nothing.</returns>
    Task<RequestResult> SetScreenWatchAsync(int userId, bool isWatching);

    bool IsWatchingScreen(int userId);

    /// <summary>
    /// How the screen or camera of a user is sent, as announced; the codec of the session when the server does not
    /// tell. Whether the video can be watched here is decided by it, before any track comes.
    /// </summary>
    Shared.Models.Media.VideoStreamInfo GetVideoStream(int userId, MediaSourceType source) => new();

    /// <summary>Notes how a video sent before we came is sent, known from the peers only.</summary>
    void SetVideoStream(int userId, MediaSourceType source, Shared.Models.Media.VideoStreamInfo? stream) { }

    /// <summary>
    /// Tells the height our own screen is shown at, in pixels, so that its preview is made no larger;
    /// 0 for the size of the capture. Kept for a screen that is shown later.
    /// </summary>
    void SetScreenPreviewHeight(int height);

    /// <summary>
    /// Tells whether the video a user sends from a source can be seen now: drawn somewhere that is not
    /// hidden, minimized or covered by another video. A video of others nobody sees stops being drawn at
    /// once and decoded after <see cref="SetHiddenVideoDecodeStop"/>; the preview of our own is not made.
    /// A video nobody told about is seen. Any thread.
    /// </summary>
    void SetVideoShown(int userId, MediaSourceType sourceType, bool isShown);

    /// <summary>
    /// How long a video of others nobody sees is still decoded; null decodes it for as long as it is
    /// hidden. Showing it again after that waits for a keyframe.
    /// </summary>
    void SetHiddenVideoDecodeStop(TimeSpan? delay);

    /// <summary>
    /// The screen of the user is watched and comes with its sound.
    /// </summary>
    bool HasWatchedScreenAudio(int userId);

    /// <summary>
    /// Raised with a user id when we start or stop watching the screen of the user. Watching ends on
    /// its own when the user stops showing, leaves, or our transport is rebuilt. Raised on any thread.
    /// </summary>
    event Action<int, bool>? ScreenWatchChanged;

    /// <summary>
    /// Raised with the user and the source for every frame of a video track: the screens we watch,
    /// our own preview among them. Raised on a thread of the track, and the pixels are only valid
    /// during the call.
    /// </summary>
    event Action<int, MediaSourceType, RawVideoFrame>? VideoFrameReady;

    /// <summary>
    /// Raised with the user and the source of a watched screen when its decoder reports how it
    /// decodes, before its first frame and again after it was rebuilt. Raised on a thread of the track.
    /// </summary>
    event Action<int, MediaSourceType, VideoDecoding>? VideoDecodingChanged;

    /// <summary>
    /// Raised with the user and the source of a watched stream whose picture the platform draws itself, and with
    /// null once it is drawn no more; see <see cref="IWebRTCTransport.VideoSurfaceChanged"/>. Raised on any thread.
    /// </summary>
    event Action<int, MediaSourceType, IVideoSurface?>? VideoSurfaceChanged;

    /// <summary>
    /// Raised with how the media of the current transport fared, every few seconds while it runs.
    /// Raised on any thread.
    /// </summary>
    event Action<TransportStatsSample>? StatsSampled;

    /// <summary>
    /// Raised with what the media of the current transport did over the last window, while the
    /// statistics of the media are read (<see cref="Client.Core.Settings.DebugSettings.IsMediaPerfNeeded"/>).
    /// Raised on any thread.
    /// </summary>
    event Action<MediaPerfReport>? PerfSampled;

    /// <summary>
    /// Takes what the view of a watched picture counted, for the journal of the media: the transport knows
    /// what was decoded, the view alone what was shown. It goes with the next report. Any thread.
    /// </summary>
    void ReportShown(int userId, MediaSourceType source, FrameStats frames);

    /// <summary>
    /// Changes the gain of the running microphone. Without one nothing happens: the next start
    /// takes the volume it is given.
    /// </summary>
    void SetInputVolume(double volume);

    /// <summary>
    /// Switches the running microphone to another device, or to another noise suppression or echo
    /// cancelling, without stopping the voice share. Without a running microphone nothing happens.
    /// </summary>
    /// <param name="inputDeviceId">Capture device, or null for the system default one.</param>
    void SetMicrophoneInput(string? inputDeviceId, NoiseSuppressionLevel noiseSuppression,
        bool isEchoCancellationEnabled, bool isAutoGainControlEnabled);

    /// <summary>
    /// Changes the voice gate of the running microphone, null turns the gate off. Without a running
    /// microphone nothing happens.
    /// </summary>
    void SetVoiceGate(VoiceGateOptions? voiceGate);

    /// <summary>
    /// The sound of each voice we receive, by user, while <see cref="SetAudioReceiving"/> asks for it: kept over
    /// the reconnects. Raised on the audio thread of the transport, which plays the voices: a handler must not
    /// block.
    /// </summary>
    event ReceivedAudioHandler? AudioReceived;

    bool IsAudioReceiving { get; }

    /// <summary>
    /// The sound of each screen we watch, by the user who shows it, in stereo, while <see cref="SetAudioReceiving"/>
    /// asks for it; raised as <see cref="AudioReceived"/> is.
    /// </summary>
    event ReceivedAudioHandler? ScreenAudioReceived
    {
        add { }
        remove { }
    }

    /// <summary>Starts or stops <see cref="AudioReceived"/> and <see cref="ScreenAudioReceived"/>.</summary>
    /// <returns>False where the transport cannot hand the voices out, such as a libwebrtc built before 0.8.2.</returns>
    bool SetAudioReceiving(bool isReceiving);

    /// <summary>
    /// Every encoded picture of a screen or a camera we watch, before its decoder. Raised on the thread that delivers
    /// them; the data is only valid during the call.
    /// </summary>
    event InboundVideoPacketHandler? EncodedVideoReceived
    {
        add { }
        remove { }
    }

    /// <summary>
    /// Decodes the screens and cameras we watch into <see cref="VideoFrameReady"/>, or only hands them out encoded;
    /// kept over the reconnects. On by default.
    /// </summary>
    void SetVideoDecoding(bool isDecoding)
    {
    }

    /// <summary>Asks the user for a keyframe of their screen or camera, for a decoder of the host that starts.</summary>
    /// <returns>False when we do not receive it.</returns>
    bool RequestKeyFrame(int userId, MediaSourceType sourceType) => false;
}
