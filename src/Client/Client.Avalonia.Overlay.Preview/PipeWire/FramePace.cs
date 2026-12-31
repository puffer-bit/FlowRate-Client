using System;
using System.Diagnostics;

namespace Client.Avalonia.Overlay.Preview;

/// <summary>Lets frames through at no more than a given rate. For one thread.</summary>
internal sealed class FramePace
{
    private readonly double _interval;
    private double _next;

    public FramePace(int framerate)
    {
        _interval = (double)Stopwatch.Frequency / framerate;
    }

    /// <param name="now">A timestamp of <see cref="Stopwatch"/>.</param>
    public bool TryPass(long now)
    {
        if (now < _next)
            return false;

        // Keep the fractional remainder: anchoring every deadline to now
        // would also halve 165 Hz when the target is 144 Hz.
        _next = _next == 0 ? now + _interval : Math.Max(_next + _interval, now);
        return true;
    }
}
