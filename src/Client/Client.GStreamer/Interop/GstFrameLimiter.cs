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
/// It keeps the schedule of CaptureBridge: a frame up to half an
/// interval early still counts as due, so a capture near the limit is not halved by its jitter.
/// It lives as long as the pad and holds the limiter weakly.
/// </remarks>
public sealed unsafe class GstFrameLimiter
{
    [DllImport(NativeLibraries.GStreamer)]
    private static extern IntPtr gst_element_get_static_pad(IntPtr element, [MarshalAs(UnmanagedType.LPUTF8Str)] string name);

    [DllImport(NativeLibraries.GStreamer)]
    private static extern ulong gst_pad_add_probe(IntPtr pad, int mask,
        delegate* unmanaged<IntPtr, IntPtr, IntPtr, int> callback, IntPtr data,
        delegate* unmanaged<IntPtr, void> destroy);

    [DllImport(NativeLibraries.GStreamer)]
    private static extern void gst_object_unref(IntPtr instance);

    private const int ProbeBuffer = 1 << 4;
    private const int ProbeDrop = 0;
    private const int ProbeOk = 1;

    // Stopwatch ticks between two frames; 0 lets every one through
    private long _interval;

    // Only touched by the streaming thread
    private long _nextFrame;
    private long _dropped;

    private GstFrameLimiter()
    {
    }

    /// <returns>Null when the element has no such pad.</returns>
    public static GstFrameLimiter? Attach(Element element, string padName)
    {
        var pad = gst_element_get_static_pad(element.Handle, padName);

        if (pad == IntPtr.Zero)
            return null;

        var limiter = new GstFrameLimiter();
        gst_pad_add_probe(pad, ProbeBuffer, &OnBuffer, GCHandle.ToIntPtr(GCHandle.Alloc(limiter, GCHandleType.Weak)),
            &FreeHandle);
        gst_object_unref(pad);

        return limiter;
    }

    /// <summary>Lets no more than this many frames a second through; null lets every one through.</summary>
    public void SetFramerate(double? framerate) =>
        Volatile.Write(ref _interval, framerate is > 0 and var rate ? (long)(Stopwatch.Frequency / rate) : 0);

    /// <summary>The frames dropped since the previous take.</summary>
    public long TakeDropped() => Interlocked.Exchange(ref _dropped, 0);

    private bool Pass()
    {
        var interval = Volatile.Read(ref _interval);

        if (interval == 0)
        {
            _nextFrame = 0;
            return true;
        }

        var now = Stopwatch.GetTimestamp();
        var tolerance = interval / 2;

        if (_nextFrame != 0 && now < _nextFrame - tolerance)
        {
            Interlocked.Increment(ref _dropped);
            return false;
        }

        _nextFrame = _nextFrame == 0 ? now + interval : Math.Max(_nextFrame + interval, now + interval - tolerance);
        return true;
    }

    [UnmanagedCallersOnly]
    private static int OnBuffer(IntPtr pad, IntPtr info, IntPtr data) =>
        GCHandle.FromIntPtr(data).Target is GstFrameLimiter limiter && !limiter.Pass() ? ProbeDrop : ProbeOk;

    [UnmanagedCallersOnly]
    private static void FreeHandle(IntPtr data) => GCHandle.FromIntPtr(data).Free();
}
