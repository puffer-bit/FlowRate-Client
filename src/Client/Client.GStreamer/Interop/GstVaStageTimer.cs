using System.Diagnostics;
using System.Runtime.InteropServices;
using Client.Core.Media;
using Gst;

namespace Client.GStreamer.Interop;

/// <summary>
/// Tells apart what a captured picture waits for before a VA-API encoder: the compositor finishing it,
/// then the GPU scaling and converting it. Without this both are part of the time of the encoder, which
/// is handed the picture while the GPU still works on it.
/// </summary>
/// <remarks>
/// <para>
/// For diagnostics only, turned on by <see cref="Variable"/>: it waits for the GPU on the streaming
/// thread where the pipeline would go on at once, so the stages no longer overlap.
/// </para>
/// <para>
/// Both probes sit on the pads of the postprocessor and run on its one streaming thread. They live as
/// long as the pads and hold the timer weakly.
/// </para>
/// </remarks>
internal sealed unsafe class GstVaStageTimer
{
    /// <summary>The environment variable that turns the measuring on when it is 1.</summary>
    public const string Variable = "FLOWRATE_SCREEN_STAGES";

    [DllImport(NativeLibraries.GStreamer)]
    private static extern IntPtr gst_element_get_static_pad(IntPtr element, [MarshalAs(UnmanagedType.LPUTF8Str)] string name);

    [DllImport(NativeLibraries.GStreamer)]
    private static extern ulong gst_pad_add_probe(IntPtr pad, int mask,
        delegate* unmanaged<IntPtr, IntPtr, IntPtr, int> callback, IntPtr data,
        delegate* unmanaged<IntPtr, void> destroy);

    [DllImport(NativeLibraries.GStreamer)]
    private static extern IntPtr gst_pad_probe_info_get_buffer(IntPtr info);

    [DllImport(NativeLibraries.GStreamer)]
    private static extern void gst_object_unref(IntPtr instance);

    [DllImport(NativeLibraries.GStreamer)]
    private static extern IntPtr gst_buffer_peek_memory(IntPtr buffer, uint index);

    [DllImport(NativeLibraries.GstAllocators)]
    private static extern int gst_is_dmabuf_memory(IntPtr memory);

    [DllImport(NativeLibraries.GstAllocators)]
    private static extern int gst_dmabuf_memory_get_fd(IntPtr memory);

    // The system one, as in GstVaContext
    [DllImport("libva.so.2")]
    private static extern int vaSyncSurface(IntPtr display, uint surface);

    [DllImport("libc", EntryPoint = "poll")]
    private static extern int Poll(ref PollFd descriptor, nuint count, int timeoutMs);

    [StructLayout(LayoutKind.Sequential)]
    private struct PollFd
    {
        public int Descriptor;
        public short Events;
        public short Returned;
    }

    private const string VaLibrary = "libgstva-1.0.so.0";
    private const int ProbeBuffer = 1 << 4;
    private const int ProbeOk = 1;
    private const short PollIn = 1;
    private const int MaxWaitMs = 100;
    private const uint InvalidSurface = uint.MaxValue;

    private readonly delegate* unmanaged<IntPtr, uint> _surfaceOf;
    private readonly delegate* unmanaged<IntPtr, IntPtr> _displayOf;
    private readonly delegate* unmanaged<IntPtr, IntPtr> _handleOf;
    private readonly LatencyWindow _source = new();
    private readonly LatencyWindow _convert = new();

    // Only touched by the streaming thread; 0 while no picture is being converted
    private long _convertStarted;

    private GstVaStageTimer(IntPtr surfaceOf, IntPtr displayOf, IntPtr handleOf)
    {
        _surfaceOf = (delegate* unmanaged<IntPtr, uint>)surfaceOf;
        _displayOf = (delegate* unmanaged<IntPtr, IntPtr>)displayOf;
        _handleOf = (delegate* unmanaged<IntPtr, IntPtr>)handleOf;
    }

    public static bool IsEnabled =>
        OperatingSystem.IsLinux() && Environment.GetEnvironmentVariable(Variable) == "1";

    /// <summary>Attaches to a vapostproc that hands VA surfaces to the encoder.</summary>
    /// <returns>Null when the library of the VA plugin or a pad is missing.</returns>
    public static GstVaStageTimer? Attach(Element postprocessor)
    {
        // By its bare name this is the copy the plugin has already loaded, which depends on the libva
        // of the system
        if (!NativeLibrary.TryLoad(VaLibrary, out var library) ||
            !NativeLibrary.TryGetExport(library, "gst_va_buffer_get_surface", out var surfaceOf) ||
            !NativeLibrary.TryGetExport(library, "gst_va_buffer_peek_display", out var displayOf) ||
            !NativeLibrary.TryGetExport(library, "gst_va_display_get_va_dpy", out var handleOf))
            return null;

        var sink = gst_element_get_static_pad(postprocessor.Handle, "sink");
        var source = gst_element_get_static_pad(postprocessor.Handle, "src");
        GstVaStageTimer? timer = null;

        if (sink != IntPtr.Zero && source != IntPtr.Zero)
        {
            timer = new GstVaStageTimer(surfaceOf, displayOf, handleOf);

            // Each probe frees its handle when the pad drops it
            gst_pad_add_probe(sink, ProbeBuffer, &OnCaptured,
                GCHandle.ToIntPtr(GCHandle.Alloc(timer, GCHandleType.Weak)), &FreeHandle);
            gst_pad_add_probe(source, ProbeBuffer, &OnConverted,
                GCHandle.ToIntPtr(GCHandle.Alloc(timer, GCHandleType.Weak)), &FreeHandle);
        }

        if (sink != IntPtr.Zero)
            gst_object_unref(sink);

        if (source != IntPtr.Zero)
            gst_object_unref(source);

        return timer;
    }

    /// <summary>How long the pictures since the previous take waited for each stage.</summary>
    public EncoderStages Take() => new(_source.Take(), _convert.Take());

    // The DMA-BUF becomes readable once what the compositor draws into it is done
    private void WaitForSource(IntPtr buffer)
    {
        _convertStarted = 0;
        var memory = buffer == IntPtr.Zero ? IntPtr.Zero : gst_buffer_peek_memory(buffer, 0);

        if (memory != IntPtr.Zero && gst_is_dmabuf_memory(memory) != 0)
        {
            var descriptor = new PollFd { Descriptor = gst_dmabuf_memory_get_fd(memory), Events = PollIn };
            var started = Stopwatch.GetTimestamp();

            // A failed poll measured nothing; one that ran out of time counts as that long
            if (Poll(ref descriptor, 1, MaxWaitMs) >= 0)
                _source.Add(Stopwatch.GetElapsedTime(started).TotalMilliseconds);
        }

        _convertStarted = Stopwatch.GetTimestamp();
    }

    private void WaitForConversion(IntPtr buffer)
    {
        if (_convertStarted == 0 || buffer == IntPtr.Zero)
            return;

        var surface = _surfaceOf(buffer);
        var display = _displayOf(buffer);

        if (surface != InvalidSurface && display != IntPtr.Zero && vaSyncSurface(_handleOf(display), surface) == 0)
            _convert.Add(Stopwatch.GetElapsedTime(_convertStarted).TotalMilliseconds);

        _convertStarted = 0;
    }

    [UnmanagedCallersOnly]
    private static int OnCaptured(IntPtr pad, IntPtr info, IntPtr data)
    {
        try
        {
            if (GCHandle.FromIntPtr(data).Target is GstVaStageTimer timer)
                timer.WaitForSource(gst_pad_probe_info_get_buffer(info));
        }
        catch (Exception)
        {
            // Nothing may leave a streaming thread
        }

        return ProbeOk;
    }

    [UnmanagedCallersOnly]
    private static int OnConverted(IntPtr pad, IntPtr info, IntPtr data)
    {
        try
        {
            if (GCHandle.FromIntPtr(data).Target is GstVaStageTimer timer)
                timer.WaitForConversion(gst_pad_probe_info_get_buffer(info));
        }
        catch (Exception)
        {
            // Nothing may leave a streaming thread
        }

        return ProbeOk;
    }

    [UnmanagedCallersOnly]
    private static void FreeHandle(IntPtr data) => GCHandle.FromIntPtr(data).Free();
}
