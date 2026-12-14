using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Client.GStreamer.Interop;

/// <summary>
/// Reads of a video buffer the binding has no wrapper for: its timestamp, the layout of its
/// planes and the DMA-BUF descriptors of its memories.
/// </summary>
internal static class GstVideoNative
{
    [DllImport(NativeLibraries.GstVideo)]
    private static extern IntPtr gst_buffer_get_video_meta(IntPtr buffer);

    [DllImport(NativeLibraries.GStreamer)]
    private static extern uint gst_buffer_n_memory(IntPtr buffer);

    [DllImport(NativeLibraries.GStreamer)]
    internal static extern IntPtr gst_buffer_peek_memory(IntPtr buffer, uint index);

    [DllImport(NativeLibraries.GStreamer)]
    private static extern int gst_buffer_find_memory(IntPtr buffer, nuint offset, nuint size,
        out uint index, out uint length, out nuint skip);

    [DllImport(NativeLibraries.GStreamer)]
    private static extern IntPtr gst_mini_object_ref(IntPtr miniObject);

    [DllImport(NativeLibraries.GStreamer)]
    private static extern void gst_mini_object_unref(IntPtr miniObject);

    [DllImport(NativeLibraries.GStreamer)]
    internal static extern int gst_buffer_map(IntPtr buffer, IntPtr info, int flags);

    [DllImport(NativeLibraries.GStreamer)]
    internal static extern void gst_buffer_unmap(IntPtr buffer, IntPtr info);

    [DllImport(NativeLibraries.GStreamer)]
    internal static extern int gst_memory_map(IntPtr memory, IntPtr info, int flags);

    [DllImport(NativeLibraries.GStreamer)]
    internal static extern void gst_memory_unmap(IntPtr memory, IntPtr info);

    [DllImport(NativeLibraries.GstAllocators)]
    private static extern int gst_is_dmabuf_memory(IntPtr memory);

    [DllImport(NativeLibraries.GstAllocators)]
    private static extern int gst_dmabuf_memory_get_fd(IntPtr memory);

    // GstMapInfo: memory, flags with padding, data, size, maxsize, then user data and padding
    internal const int MapInfoSize = 128;
    internal const int MapInfoDataOffset = 16;
    internal const int MapInfoSizeOffset = 24;

    internal const int MapRead = 1;

    /// <summary>
    /// GST_MAP_FLAG_LAST &lt;&lt; 1, which CUDA and Direct3D 11 memory both take for "on the GPU", with
    /// the writes still pending finished.
    /// </summary>
    internal const int MapGpu = (1 << 16) << 1;

    /// <summary>Where a GstMemory of a plugin goes on after the GstMemory itself.</summary>
    internal const int MemorySize = 112;

    // GstMemory: the mini object, allocator, parent, maxsize and align come before offset
    private const int MemoryOffsetOffset = 96;

    // GstVideoMeta: GstMeta (16), buffer, flags, format, id, width, height, n_planes, then
    // gsize offset[4] and gint stride[4]
    private const int VideoMetaPlanesOffset = 44;
    private const int VideoMetaOffsetsOffset = 48;
    private const int VideoMetaStridesOffset = 80;

    private const ulong ClockTimeNone = ulong.MaxValue;

    /// <summary>The presentation timestamp of a buffer in nanoseconds, or -1 when it has none.</summary>
    public static long GetPts(IntPtr buffer)
    {
        var pts = (ulong)Marshal.ReadInt64(buffer, GstNative.BufferPtsOffset);

        return pts == ClockTimeNone || pts > long.MaxValue ? -1 : (long)pts;
    }

    /// <summary>
    /// The offset and the stride of every plane, as the producer of the buffer set them.
    /// </summary>
    /// <returns>Null when the buffer carries no video meta.</returns>
    public static (long Offset, int Stride)[]? GetPlaneLayout(IntPtr buffer)
    {
        var meta = gst_buffer_get_video_meta(buffer);

        if (meta == IntPtr.Zero)
            return null;

        var count = Math.Clamp(Marshal.ReadInt32(meta, VideoMetaPlanesOffset), 0, 4);
        var planes = new (long, int)[count];

        for (var plane = 0; plane < count; plane++)
            planes[plane] = (Marshal.ReadInt64(meta, VideoMetaOffsetsOffset + plane * 8),
                Marshal.ReadInt32(meta, VideoMetaStridesOffset + plane * 4));

        return planes;
    }

    /// <summary>
    /// The DMA-BUF descriptor holding the byte at <paramref name="offset"/> of the buffer, and
    /// where that byte is inside it.
    /// </summary>
    /// <returns>Null when the byte is not in a DMA-BUF memory.</returns>
    public static (int Fd, long Offset)? FindDmaBuf(IntPtr buffer, long offset)
    {
        if (gst_buffer_find_memory(buffer, (nuint)offset, 1, out var index, out _, out var skip) == 0)
            return null;

        var memory = gst_buffer_peek_memory(buffer, index);

        if (memory == IntPtr.Zero || gst_is_dmabuf_memory(memory) == 0)
            return null;

        var fd = gst_dmabuf_memory_get_fd(memory);

        if (fd < 0)
            return null;

        return (fd, Marshal.ReadInt64(memory, MemoryOffsetOffset) + (long)skip);
    }

    public static uint GetMemoryCount(IntPtr buffer) => gst_buffer_n_memory(buffer);

    [DllImport(NativeLibraries.GStreamer)]
    private static extern IntPtr gst_pad_probe_info_get_query(IntPtr info);

    [DllImport(NativeLibraries.GStreamer)]
    private static extern void gst_query_add_allocation_meta(IntPtr query, IntPtr api, IntPtr parameters);

    [DllImport(NativeLibraries.GstVideo)]
    private static extern IntPtr gst_video_meta_api_get_type();

    // GST_QUERY_ALLOCATION, and where GstQuery keeps its type: right after the mini object
    // (number << 8) | flags, the flags being downstream (2) and serialized (4)
    private const int QueryAllocation = (140 << 8) | 2 | 4;
    private const int QueryTypeOffset = 64;

    /// <summary>
    /// Makes an appsink tell upstream it reads the plane layout from the video meta. A decoder that
    /// hands out DMA-BUF frames refuses to negotiate without it ("DMABuf caps negotiated without the
    /// mandatory support of VideoMeta").
    /// </summary>
    /// <returns>False when the sink has no sink pad.</returns>
    public static unsafe bool AcceptVideoMeta(Gst.Element appsink) =>
        GstPadProbe.Attach(appsink, "sink", GstPadProbe.PushedQuery, &OnQuery);

    // Runs on a streaming thread: no wrappers, only the native calls. appsink itself refuses the
    // allocation query, so the probe answers it: no pool, only the meta
    [UnmanagedCallersOnly]
    private static int OnQuery(IntPtr pad, IntPtr info, IntPtr data)
    {
        var query = gst_pad_probe_info_get_query(info);

        if (query == IntPtr.Zero || Marshal.ReadInt32(query, QueryTypeOffset) != QueryAllocation)
            return GstPadProbe.Ok;

        gst_query_add_allocation_meta(query, gst_video_meta_api_get_type(), IntPtr.Zero);
        return GstPadProbe.Handled;
    }

    /// <summary>Takes a reference to a sample, buffer or caps.</summary>
    public static IntPtr Ref(IntPtr miniObject) => gst_mini_object_ref(miniObject);

    public static void Unref(IntPtr miniObject) => gst_mini_object_unref(miniObject);
}
