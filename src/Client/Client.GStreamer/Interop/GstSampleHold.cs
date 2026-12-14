using System.Runtime.InteropServices;
using Gst;

namespace Client.GStreamer.Interop;

/// <summary>
/// Keeps the sample of a frame, and its memory mapped where it is read through a pointer, until the
/// screen is done with the frame. The decoder does not reuse the buffer before that.
/// </summary>
internal sealed class GstSampleHold : IDisposable
{
    private IntPtr _sample;
    private readonly IntPtr _mapped;
    private readonly IntPtr _info;
    private readonly bool _isBuffer;

    private GstSampleHold(Sample sample, IntPtr mapped = 0, IntPtr info = 0, bool isBuffer = false)
    {
        _sample = GstVideoNative.Ref(sample.Handle);
        _mapped = mapped;
        _info = info;
        _isBuffer = isBuffer;
    }

    /// <summary>The mapped bytes, or what the flags of the map ask for instead, such as a device pointer.</summary>
    public IntPtr Data => Marshal.ReadIntPtr(_info, GstVideoNative.MapInfoDataOffset);

    public long Size => Marshal.ReadInt64(_info, GstVideoNative.MapInfoSizeOffset);

    /// <summary>Holds the sample alone, with nothing mapped.</summary>
    public static GstSampleHold Of(Sample sample) => new(sample);

    /// <param name="buffer">The buffer of the sample, mapped for reading.</param>
    /// <returns>Null when it cannot be mapped.</returns>
    public static GstSampleHold? MapBuffer(Sample sample, IntPtr buffer) =>
        Map(sample, buffer, GstVideoNative.MapRead, true);

    /// <param name="memory">A memory of the buffer of the sample.</param>
    /// <returns>Null when it cannot be mapped.</returns>
    public static GstSampleHold? MapMemory(Sample sample, IntPtr memory, int flags) => Map(sample, memory, flags, false);

    private static GstSampleHold? Map(Sample sample, IntPtr mapped, int flags, bool isBuffer)
    {
        var info = Marshal.AllocHGlobal(GstVideoNative.MapInfoSize);
        var result = isBuffer
            ? GstVideoNative.gst_buffer_map(mapped, info, flags)
            : GstVideoNative.gst_memory_map(mapped, info, flags);

        if (result != 0)
            return new GstSampleHold(sample, mapped, info, isBuffer);

        Marshal.FreeHGlobal(info);
        return null;
    }

    public void Dispose()
    {
        var sample = Interlocked.Exchange(ref _sample, IntPtr.Zero);

        if (sample == IntPtr.Zero)
            return;

        if (_info != IntPtr.Zero)
        {
            if (_isBuffer)
                GstVideoNative.gst_buffer_unmap(_mapped, _info);
            else
                GstVideoNative.gst_memory_unmap(_mapped, _info);

            Marshal.FreeHGlobal(_info);
        }

        // The sample owns what was mapped, so it goes last
        GstVideoNative.Unref(sample);
    }
}
