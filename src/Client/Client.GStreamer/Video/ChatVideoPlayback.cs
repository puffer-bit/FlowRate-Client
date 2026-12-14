using Gst;

using Client.Application.Chat;
using Client.Core.Media;

namespace Client.GStreamer.Video;

/// <summary>A local video pipeline, accessed exclusively from its owning UI thread.</summary>
public sealed class ChatVideoPlayback : IDisposable
{
    private readonly Pipeline _pipeline;
    private readonly Bus _bus;
    public bool IsPlaying { get; private set; }
    public bool HasEnded { get; private set; }
    public double Position { get; private set; }
    public double Duration { get; private set; }
    public double Volume { get; private set; }

    private readonly VideoFramePump _pump;
    private bool _disposed;

    // A position to go to once the stream knows its duration, for a pipeline rebuilt mid-playback. Until then
    // the pipeline is paused and its frames, of the start of the video, are not shown.
    private double _pendingSeek;

    /// <summary>
    /// The frames are YUV planes as decoded, uploaded and converted by the OpenGL presenter;
    /// otherwise BGRA converted on the CPU.
    /// </summary>
    public bool DeliversYuv { get; }

    // Set when the video plays while it downloads
    private readonly StreamingSource? _streaming;

    /// <summary>True while the video waits for bytes that have not arrived yet.</summary>
    public bool IsWaiting => _streaming?.IsWaiting == true;

    /// <param name="startAt">Seconds to start from; the picture starts paused there unless <paramref name="play"/>.</param>
    public ChatVideoPlayback(string path, Action<RawVideoFrame> onFrame, double volume = 1, double startAt = 0,
        bool play = true)
        : this(path, null, onFrame, volume, startAt, play)
    {
    }

    /// <summary>Plays an attachment while it downloads, which the caller keeps until this is disposed.</summary>
    /// <inheritdoc cref="ChatVideoPlayback(string, Action{RawVideoFrame}, double, double, bool)"/>
    /// <param name="fileName">The name of the attachment, whose extension tells its container.</param>
    public ChatVideoPlayback(StreamingDownload download, string? fileName, Action<RawVideoFrame> onFrame,
        double volume = 1, double startAt = 0, bool play = true)
        : this(null, new StreamingSource(download, fileName), onFrame, volume, startAt, play)
    {
    }

    private ChatVideoPlayback(string? path, StreamingSource? streaming, Action<RawVideoFrame> onFrame, double volume,
        double startAt, bool play)
    {
        _streaming = streaming;
        DeliversYuv = VideoSurfaceSupport.Supports(VideoSurfaceKinds.YuvMemory);
        _pipeline = (Pipeline)Global.ParseLaunch("playbin");
        // Decoders output NV12 or I420 anyway, so videoconvert passes them through and only converts
        // other formats (10-bit, 4:4:4). qos lets a decoder that falls behind skip late frames.
        var caps = DeliversYuv ? "video/x-raw,format=(string){NV12,I420}" : VideoFramePump.FrameCaps;
        using var output = Global.ParseBinFromDescription(
            $"videoconvert n-threads=0 ! {caps} ! " +
            "appsink name=frames max-buffers=1 drop=true enable-last-sample=false wait-on-eos=false sync=true qos=true",
            true);
        _pipeline.SetProperty("video-sink", output);
        // The pump owns the sink wrapper until it stops.
        var sink = output.GetByName("frames")!;
        _pendingSeek = startAt;
        _pump = new VideoFramePump(sink, DeliversYuv ? VideoSurfaceKinds.YuvMemory : VideoSurfaceKinds.None, "chat_video",
            frame =>
            {
                if (Volatile.Read(ref _pendingSeek) <= 0)
                    onFrame(frame);
            }, exception => Interlocked.Exchange(ref _frameError, exception));
        _bus = _pipeline.GetBus();
        try
        {
            if (streaming != null)
            {
                _pipeline.ConnectSignal("source-setup", (_, args) =>
                {
                    if (args.Length > 0 && args[0] is Element source)
                        streaming.Attach(source);
                    return null;
                }, false);
                streaming.ForceType(_pipeline);
                _pipeline.SetProperty("uri", StreamingSource.Uri);
            }
            else
                _pipeline.SetProperty("uri", new System.Uri(Path.GetFullPath(path!)).AbsoluteUri);
            SetVolume(volume);
            Position = startAt;
            SetPlaying(play);
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    public void SetVolume(double volume)
    {
        volume = Math.Clamp(volume, 0, 1);
        _pipeline.SetProperty("volume", volume);
        Volume = volume;
    }

    public void SetPlaying(bool playing)
    {
        if (playing && HasEnded)
        {
            Seek(0);
            HasEnded = false;
        }
        if (_pipeline.SetState(playing && _pendingSeek <= 0 ? State.Playing : State.Paused) == StateChangeReturn.Failure)
            throw new InvalidOperationException("Video pipeline could not change state.");
        IsPlaying = playing;
    }

    public void Seek(double seconds)
    {
        if (_pendingSeek > 0)
        {
            // Not there yet: goes to the newer position instead
            Volatile.Write(ref _pendingSeek, Math.Max(seconds, 0.001));
            Position = Math.Max(seconds, 0);
            return;
        }
        seconds = Math.Clamp(seconds, 0, Duration);
        // A read waiting for bytes elsewhere would hold the seek until they arrive
        _streaming?.InterruptReads();
        if (!_pipeline.SeekSimple(Format.Time, SeekFlags.Flush | SeekFlags.Accurate,
                (long)(seconds * 1_000_000_000)))
            return;
        HasEnded = false;
        Position = seconds;
    }

    private Exception? _frameError;

    public void Update()
    {
        if (Interlocked.Exchange(ref _frameError, null) is { } error)
            throw new InvalidOperationException("Video frame delivery failed.", error);
        if (_streaming?.Failure is { } failure)
            throw new IOException("The video stopped downloading.", failure);
        using var message = _bus.PopFiltered(MessageType.Error | MessageType.Eos);
        if (message?.Type == MessageType.Error)
        {
            var (gstError, debug) = message.ParseError();
            throw new InvalidOperationException($"Video playback failed: {gstError.Message} ({debug})");
        }
        if (_pipeline.QueryDuration(Format.Time, out var duration) && duration > 0)
            Duration = duration / 1_000_000_000d;
        if (_pendingSeek > 0 && Duration > 0 &&
            _pipeline.GetState(out _, out _, new ClockTime(0)) == StateChangeReturn.Success)
        {
            var target = _pendingSeek;
            Volatile.Write(ref _pendingSeek, 0);
            Seek(target);
            if (IsPlaying)
                SetPlaying(true);
            return;
        }
        if (_pendingSeek > 0)
            return;
        if (_pipeline.QueryPosition(Format.Time, out var position) && position >= 0)
            Position = position / 1_000_000_000d;
        if (message?.Type == MessageType.Eos)
        {
            _pipeline.SetState(State.Paused);
            IsPlaying = false;
            HasEnded = true;
            Position = Duration;
        }
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        _pump.Dispose();
        _streaming?.Stop();
        _pipeline.SetState(State.Null);
        _bus.Dispose();
        _pipeline.Dispose();
    }
}
