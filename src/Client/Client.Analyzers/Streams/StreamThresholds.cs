namespace Client.Analyzers.Streams;

/// <summary>From where a measurement is worth a warning, and from where it is bad.</summary>
public readonly record struct Threshold(double Warning, double Critical)
{
    /// <summary>Null while the value is fine or not known.</summary>
    public StreamIssueSeverity? Of(double? value) =>
        value >= Critical ? StreamIssueSeverity.Critical
        : value >= Warning ? StreamIssueSeverity.Warning
        : null;
}

/// <summary>The limits the badges and the statistics of a stream share, so that they never disagree.</summary>
public static class StreamThresholds
{
    public static readonly Threshold LossPercent = new(2, 8);
    public static readonly Threshold JitterMs = new(30, 80);
    public static readonly Threshold RoundTripMs = new(150, 300);

    /// <summary>The share of the frames dropped before they are drawn.</summary>
    public static readonly Threshold DroppedShare = new(0.15, 0.4);

    /// <summary>The share of the captured pictures the encoder had no time for.</summary>
    public static readonly Threshold MissedShare = new(0.1, 0.2);

    public static readonly Threshold PacerMs = new(30, 100);
    public static readonly Threshold BufferMs = new(100, 250);
    public static readonly Threshold ConcealedPercent = new(5, 15);

    /// <summary>The stutters of <see cref="Client.Core.Media.FramePace"/>.</summary>
    public static readonly Threshold Stutters = new(3, 15);

    /// <summary>An encoder that puts out a smaller share of what it took falls behind.</summary>
    public const double EncoderOutputShare = 0.8;
}
