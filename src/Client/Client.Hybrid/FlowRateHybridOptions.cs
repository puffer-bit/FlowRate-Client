using Client.Application.Sessions.Hybrid;

namespace Client.Hybrid;

/// <summary>How a host takes part in hybrid sessions; given to <c>AddFlowRateHybrid</c>.</summary>
public sealed class FlowRateHybridOptions
{
    /// <summary>
    /// Play the voices of the sessions on the default output device of the system; needs a media engine with sound
    /// devices, such as <c>AddGStreamerMedia</c>. Off by default: a bot has no speakers, and the voices are then mixed
    /// and dropped, which keeps them flowing to <see cref="HybridSessionConnection.VoiceAudioReceived"/> and the
    /// speaking indicators.
    /// </summary>
    public bool PlaysAudio { get; set; }
}
