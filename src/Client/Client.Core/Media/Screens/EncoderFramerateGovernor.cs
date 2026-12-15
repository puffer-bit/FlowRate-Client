namespace Client.Core.Media;

/// <summary>
/// Lowers the frame rate of an encoder that cannot go down to its bitrate, and raises it back.
/// </summary>
/// <remarks>
/// <para>
/// A hardware encoder has a smallest frame it makes, whatever its bitrate: VA-API H.264 puts out
/// 1.5–4 KB a frame (by the picture) when the estimate of libwebrtc falls to a few hundred kbit/s,
/// two to three times its target. The excess waits in the pacer, up to more than a second, and the
/// viewer sees the picture freeze. Fewer frames of that size do fit: the rate is lowered by how far
/// the encoder overshoots, and each frame stays as good as the encoder makes it.
/// </para>
/// <para>
/// The smallest frame depends on the picture and on the encoder, so it is not assumed: the governor
/// watches what comes out. It lowers the rate after two windows in a row of overshoot (one is often
/// the encoder settling after a change of bitrate), and raises it after a quiet hold up to what the
/// size of the recent frames allows, so the rate comes back fast once the estimate recovers, or by a
/// step where that should still fit, and now and then as a probe. Keyframes are left out: they are
/// asked for and say nothing about the floor.
/// </para>
/// <para>Not thread-safe: fed from the thread of the encoded frames.</para>
/// </remarks>
public sealed class EncoderFramerateGovernor
{
    /// <summary>The rate is never limited below this.</summary>
    public const double MinFramerate = 5;

    // Encoders keep to their target loosely; above this they are taken for not being able to go lower
    private const double OvershootRatio = 1.25;

    // The new rate leaves the encoder some room under the target
    private const double Headroom = 0.9;

    private const double RaiseStep = 1.25;
    private static readonly TimeSpan Window = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan RaiseHold = TimeSpan.FromSeconds(2);

    // A step up is taken when it should still fit the target, or after this long as a probe
    private const double StepFit = 1.1;
    private static readonly TimeSpan ProbeInterval = TimeSpan.FromSeconds(10);

    private readonly double _nominal;
    private TimeSpan _windowStart = TimeSpan.MinValue;
    private long _windowBytes;
    private int _windowFrames;
    private int _overshootWindows;
    private TimeSpan _lastChange;

    /// <param name="nominalFramerate">The rate the share was started with, which is never exceeded.</param>
    public EncoderFramerateGovernor(double nominalFramerate)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(nominalFramerate);
        _nominal = nominalFramerate;
        Limit = nominalFramerate;
    }

    /// <summary>The rate the encoder is fed at; the nominal one while it is not limited.</summary>
    public double Limit { get; private set; }

    /// <summary>Whether the rate is below the nominal one.</summary>
    public bool IsLimited => Limit < _nominal;

    /// <summary>
    /// Takes an encoded frame.
    /// </summary>
    /// <param name="now">A monotonic time.</param>
    /// <param name="bytes">The size of the frame.</param>
    /// <param name="isKeyFrame">Keyframes are not counted.</param>
    /// <param name="targetKbps">The bitrate the encoder is set to now.</param>
    /// <returns>Whether <see cref="Limit"/> changed.</returns>
    public bool OnFrame(TimeSpan now, int bytes, bool isKeyFrame, int targetKbps)
    {
        if (_windowStart == TimeSpan.MinValue)
        {
            _windowStart = now;
            _lastChange = now;
        }

        if (!isKeyFrame)
        {
            _windowBytes += bytes;
            _windowFrames++;
        }

        var elapsed = now - _windowStart;

        if (elapsed < Window)
            return false;

        var (windowBytes, windowFrames) = (_windowBytes, _windowFrames);
        (_windowStart, _windowBytes, _windowFrames) = (now, 0, 0);

        if (windowFrames == 0 || targetKbps <= 0)
            return false;

        var seconds = elapsed.TotalSeconds;
        var kbps = windowBytes * 8 / 1000.0 / seconds;
        var framerate = windowFrames / seconds;

        if (kbps > targetKbps * OvershootRatio)
        {
            if (++_overshootWindows < 2)
                return false;

            _overshootWindows = 0;

            // What came out, scaled to the target: the frames stay the size they are
            var lowered = Math.Max(MinFramerate, framerate * targetKbps / kbps * Headroom);

            return lowered < Limit * 0.95 && Change(lowered, now);
        }

        _overshootWindows = 0;

        if (!IsLimited || now - _lastChange < RaiseHold || kbps > targetKbps)
            return false;

        // An encoder that keeps a frame of the same size whatever the rate tells how many fit; one that
        // fills the frames up to the target tells nothing, and is raised by a step now and then to try.
        // A step that overshoots comes back down after two windows
        var fitting = targetKbps * 1000.0 / 8 / (windowBytes / (double)windowFrames) * Headroom;
        var step = kbps * RaiseStep <= targetKbps * StepFit || now - _lastChange >= ProbeInterval
            ? Limit * RaiseStep
            : 0;
        var raised = Math.Min(_nominal, Math.Max(step, fitting));

        if (raised <= Limit * 1.05)
            return false;

        if (raised > _nominal * 0.95)
            raised = _nominal;

        return Change(raised, now);
    }

    private bool Change(double framerate, TimeSpan now)
    {
        Limit = framerate;
        _lastChange = now;
        return true;
    }
}
