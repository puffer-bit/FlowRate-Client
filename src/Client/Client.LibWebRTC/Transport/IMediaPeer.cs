using Client.Application.Ports;
using Client.Core.Media;
using Client.Core.Settings;
using Shared.Enums.WebRTC;

namespace Client.LibWebRTC.Transport;

/// <summary>
/// The peer connection of one hybrid session on top of libwebrtc, which owns ICE, DTLS-SRTP, the
/// microphone and the playback. <see cref="LibWebRTCTransport"/> builds the descriptions of the SFU and
/// keeps the sections; a peer only makes and applies descriptions, so each platform needs nothing of
/// libwebrtc but this. Two kinds of rounds take turns on one connection: the SFU offers what we receive
/// (<see cref="Negotiate"/>), we offer what we start to send (<see cref="Offer"/>, <see cref="Answer"/>).
/// </summary>
/// <remarks>The calls of <see cref="IMediaPeerListener"/> come on the threads of libwebrtc.</remarks>
public interface IMediaPeer : IDisposable
{
    /// <summary>
    /// Runs one round the SFU offers: applies its description, puts what we send into the sections we
    /// send in (a section not in <paramref name="sends"/> stops sending), and answers. The streams keep
    /// the SSRCs of our own offers. Ends in <see cref="IMediaPeerListener.OnNegotiated"/> or
    /// <see cref="IMediaPeerListener.OnFailed"/>.
    /// </summary>
    /// <param name="sends">The sections we send in, each with its mid.</param>
    void Negotiate(string offer, IReadOnlyList<SendSection> sends);

    /// <summary>
    /// Starts a round we offer: puts what we send into the sections we send in, adds a section for each
    /// send without a mid, in their order and after all others, makes the offer and applies it. Ends in
    /// <see cref="IMediaPeerListener.OnOffered"/>, then <see cref="Answer"/> finishes the round; or in
    /// <see cref="IMediaPeerListener.OnFailed"/>, and the new sections are dropped.
    /// </summary>
    void Offer(IReadOnlyList<SendSection> sends);

    /// <summary>
    /// Applies the answer of the SFU to our offer. Ends in <see cref="IMediaPeerListener.OnNegotiated"/> or
    /// <see cref="IMediaPeerListener.OnFailed"/>.
    /// </summary>
    void Answer(string answer);

    /// <summary>
    /// A screen to send, whose pictures come encoded: it goes into a section through
    /// <see cref="Negotiate"/>.
    /// </summary>
    /// <param name="width">The size libwebrtc takes the stream for; the pictures keep their own.</param>
    /// <param name="maxFramerate">The most frames a second libwebrtc lets through.</param>
    /// <returns>Null where the platform sends no screens.</returns>
    IVideoSendSource? CreateVideoSource(int width, int height, int maxFramerate, IVideoSendListener listener) => null;

    /// <summary>
    /// A picture the peer captures and encodes itself, as the camera of a phone: it goes into a
    /// section through <see cref="Negotiate"/>.
    /// </summary>
    /// <returns>Null where the peer captures no such input; the picture is then captured by the media.</returns>
    IPeerVideoCapture? CreateVideoCapture(VideoInput input, ScreenShareSettings settings, VideoCodec codec) => null;

    /// <summary>
    /// A sound the peer captures and sends itself, as the one a browser shares with a screen: it goes into a
    /// section through <see cref="Negotiate"/>.
    /// </summary>
    /// <returns>Null where the peer captures no such input; the sound is then captured by the media.</returns>
    IPeerAudioCapture? CreateAudioCapture(AudioInput input) => null;

    /// <summary>
    /// A sound to send besides the microphone, as the one of a shown screen: it goes into a section
    /// through <see cref="Negotiate"/>.
    /// </summary>
    /// <returns>Null where the platform sends no such sound.</returns>
    IAudioSendSource? CreateAudioSource() => null;

    /// <summary>Stops or resumes sending the microphone, without touching its section.</summary>
    void SetMicrophoneEnabled(bool isEnabled);

    /// <summary>
    /// What the microphone is captured from and how it is processed. A peer that cannot choose,
    /// such as one whose system does it, keeps what it has.
    /// </summary>
    /// <returns>False when the input is not one the peer can capture.</returns>
    bool SetMicrophone(AudioInput input, NoiseSuppressionLevel noiseSuppression, bool isEchoCancellationEnabled,
        bool isAutoGainControlEnabled);

    /// <summary>The gain of the microphone, 1 keeps it as it is.</summary>
    void SetMicrophoneVolume(double volume);

    /// <summary>Releases capture when the last microphone section stops, while screens may remain.</summary>
    void StopMicrophone()
    {
        SetVoiceGate(null);
        SetMicrophoneEnabled(false);
    }

    /// <summary>The voice gate of the microphone, or null to send it all the time.</summary>
    void SetVoiceGate(VoiceGateOptions? voiceGate);

    /// <summary>The playback volume of the voice of a section, 0 silences it.</summary>
    void SetVolume(string mid, double volume);

    /// <summary>
    /// The least time the packets of a section we receive are held before they play, in ms; 0 leaves it to the
    /// jitter buffer alone. Does nothing where the platform has no such setting, as Android.
    /// </summary>
    void SetJitterBuffer(string mid, int minDelayMs) { }

    /// <summary>
    /// Tells a peer that decodes the screens itself what the video section <paramref name="mid"/> carries now,
    /// or that it carries nothing to decode with null. Told again after every round and whenever the pause
    /// changes, so that a section that moved to another stream starts that one at a keyframe. A peer whose
    /// pictures the transport decodes ignores it.
    /// </summary>
    void ReceiveVideo(string mid, PeerVideoReceive? receive) { }

    /// <summary>
    /// Starts or stops handing the sound of each voice to <see cref="IMediaPeerListener.OnVoiceAudio"/>.
    /// </summary>
    /// <returns>False where the peer cannot.</returns>
    bool SetVoiceReceiving(bool isReceiving) => false;

    /// <summary>Reads the statistics once; see <see cref="IMediaPeerListener.OnStats"/>.</summary>
    /// <param name="isDetailed">
    /// The reading should carry the counters of the streams as well, not only the levels. A peer whose
    /// readings always carry them may ignore it.
    /// </param>
    void RequestStats(bool isDetailed);
}

public interface IMediaPeerListener
{
    void OnConnectionChanged(WebRTCConnectionState state);

    /// <summary>The local description of a round once it is done, our answer or our offer.</summary>
    void OnNegotiated(string localSdp);

    /// <summary>Our offer, applied as the local description; the SFU answers it next.</summary>
    void OnOffered(string localSdp);

    void OnFailed(string error);

    void OnStats(TransportStats stats);

    /// <summary>
    /// A picture of the screen of a section, from a peer that decodes the screens itself, on the
    /// thread of its stream. It is only valid during the call.
    /// </summary>
    void OnVideoFrame(string mid, RawVideoFrame frame)
    {
    }

    /// <summary>
    /// The picture of the track <paramref name="inbound"/> in a section, from a peer that decodes the screens
    /// itself and draws them without handing frames out; null once it draws it no more. Any thread.
    /// </summary>
    /// <param name="inbound">The track, as <see cref="PeerVideoReceive.Inbound"/> named it.</param>
    void OnVideoSurface(string mid, string inbound, IVideoSurface? surface)
    {
    }

    /// <summary>
    /// How a peer that decodes the screens itself decodes the track <paramref name="inbound"/> of a section:
    /// before its first picture, and once its decoder stopped. Any thread.
    /// </summary>
    void OnVideoDecoding(string mid, string inbound, VideoDecoding decoding)
    {
    }

    /// <summary>
    /// 10 ms of the voice of a section before its playback volume, while
    /// <see cref="IMediaPeer.SetVoiceReceiving"/> asks for it. Comes on the audio thread that plays the
    /// voices, and is only valid during the call.
    /// </summary>
    void OnVoiceAudio(string mid, ReadOnlySpan<short> samples, int sampleRate, int channels)
    {
    }
}

/// <summary>The stream a peer that decodes the screens itself decodes in a section.</summary>
/// <param name="Inbound">The track the section carries: a new one starts again at a keyframe.</param>
/// <param name="Pause">How far it is paused while nobody sees it, see <see cref="VideoPause"/>.</param>
public sealed record PeerVideoReceive(string Inbound, VideoCodec Codec, Shared.Models.Media.MediaSourceType Source,
    Shared.Models.Media.H264Profile Profile, VideoPause Pause);
