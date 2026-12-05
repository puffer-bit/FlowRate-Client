using Client.GStreamer.Interop;
using Gst;

namespace Client.GStreamer.Audio;

/// <summary>
/// Puts the buffers of a macOS microphone on the running time of the pipeline it was added to.
/// </summary>
/// <remarks>
/// osxaudiosrc stamps every buffer from the sample counter of the device, and audiobasesrc takes
/// the base time of the pipeline off that instead of slaving it to the pipeline clock. A device that
/// is opened along with the microphone counts from zero, while the voice pipeline has been playing
/// since the session started, so every buffer came out at zero. audioresample took that stream for
/// a discontinuity every 40 ms and resynced, and audiobuffersplit dropped what it held each time: a
/// quarter of the voice was lost, and the others heard it crackle. A device that was already running,
/// such as a headset whose output plays the voices, counts from long before and happened to work.
/// <para>
/// The first buffer is placed at the running time it arrives at, less its own length; every next one
/// follows on by the samples before it. A gap in the sample offsets, or a DISCONT flag, means the
/// source dropped samples, and the timeline starts again from the running time. Like the timestamps
/// of a device that worked before, these follow the device clock, not the pipeline clock.
/// </para>
/// </remarks>
internal sealed class CaptureTimestamps
{
    private readonly Pipeline _pipeline;
    private readonly PadProbeCallback _callback;

    // Touched on the streaming thread of the source only
    private long _anchor = -1;
    private long _elapsed;
    private long _nextOffset = -1;
    private long _lastEnd;

    /// <summary>
    /// Restamps what leaves <paramref name="output"/>, the src pad of the microphone source, from now
    /// on. The probe lives as long as the pad; keep this instance as long as the source.
    /// </summary>
    public CaptureTimestamps(Pipeline pipeline, Pad output)
    {
        _pipeline = pipeline;
        _callback = OnBuffer;
        output.AddProbe(PadProbeType.Buffer, _callback);
    }

    private PadProbeReturn OnBuffer(Pad pad, PadProbeInfo info)
    {
        IntPtr buffer;
        bool isDiscont;

        // The wrapper holds a reference of its own, and with it the buffer would not be writable
        using (var wrapper = info.GetBuffer())
        {
            if (wrapper == null)
                return PadProbeReturn.Ok;

            buffer = wrapper.Handle;
            isDiscont = wrapper.HasFlags(BufferFlags.Discont);
        }

        var duration = GstNative.GetDuration(buffer);

        if (duration < 0 || !GstNative.IsWritable(buffer))
            return PadProbeReturn.Ok;

        var offset = GstNative.GetOffset(buffer);

        if (_anchor < 0 || isDiscont || offset < 0 || offset != _nextOffset)
        {
            var now = GstTimingNative.GetCurrentRunningTime(_pipeline.Handle);
            // Never back in time: the elements after the source take that for another discontinuity
            _anchor = Math.Max(now is { } running ? running - duration : 0, _lastEnd);
            _elapsed = 0;
        }

        var pts = _anchor + _elapsed;
        GstNative.SetPts(buffer, pts);

        // audiobasesrc computes each duration as the difference of the times of the sample offsets, so
        // their sum stays exact however long the microphone runs
        _elapsed += duration;
        _lastEnd = pts + duration;
        _nextOffset = GstNative.GetOffsetEnd(buffer);

        return PadProbeReturn.Ok;
    }
}
