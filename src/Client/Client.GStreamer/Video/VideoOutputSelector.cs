using Client.Core.Media;
using Client.Core.Settings;
using Gst;

namespace Client.GStreamer.Video;

/// <summary>
/// A decoder and what follows it up to the appsink.
/// </summary>
/// <param name="Kind">
/// The form the frames leave in: a GPU kind, <see cref="VideoSurfaceKinds.YuvMemory"/> for NV12 or I420
/// planes in memory, or <see cref="VideoSurfaceKinds.None"/> for BGRA pixels in memory.
/// </param>
/// <param name="Tail">What follows the decoder, as a gst-launch fragment.</param>
internal sealed record VideoOutput(VideoDecoderElement Decoder, VideoSurfaceKinds Kind, string Tail)
{
    /// <summary>The whole chain as a gst-launch fragment.</summary>
    /// <param name="decoderName">Names the decoder in its pipeline.</param>
    public string ToLaunchString(string decoderName) => $"{Decoder.Factory} name={decoderName} ! {Tail}";

    /// <summary>The form of the frames for the log.</summary>
    public string KindName => Kind == VideoSurfaceKinds.None ? "BGRA" : Kind.ToString();

    public override string ToString() => $"{Decoder.Factory} ! {Tail}";
}

/// <summary>
/// Picks in what form the frames of a decoder are delivered, from the video settings, what the user
/// interface can show without copying and what the registry offers.
/// </summary>
/// <remarks>
/// Whatever cannot be used falls back to the plain path: the decoder hands its frames over in
/// memory, as NV12 or I420 when an OpenGL presenter uploads the planes (videoconvert passes them
/// through untouched), or turned into BGRA by videoconvert for the bitmap. Converting on
/// the GPU first and downloading BGRA is not faster: on AMD with VA-API, reading BGRA back from
/// vapostproc gave 28 frames per second at 1080p, the plain path 144.
/// </remarks>
internal static class VideoOutputSelector
{
    private const string D3D11ToBgra = "d3d11convert ! video/x-raw(memory:D3D11Memory),format=BGRA";

    // What decoders output anyway; anything else (10-bit, 4:4:4) is converted by videoconvert
    private const string YuvCaps = "video/x-raw,format=(string){NV12,I420}";

    /// <summary>The caps of frames in memory, as <see cref="VideoFramePump"/> takes them for the kind.</summary>
    public static string MemoryCaps(VideoSurfaceKinds kind) =>
        kind == VideoSurfaceKinds.YuvMemory ? YuvCaps : VideoFramePump.FrameCaps;

    /// <summary>The kind of frames in memory the screen takes: the YUV planes when it uploads them itself.</summary>
    public static VideoSurfaceKinds MemoryKind =>
        VideoSurfaceSupport.Supports(VideoSurfaceKinds.YuvMemory) ? VideoSurfaceKinds.YuvMemory : VideoSurfaceKinds.None;

    /// <param name="allowGpuSurfaces">False to deliver frames in memory whatever is supported.</param>
    /// <returns>Null when the system has no decoder for the codec.</returns>
    public static VideoOutput? Select(VideoCodec codec, bool allowGpuSurfaces, VideoSettings settings)
    {
        if (VideoDecoderSelector.Select(codec, settings) is not { } decoder)
            return null;

        var isShared = allowGpuSurfaces && settings.IsZeroCopyEnabled && VideoSurfaceSupport.Supports(decoder.Surface);

        return decoder.Surface switch
        {
            VideoSurfaceKinds.D3D11Shared => ForD3D11(decoder, isShared),
            VideoSurfaceKinds.DmaBuf when isShared =>
                new VideoOutput(decoder, decoder.Surface, "video/x-raw(memory:DMABuf),format=DMA_DRM"),
            VideoSurfaceKinds.CudaGl when isShared =>
                new VideoOutput(decoder, decoder.Surface, "video/x-raw(memory:CUDAMemory),format=NV12"),
            _ => Plain(decoder)
        };
    }

    private static VideoOutput ForD3D11(VideoDecoderElement decoder, bool isShared)
    {
        if (!Has("d3d11convert"))
            return Plain(decoder);

        var head = decoder.GpuCaps == null ? "" : $"{decoder.GpuCaps} ! ";

        if (isShared)
            return new VideoOutput(decoder, VideoSurfaceKinds.D3D11Shared, head + D3D11ToBgra);

        if (!Has("d3d11download"))
            return Plain(decoder);

        // Without a shared texture the planes as decoded are downloaded for the screen to upload: NV12
        // is under half of BGRA, and a screen of 144 fps fell behind on the download of BGRA. For the
        // bitmap the GPU still converts to BGRA, so only the download is left to the CPU
        var kind = MemoryKind;
        var convert = kind == VideoSurfaceKinds.YuvMemory ? "" : D3D11ToBgra + " ! ";

        return new VideoOutput(decoder, kind, $"{head}{convert}d3d11download ! {MemoryCaps(kind)}");
    }

    /// <summary>
    /// Frames in memory: the YUV planes as decoded when the screen uploads them, otherwise
    /// converted to BGRA by the CPU and copied, the path frames always took.
    /// </summary>
    public static VideoOutput Plain(VideoDecoderElement decoder)
    {
        var kind = MemoryKind;
        return new VideoOutput(decoder, kind, $"videoconvert ! {MemoryCaps(kind)}");
    }

    private static bool Has(string factory)
    {
        using var found = ElementFactory.Find(factory);
        return found != null;
    }
}
