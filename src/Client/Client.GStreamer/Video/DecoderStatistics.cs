using System.Diagnostics;
using Client.Core.Media;
using Client.GStreamer.Interop;

namespace Client.GStreamer.Video;

/// <summary>
/// The statistics of a decoder for the media journal, over its pipelines: a rebuild keeps counting.
/// </summary>
/// <remarks>Not thread-safe: used under the lock of the decoder, as its gate is.</remarks>
internal sealed class DecoderStatistics
{
    private long _taken = Stopwatch.GetTimestamp();
    private long _pushed;
    private long _dropped;
    private double _missedShare;

    // Each pipeline has a gate of its own, whose count starts at 0 again
    private EncodedFrameGate? _gate;

    public void NotePushed() => _pushed++;

    /// <summary>What the decoder did since the previous call; null when no time went by.</summary>
    public DecoderPerf? Take(DecoderPipeline pipeline)
    {
        var (gate, timer, decoder) = (pipeline.Gate, pipeline.Timer, pipeline.Output.Decoder);
        var dropped = gate.Dropped - (ReferenceEquals(_gate, gate) ? _dropped : 0);
        var pushed = _pushed;
        var maxQueued = gate.TakeMaxQueued();
        var minQueued = gate.TakeMinQueued();

        _gate = gate;
        _dropped = gate.Dropped;
        _pushed = 0;

        var now = Stopwatch.GetTimestamp();
        var seconds = Stopwatch.GetElapsedTime(_taken, now).TotalSeconds;
        _taken = now;

        if (seconds <= 0)
            return null;

        var (_, output, durations) = timer?.Take() ?? default;

        var perf = new DecoderPerf(decoder.Factory, !decoder.IsSoftware, pushed / seconds, output / seconds, durations,
            gate.Queued, maxQueued, Math.Max(0, dropped))
        {
            MinQueued = minQueued,
            QueueMs = timer?.TakeWaits() ?? default,
            PreviousMissedShare = _missedShare
        };

        // Without the timer nothing that comes out is counted
        if (timer == null)
            return perf with { OutputPerSecond = perf.InputPerSecond };

        _missedShare = perf.MissedShare;

        return perf;
    }
}
