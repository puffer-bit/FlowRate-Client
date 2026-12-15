using System.Diagnostics;

namespace Client.GStreamer.Interop;

/// <summary>
/// Picks the frames that go on so that no more than a given number a second do. Not thread-safe.
/// </summary>
/// <remarks>
/// A frame up to half an interval early still counts as due: when the capture runs close to the ceiling
/// (60 Hz -> 60), the jitter of the arrivals would otherwise drop every frame that comes a little early,
/// and the rate falls well below the ceiling. The schedule advances by one interval per frame and carries
/// the remainder, so the average stays at the ceiling (165 Hz -> 120 does not become 82.5), and two frames
/// that go on are never closer than half an interval.
/// </remarks>
internal struct FrameSchedule
{
    // Stopwatch ticks; 0 before the first frame
    private double _nextFrame;

    /// <param name="interval"><see cref="Stopwatch"/> ticks between two frames; 0 lets every one through.</param>
    public bool IsDue(double interval)
    {
        if (interval <= 0)
        {
            _nextFrame = 0;
            return true;
        }

        var now = Stopwatch.GetTimestamp();
        var tolerance = interval / 2;

        if (now < _nextFrame - tolerance)
            return false;

        _nextFrame = _nextFrame == 0 ? now + interval : Math.Max(_nextFrame + interval, now + interval - tolerance);
        return true;
    }
}
