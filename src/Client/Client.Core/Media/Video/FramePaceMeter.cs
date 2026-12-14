using System.Diagnostics;

namespace Client.Core.Media;

/// <summary>How evenly the frames of a stream were shown over the last seconds.</summary>
/// <param name="WorstLateMs">
/// How much longer than in the source the picture before stayed on screen, for the worst hundredth of the
/// frames: near 0 when the stream is shown as it was made.
/// </param>
/// <param name="Stutters">The frames whose picture before stayed long enough for the eye to notice.</param>
public readonly record struct FramePace(double WorstLateMs, int Stutters);

/// <summary>
/// Compares the time between two shown frames with the time between them in the source, so that a still screen,
/// which sends a few frames a second, does not look like a stutter. What the source itself left out cannot be
/// told from a still screen and does not count either. Not thread safe.
/// </summary>
internal sealed class FramePaceMeter
{
    /// <summary>A frame this much later than its place after the one before it is seen as a stutter.</summary>
    public const double StutterMs = 30;

    // Five seconds at 144 frames per second
    private const int Capacity = 720;
    private const int MinFrames = 20;
    private static readonly long Window = Stopwatch.Frequency * 5;

    private readonly Queue<(long At, long Late)> _frames = new();
    private long _shownAt = -1;

    /// <param name="now">When the frame is shown, in <see cref="Stopwatch"/> ticks.</param>
    /// <param name="sourceInterval">From the frame before it in the source, in the same ticks; -1 when not known.</param>
    public void Add(long now, long sourceInterval)
    {
        if (_shownAt >= 0 && sourceInterval >= 0)
        {
            if (_frames.Count == Capacity)
                _frames.Dequeue();

            _frames.Enqueue((now, Math.Max(0, now - _shownAt - sourceInterval)));
        }

        _shownAt = now;
    }

    /// <summary>The next frame has nothing to be compared with: the timing of the stream started over.</summary>
    public void Break() => _shownAt = -1;

    public void Clear()
    {
        _frames.Clear();
        Break();
    }

    public FramePace? Read(long now)
    {
        while (_frames.Count > 0 && now - _frames.Peek().At > Window)
            _frames.Dequeue();

        if (_frames.Count < MinFrames)
            return null;

        var late = _frames.Select(frame => frame.Late * 1000.0 / Stopwatch.Frequency).Order().ToArray();

        return new FramePace(late[(int)Math.Ceiling(late.Length * 0.99) - 1], late.Count(ms => ms >= StutterMs));
    }
}
