using Client.Core.Settings;
using Shared.Enums.WebRTC;
using Shared.Models.Media;
using Client.Core.Media;
using Client.Core.Sessions.Hybrid;

namespace Client.Application.Ports;

/// <summary>
/// WebRTC transport of one hybrid session: ICE, DTLS-SRTP and the media tracks sent and received
/// through the SFU.
/// </summary>
public interface IWebRTCTransport : IDisposable
{
    /// <summary>
    /// The capture or the encoder of an outbound video track failed after starting: the id of the track and
    /// why, when that is known.
    /// </summary>
    event Action<string, string?>? VideoCaptureFailed;

    /// <summary>Why the last capture of an outbound video failed to start, for the user; null when not known.</summary>
    string? LastCaptureFailure => null;

    /// <summary>The capture of an outbound sound of a screen failed after starting; the track goes on silent.</summary>
    event Action<string>? ScreenSoundFailed;

    /// <summary>
    /// Raised once the local description is set. The parameters have to be delivered to the SFU
    /// with transport.connect before the DTLS handshake can succeed.
    /// </summary>
    event Action<DtlsParameters>? LocalDtlsParametersReady;

    event Action<WebRTCConnectionState>? ConnectionStateChanged;

    /// <summary>
    /// Raised with a user id when the user starts or stops speaking, by the audio of their inbound
    /// tracks, or of our outbound ones for ourselves. Everyone is reported silent when the
    /// transport disconnects. Raised on a timer thread.
    /// </summary>
    event Action<int, bool>? SpeakingChanged;

    /// <summary>
    /// The sound of each voice we receive, on its own and before its playback volume, while
    /// <see cref="SetAudioReceiving"/> asks for it. Raised on the audio thread of the transport, which plays
    /// the voices: a handler must not block.
    /// </summary>
    event ReceivedAudioHandler? AudioReceived
    {
        add { }
        remove { }
    }

    /// <summary>
    /// The sound of each screen we receive, by the user who shows it, stereo, as for <see cref="AudioReceived"/> and
    /// while it runs.
    /// </summary>
    event ReceivedAudioHandler? ScreenAudioReceived
    {
        add { }
        remove { }
    }

    /// <summary>Starts or stops <see cref="AudioReceived"/> and <see cref="ScreenAudioReceived"/>.</summary>
    /// <returns>False where the transport cannot hand the voices out.</returns>
    bool SetAudioReceiving(bool isReceiving) => false;

    /// <summary>
    /// Every encoded picture of an inbound video track, before its decoder, with the user and the source. Raised on
    /// the thread that delivers them; the data is only valid during the call. Not raised where the peer decodes the
    /// video itself.
    /// </summary>
    event InboundVideoPacketHandler? EncodedVideoReceived
    {
        add { }
        remove { }
    }

    /// <summary>
    /// Decodes the inbound video tracks into <see cref="VideoFrameReady"/>, or stops, for a host that only takes
    /// them encoded. On by default; kept for the tracks that come later.
    /// </summary>
    void SetVideoDecoding(bool isDecoding)
    {
    }

    /// <summary>Asks the sender of an inbound video track for a keyframe.</summary>
    /// <returns>False when no such track is received.</returns>
    bool RequestKeyFrame(int userId, MediaSourceType sourceType) => false;

    /// <summary>
    /// Raised with true when we keep talking into our microphone while it is muted, and with false
    /// once we stop or it is turned on. Raised on a timer thread.
    /// </summary>
    event Action<bool>? MutedSpeakingChanged
    {
        add { }
        remove { }
    }

    /// <summary>
    /// Raised with the user and the source of a video track for every frame of it: decoded frames
    /// of the inbound tracks, and the preview of our own outbound ones. Raised on a thread of the
    /// track, and the pixels are only valid during the call.
    /// </summary>
    event Action<int, MediaSourceType, RawVideoFrame>? VideoFrameReady;

    /// <summary>
    /// Raised with the user and the source of an inbound video track when its decoder reports how it
    /// decodes, before the first frame and again after it was rebuilt. Not raised where the transport
    /// decodes without an <see cref="IVideoDecoder"/>. Raised on a thread of the track.
    /// </summary>
    event Action<int, MediaSourceType, VideoDecoding>? VideoDecodingChanged;

    /// <summary>
    /// Raised with the user and the source of an inbound video track whose picture the platform draws itself
    /// (<see cref="IVideoSurface"/>) instead of handing frames to <see cref="VideoFrameReady"/>, and with null
    /// once it is drawn no more. Raised on any thread.
    /// </summary>
    event Action<int, MediaSourceType, IVideoSurface?>? VideoSurfaceChanged
    {
        add { }
        remove { }
    }

    /// <summary>
    /// Raised with the ids of the inbound tracks the transport can receive from now on: their
    /// sections went through a negotiation round. The SFU must not send a track before that, since
    /// packets of a stream the transport does not know yet are attached to the wrong section, or
    /// to none, for good. Raised once per track, on a thread pool thread.
    /// </summary>
    event Action<IReadOnlyList<string>>? InboundsReady;

    /// <summary>
    /// Raised with how the media fared since the previous reading of the statistics, every few
    /// seconds while the transport runs. Raised on a thread of the transport.
    /// </summary>
    event Action<TransportStatsSample>? StatsSampled;

    /// <summary>
    /// Raised with what the media, its encoders and decoders did over the last window, every
    /// <see cref="Client.Core.Settings.DebugSettings.MediaPerfInterval"/> while the statistics of the
    /// media are shown or written (<see cref="Client.Core.Settings.DebugSettings.IsMediaPerfNeeded"/>).
    /// Raised on a timer thread.
    /// </summary>
    event Action<MediaPerfReport>? PerfSampled;

    WebRTCConnectionState ConnectionState { get; }

    /// <summary>
    /// Starts the negotiation against the given transport. The media sections come from the
    /// inbound tracks registered so far.
    /// </summary>
    bool Connect(TransportParameters transportParameters);

    void Disconnect();
    
    /// <param name="volume">
    /// Playback volume of the user's tracks of the same source, set before the track can play. It
    /// applies to the earlier tracks of that source as well; the voice and the sound of a screen
    /// keep volumes of their own.
    /// </param>
    void RegisterInbound(InboundTrack inbound, double volume);

    void UnregisterInbound(int userId, MediaType mediaType, MediaSourceType mediaSourceType);

    void UnregisterAllUserInbounds(int userId);

    /// <summary>
    /// Changes the playback volume of the audio tracks of a user from one source: the microphone,
    /// or the screen they show. A user without inbound tracks is skipped, the volume of the next
    /// track comes with <see cref="RegisterInbound"/>.
    /// </summary>
    /// <param name="volume">Linear gain, 0 silences the source.</param>
    void SetInboundVolume(int userId, MediaSourceType sourceType, double volume);

    /// <summary>
    /// Silences the voices of all users, the ones whose tracks come later included, or brings them
    /// back at the volume of each. The sound of a shown screen is not touched.
    /// </summary>
    void SetInboundVoiceMuted(bool isMuted);

    /// <summary>
    /// Pauses the video a user sends from one source while nobody sees it, or brings it back, see
    /// <see cref="VideoPause"/>. Kept for the tracks of that source that come later. The track itself, its
    /// sound and the server are not touched. Nothing happens where the video is not decoded by the transport.
    /// </summary>
    void SetInboundVideoPause(int userId, MediaSourceType sourceType, VideoPause pause)
    {
    }

    /// <summary>
    /// Starts sending tracks. The client offers what it sends: each start gets a section of its own in an
    /// offer of the transport, <paramref name="publish"/> asks the server for its producer with what the
    /// offer says of it (SSRCs, payload types), and the transport answers the offer by the tracks the SFU
    /// made. A start the SFU did not take, or that could not capture, leaves its section inactive.
    /// </summary>
    /// <returns>The track of each start that sends, null at the place of one that does not.</returns>
    Task<IReadOnlyList<OutboundTrack?>> StartOutboundsAsync(IReadOnlyList<OutboundStart> starts, PublishOutbounds publish);

    /// <summary>
    /// Captures a video track we send from another input, or with other settings, keeping its section and its
    /// producer, so those who watch it go on without anything new from the server.
    /// </summary>
    /// <returns>False when the new capture failed; the track then sends nothing.</returns>
    bool ReplaceOutbound(OutboundTrack outbound, VideoInput input, ScreenShareSettings settings);

    /// <summary>
    /// Moves a video track we send to another input, such as the other camera of a phone, without
    /// stopping it; see <see cref="IScreenCapture.SwitchInput"/>.
    /// </summary>
    /// <returns>False when the track is not sent or its capture cannot switch; it is then stopped and started again.</returns>
    bool SwitchOutboundInput(string outboundId, VideoInput input) => false;

    /// <summary>
    /// Changes the gain of a running outbound track.
    /// </summary>
    void SetOutboundVolume(string outboundId, double volume);

    /// <summary>
    /// Makes a running audio track capture from another input, or with another noise suppression,
    /// echo cancelling or gain control, without touching its section or its producer. A failure is only logged, and
    /// the track then sends nothing until the next change.
    /// </summary>
    void SetOutboundInput(string outboundId, AudioInput input, NoiseSuppressionLevel noiseSuppression,
        bool isEchoCancellationEnabled, bool isAutoGainControlEnabled);

    /// <summary>
    /// Changes the voice gate of a running microphone track, null sends it all the time.
    /// </summary>
    void SetVoiceGate(string outboundId, VoiceGateOptions? voiceGate);

    /// <summary>
    /// Stops sending a track. Its section stays as inactive, or, for a screen, keeps its stream silent so
    /// the paused producer resumes when the screen is offered in it again.
    /// </summary>
    void StopOutbound(string outboundId);

    /// <summary>
    /// Stops or resumes sending an outbound track without touching its section or its producer.
    /// </summary>
    bool SetOutboundMuted(string outboundId, bool isMuted);

    /// <summary>
    /// Starts or stops the preview of a screen we show, see <see cref="IScreenCapture.SetPreviewShown"/>.
    /// Nothing happens for an outbound that is no screen.
    /// </summary>
    void SetOutboundPreviewShown(string outboundId, bool isShown);

    /// <summary>
    /// Tells the height the preview of a screen we show is shown at, see
    /// <see cref="IScreenCapture.SetPreviewHeight"/>. Nothing happens for an outbound that is no screen.
    /// </summary>
    void SetOutboundPreviewHeight(string outboundId, int height);

    Task<bool> WaitUntilConnectedAsync(TimeSpan timeout, CancellationToken cancellationToken = default);
}
