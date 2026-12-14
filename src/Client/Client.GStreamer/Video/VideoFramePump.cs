using Client.Core.Media;
using Gst;
using Client.GStreamer.Interop;

namespace Client.GStreamer.Video;

/// <summary>
/// Hands the frames that arrive at an appsink to a callback as <see cref="RawVideoFrame"/>.
/// </summary>
internal sealed class VideoFramePump : IDisposable
{
    /// <summary>
    /// What the sink has to be fed with for <see cref="RawVideoFrame"/> to describe it in memory.
    /// </summary>
    public const string FrameCaps = "video/x-raw,format=BGRA";

    private readonly Action<RawVideoFrame> _onFrame;
    private readonly Action<VideoSurfaceKinds, string?> _onSurfaceFailed;
    private readonly VideoSurfaceKinds _kind;
    private readonly AppSinkReader _reader;

    // What the caps of the stream say, read again only when they change. The caps are referenced: the
    // address of freed ones may be given to the next, of another size
    private IntPtr _capsHandle;
    private VideoCapsInfo _capsInfo;

    // Writes Direct3D 11 frames into textures the compositor can open, made on the first frame
    private D3D11SharedTextureWriter? _d3d11Writer;

    /// <param name="sink">An appsink parsed from <see cref="SinkDescription"/>, already inside its bin.</param>
    /// <param name="kind">The form the frames arrive in, as the branch was built for.</param>
    /// <param name="name">Names the thread the frames are delivered on.</param>
    /// <param name="onFrame">
    /// Called on that thread. The frame is only valid during the call, so the receiver copies the
    /// pixels or retains the GPU frame it keeps.
    /// </param>
    /// <param name="onSurfaceFailed">
    /// Called on that thread for each frame of a GPU kind that cannot be delivered, with the reason when
    /// it is known.
    /// </param>
    public VideoFramePump(Element sink, VideoSurfaceKinds kind, string name, Action<RawVideoFrame> onFrame,
        Action<Exception> onError, Action<VideoSurfaceKinds, string?>? onSurfaceFailed = null)
    {
        _kind = kind;
        _onFrame = onFrame;

        // The plane layout of GPU frames is only in their video meta; planes in memory may have one
        // too, which saves the decoder from copying them into the default layout
        if (kind != VideoSurfaceKinds.None)
            GstVideoNative.AcceptVideoMeta(sink);

        _onSurfaceFailed = onSurfaceFailed ?? ((_, _) => { });
        _reader = new AppSinkReader(sink, name, Deliver, onError);
    }

    /// <summary>
    /// A sink that never waits for the clock: frames are placed in time where they are shown.
    /// Keeps only the newest pending frame; the presenter retains the frame it currently displays.
    /// </summary>
    public static string SinkDescription(string name) =>
        $"appsink name={name} max-buffers=1 drop=true enable-last-sample=false wait-on-eos=false sync=false async=false";

    private void Deliver(Sample sample)
    {
        using var caps = sample.GetCaps();

        if (caps == null || caps.GetSize() == 0)
            return;

        if (caps.Handle != _capsHandle)
        {
            _capsInfo = VideoCapsInfo.Read(caps);
            ReleaseCaps();
            _capsHandle = GstVideoNative.Ref(caps.Handle);
        }

        if (_capsInfo.Width <= 0 || _capsInfo.Height <= 0)
            return;

        using var buffer = sample.GetBuffer();

        if (buffer == null)
            return;

        var timestamp = GstVideoNative.GetPts(buffer.Handle);

        if (_kind == VideoSurfaceKinds.None)
            DeliverMemory(buffer, timestamp);
        else
            DeliverGpu(sample, buffer, timestamp);
    }

    private void DeliverMemory(Gst.Buffer buffer, long timestamp)
    {
        if (!buffer.Map(out var map, MapFlags.Read))
            return;

        try
        {
            var (width, height) = (_capsInfo.Width, _capsInfo.Height);

            // BGRA rows carry no padding
            var stride = width * 4;

            if ((long)map.Size >= (long)stride * height)
                _onFrame(new RawVideoFrame(map.DataPtr, width, height, stride) { Timestamp = timestamp });
        }
        finally
        {
            buffer.Unmap(map);
        }
    }

    private void DeliverGpu(Sample sample, Gst.Buffer buffer, long timestamp)
    {
        GpuVideoFrame? frame = _kind switch
        {
            VideoSurfaceKinds.DmaBuf => GstDmaBufFrame.TryCreate(sample, buffer.Handle, _capsInfo),
            VideoSurfaceKinds.CudaGl => CudaGlFrame.TryCreate(sample, buffer.Handle, _capsInfo),
            VideoSurfaceKinds.D3D11Shared => (_d3d11Writer ??= new D3D11SharedTextureWriter()).Write(buffer.Handle, _capsInfo),
            _ => GstMemoryYuvFrame.TryCreate(sample, buffer.Handle, _capsInfo)
        };

        if (frame != null)
        {
            Hand(frame, timestamp);
            return;
        }

        // The writer also skips a frame while all its textures are in use
        if (_d3d11Writer is { IsBroken: false })
            return;

        // Told for every frame, not once: the first may come before the decoder knows this pump
        _onSurfaceFailed(_kind, _d3d11Writer?.Failure);
    }

    // The callback retains what it keeps; the reference of the pump goes back right after
    private void Hand(GpuVideoFrame frame, long timestamp)
    {
        try
        {
            _onFrame(new RawVideoFrame(IntPtr.Zero, frame.Width, frame.Height, 0) { Timestamp = timestamp, Gpu = frame });
        }
        finally
        {
            frame.Dispose();
        }
    }

    /// <summary>
    /// Stops the delivery and waits for a frame that is being delivered. Call before the sink is shut down.
    /// </summary>
    public void Dispose()
    {
        _reader.Dispose();
        _d3d11Writer?.Dispose();
        ReleaseCaps();
    }

    private void ReleaseCaps()
    {
        var caps = Interlocked.Exchange(ref _capsHandle, IntPtr.Zero);

        if (caps != IntPtr.Zero)
            GstVideoNative.Unref(caps);
    }
}
