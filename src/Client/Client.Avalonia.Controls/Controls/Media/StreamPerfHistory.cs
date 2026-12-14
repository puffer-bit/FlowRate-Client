using Client.Analyzers.Streams;
using Client.Core.Media;

namespace Client.Avalonia.Controls.Media;

/// <summary>The main values of a stream over the last half minute, for the graphs and the copied report.</summary>
internal sealed class StreamPerfHistory
{
    public static readonly TimeSpan Span = TimeSpan.FromSeconds(30);

    private readonly Queue<Point> _points = new();

    public IReadOnlyCollection<Point> Points => _points;

    public void Add(StreamPerfReading reading)
    {
        var now = TimeSpan.FromMilliseconds(Environment.TickCount64);

        _points.Enqueue(new Point(now, reading.Framerate, StreamDelay.Of(reading.Stream, reading.Frames)?.TotalMs,
            reading.LossPercent, reading.Kbps));

        while (now - _points.Peek().At > Span)
            _points.Dequeue();
    }

    public void Clear() => _points.Clear();

    public readonly record struct Point(TimeSpan At, double? Fps, double? DelayMs, double? Loss, double? Kbps);
}

/// <summary>Everything the statistics of a stream are drawn from, as of one moment.</summary>
internal sealed record StreamPerfReading(StreamPerf? Stream, NetworkPerf? Network, FrameStats? Frames)
{
    public IReadOnlyList<StreamIssue> Issues { get; init; } = [];
    public string? Codec { get; init; }
    public string? Route { get; init; }
    public (int Width, int Height)? PictureSize { get; init; }

    /// <summary>Without data the lack of issues tells nothing.</summary>
    public bool HasData => StreamActivity.HasData(Stream);

    public bool IsOwn => Stream?.IsOwn == true;

    // What is drawn of our own stream is only its preview
    public double? Framerate => IsOwn ? Stream!.Encoder?.OutputPerSecond ?? Stream.Send?.SentPerSecond : Frames?.ShownPerSecond;

    public double? LossPercent => Stream?.Receive?.LossPercent ?? Stream?.Send?.LossPercent;

    public double? Kbps => Stream?.Receive?.BitrateKbps ?? Stream?.Send?.BitrateKbps ?? Stream?.Encoder?.BitrateKbps;
}
