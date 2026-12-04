using Client.Core.Media;
using Client.Core.Sessions.Hybrid;
using Client.Core.Settings;
using Shared.Models.Media;

namespace Client.Application.Ports;

/// <summary>
/// A track to start sending: the transport captures it, offers it in a section of its own and answers
/// the offer by the producer the SFU made of it (see <see cref="IWebRTCTransport.StartOutboundsAsync"/>).
/// </summary>
public abstract record OutboundStart(MediaSourceType SourceType)
{
    public abstract MediaType MediaType { get; }
}

/// <summary>
/// A sound to send: the microphone, or another input such as the sound of a screen, a looped file or a tone.
/// </summary>
/// <param name="Volume">Gain applied before encoding.</param>
/// <param name="VoiceGate">
/// How the voice gate of a microphone decides, or null to send it all the time. Other inputs are never gated.
/// </param>
/// <param name="NoiseSuppression">How much background noise is taken out of a microphone.</param>
/// <param name="IsEchoCancellationEnabled">Whether the voices played on the speakers are taken out of a microphone.</param>
/// <param name="IsAutoGainControlEnabled">Whether a quiet microphone is brought up to the level of speech.</param>
public sealed record AudioOutboundStart(
    MediaSourceType SourceType,
    AudioInput Input,
    double Volume = 1.0,
    VoiceGateOptions? VoiceGate = null,
    NoiseSuppressionLevel NoiseSuppression = NoiseSuppressionLevel.Off,
    bool IsEchoCancellationEnabled = false,
    bool IsAutoGainControlEnabled = false) : OutboundStart(SourceType)
{
    public override MediaType MediaType => MediaType.Audio;
}

/// <summary>A picture to send, a screen or a camera, encoded with the codec the session uses for its source.</summary>
/// <param name="Settings">The size and the frame rate the picture is sent with.</param>
public sealed record VideoOutboundStart(
    MediaSourceType SourceType,
    VideoCodec Codec,
    VideoInput Input,
    ScreenShareSettings Settings) : OutboundStart(SourceType)
{
    public override MediaType MediaType => MediaType.Video;
}

/// <summary>
/// Asks the server for the producers of offered streams. <paramref name="offers"/> are in the order of the
/// starts, null at the place of one that offers nothing because it failed before.
/// </summary>
/// <returns>
/// The tracks the SFU made, in the same order and null at the place of one it did not make, or null when the
/// request failed as a whole.
/// </returns>
public delegate Task<IReadOnlyList<OutboundTrack?>?> PublishOutbounds(IReadOnlyList<OutboundOffer?> offers);
