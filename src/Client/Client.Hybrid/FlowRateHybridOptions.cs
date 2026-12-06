using Client.Application.Sessions.Hybrid;

namespace Client.Hybrid;

/// <summary>How a host takes part in hybrid sessions; given to <c>AddFlowRateHybrid</c>.</summary>
public sealed class FlowRateHybridOptions
{
    /// <summary>
    /// Play the voices of the sessions on the default output device of the system. Off by default: a bot has
    /// no speakers, and the voices are then mixed and dropped, which keeps them flowing to
    /// <see cref="HybridSessionConnection.AudioReceived"/> and the speaking indicators.
    /// </summary>
    public bool PlaysAudio { get; set; }

    /// <summary>
    /// Load the GStreamer installed on the system rather than the one of the client, from
    /// <c>FlowRate.Client.GStreamer.Runtime.&lt;rid&gt;</c> next to the executable.
    /// </summary>
    public bool UsesInstalledGStreamer { get; set; }
}
