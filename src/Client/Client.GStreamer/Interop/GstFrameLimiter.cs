using System.Diagnostics;
using System.Runtime.InteropServices;
using Gst;

namespace Client.GStreamer.Interop;

/// <summary>
/// Drops buffers on a pad so that no more than a given number a second go on, see
/// <see cref="Client.Core.Media.EncoderFramerateGovernor"/>. Placed before an encoder it lowers the
/// rate of the encoded frames without a renegotiation, which would cost a keyframe.
/// </summary>
/// <remarks>
/// The probe runs for every picture on the streaming thread, so it makes no wrapper and takes no lock.
/// It lives as long as the pad.
/// </remarks>
public sealed unsafe class GstFrameLimiter
{
    // Stopwatch ticks between two frames; 0 lets every one through
    private long _interval;

    // Only touched by the streaming thread
    private FrameSchedule _schedule;

    private long _dropped;

    private GstFrameLimiter()
    {
    }

    /// <returns>Null when the element has no such pad.</returns>
    public static GstFrameLimiter? Attach(Element element, string padName)
    {
        var limiter = new GstFrameLimiter();

        return GstPadProbe.Attach(element, padName, GstPadProbe.Buffer, &OnBuffer, limiter) ? limiter : null;
    }

    /// <summary>Lets no more than this many frames a second through; null lets every one through.</summary>
    public void SetFramerate(double? framerate) =>
        Volatile.Write(ref _interval, framerate is > 0 and var rate ? (long)(Stopwatch.Frequency / rate) : 0);

    /// <summary>The frames dropped since the previous take.</summary>
    public long TakeDropped() => Interlocked.Exchange(ref _dropped, 0);

    private bool Pass()
    {
        if (_schedule.IsDue(Volatile.Read(ref _interval)))
            return true;

        Interlocked.Increment(ref _dropped);
        return false;
    }

    [UnmanagedCallersOnly]
    private static int OnBuffer(IntPtr pad, IntPtr info, IntPtr data) =>
        GstPadProbe.Target<GstFrameLimiter>(data)?.Pass() == false ? GstPadProbe.Drop : GstPadProbe.Ok;
}
