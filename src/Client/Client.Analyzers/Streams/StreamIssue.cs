namespace Client.Analyzers.Streams;

/// <summary>What is wrong with a stream we watch, or with the one we show.</summary>
public enum StreamIssueKind
{
    /// <summary>Packets of the picture are lost on the way.</summary>
    PacketLoss,

    /// <summary>The packets come unevenly, so the picture is held back to smooth them out.</summary>
    HighJitter,

    /// <summary>
    /// Frames are dropped because the network holds them back and lets them through in a bunch, more
    /// than the picture waits for.
    /// </summary>
    BurstyArrival,

    /// <summary>A loss broke the picture, which stays frozen until the sender sends a keyframe.</summary>
    WaitingForKeyframe,

    /// <summary>The way to the server and back takes long.</summary>
    HighRoundTrip,

    /// <summary>The bandwidth estimate holds the bitrate of our stream back.</summary>
    BandwidthLimited,

    /// <summary>The packets of our stream wait long before they leave.</summary>
    SendDelayed,

    /// <summary>Nothing comes from the streamer while the connection is alive.</summary>
    NoSourceFrames,

    /// <summary>The screen is shared with its sound, but no sound comes.</summary>
    NoAudio,

    /// <summary>A large part of the sound is made up for lost or late packets.</summary>
    AudioConcealed,

    /// <summary>The encoder of our stream has no time for every picture.</summary>
    EncoderBehind,

    /// <summary>The decoder gives frames, but fewer than come.</summary>
    DecoderBehind,

    /// <summary>Packets come, but the decoder gives no frames.</summary>
    DecoderStalled,

    /// <summary>Decoded frames are dropped before they are drawn.</summary>
    RendererBehind
}

/// <summary>Where the trouble is; the picture shows one badge per area, in this order.</summary>
public enum StreamIssueArea
{
    Network,
    Source,
    Audio,
    Encoder,
    Decoder,
    Render
}

public enum StreamIssueSeverity
{
    Warning,
    Critical
}

/// <param name="Value">
/// The figure behind the issue: the percent lost, made up or missed; the jitter, the round trip, the wait or how
/// late the latest frame came in ms; the kbit/s sent; the seconds it lasts; the frames decoded or dropped per second.
/// </param>
/// <param name="Total">What <paramref name="Value"/> is a part of, for frames per second; 0 otherwise.</param>
public sealed record StreamIssue(StreamIssueKind Kind, StreamIssueSeverity Severity, double Value = 0, double Total = 0)
{
    /// <summary>How long it has lasted.</summary>
    public TimeSpan Duration { get; init; }

    public StreamIssueArea Area => Kind switch
    {
        StreamIssueKind.NoSourceFrames => StreamIssueArea.Source,
        StreamIssueKind.NoAudio or StreamIssueKind.AudioConcealed => StreamIssueArea.Audio,
        StreamIssueKind.EncoderBehind => StreamIssueArea.Encoder,
        StreamIssueKind.DecoderBehind or StreamIssueKind.DecoderStalled => StreamIssueArea.Decoder,
        StreamIssueKind.RendererBehind => StreamIssueArea.Render,
        _ => StreamIssueArea.Network
    };

    /// <summary>The worst issue, the one to name when there is room for a single one; null without any.</summary>
    public static StreamIssue? Worst(IEnumerable<StreamIssue> issues) =>
        issues.OrderByDescending(issue => issue.Severity).ThenBy(issue => issue.Kind).FirstOrDefault();
}
