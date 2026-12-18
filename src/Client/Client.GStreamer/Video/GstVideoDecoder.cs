using Client.Application.Ports;
using Client.Core.Media;
using Client.Core.Settings;
using Microsoft.Extensions.Logging;

namespace Client.GStreamer.Video;

/// <summary>
/// Decodes one watched stream in a <see cref="DecoderPipeline"/> of its own, the way
/// <see cref="VideoOutputSelector"/> picks.
/// </summary>
/// <remarks>
/// When the decoding pipeline posts an error, or GPU frames of the chosen kind fail on the side of the pump
/// or of the screen, the stream stops and <see cref="DecodingChanged"/> tells why. Nothing is rebuilt or
/// switched in its place: the choice of the decoder and of the way to the screen stays the user's.
/// </remarks>
internal sealed partial class GstVideoDecoder : IVideoDecoder
{
    private readonly VideoCodec _codec;
    private readonly string _name;
    private readonly ILogger _logger;
    private readonly VideoSettings _settings;

    // Guards the pipeline, its gate and the statistics. A pipeline is never disposed under it: that waits
    // for the thread of the pump, which may be waiting for the lock
    private readonly Lock _lock = new();
    private readonly DecoderStatistics _statistics = new();
    private DecoderPipeline? _pipeline;
    private bool _isDisposed;

    public event Action<RawVideoFrame>? FrameReady;
    public event Action<VideoDecoding>? DecodingChanged;
    public event Action? KeyFrameNeeded;

    private GstVideoDecoder(VideoCodec codec, string name, ILogger logger, VideoSettings settings)
    {
        _settings = settings with { CodecOverrides = settings.CodecOverrides.ToArray() };
        _codec = codec;
        _name = name;
        _logger = logger;
    }

    /// <returns>Null when the runtime has no decoder of the codec or an element is missing.</returns>
    public static GstVideoDecoder? Create(VideoCodec codec, string name, ILogger logger, VideoSettings? settings = null)
    {
        var decoder = new GstVideoDecoder(codec, name, logger, settings ?? VideoSettings.Current);

        if (decoder.Build() is not { } pipeline)
            return null;

        decoder._pipeline = pipeline;
        VideoSurfaceSupport.Failed += decoder.OnSurfaceFailed;

        return decoder;
    }

    public void Push(EncodedVideoFrame frame)
    {
        long dropped;
        bool isStarting;

        lock (_lock)
        {
            if (_pipeline is not { } pipeline)
                return;

            pipeline.Timer?.NotePushed(frame.Timestamp);
            var isKeyFrameNeeded = pipeline.Gate.Push(frame);
            isStarting = pipeline.Gate.IsStarting;

            // A new decoder was never given the frames before its keyframe
            if (!isStarting)
                _statistics.NotePushed();

            if (!isKeyFrameNeeded)
                return;

            dropped = pipeline.Gate.Dropped;
        }

        if (!isStarting)
            LogFramesDropped(_logger, _name, dropped);

        KeyFrameNeeded?.Invoke();
    }

    public DecoderPerf? TakePerf()
    {
        lock (_lock)
            return _pipeline is { } pipeline ? _statistics.Take(pipeline) : null;
    }

    private DecoderPipeline? Build()
    {
        if (VideoOutputSelector.Select(_codec, true, _settings) is not { } chosen)
        {
            LogNoDecoder(_logger, _name, _codec);
            return null;
        }

        // The first frame of each pipeline is logged and reported: whether the picture got through is
        // not told otherwise
        var isFirstFrame = true;

        return DecoderPipeline.Create(_codec, chosen, _name, _logger, _settings, (output, frame) =>
        {
            if (isFirstFrame)
            {
                isFirstFrame = false;
                LogFirstFrame(_logger, _name, frame.Width, frame.Height, output.KindName);
                DecodingChanged?.Invoke(new VideoDecoding(output.Decoder.Factory, !output.Decoder.IsSoftware, output.Kind));
            }

            FrameReady?.Invoke(frame);
        }, OnPumpSurfaceFailed, OnPipelineError);
    }

    // A pump found its frames cannot be delivered as they come; on its own thread
    private void OnPumpSurfaceFailed(VideoSurfaceKinds kind, string? reason)
    {
        // First, for the reason of this stream rather than of the one that failed before it
        ScheduleStop(pipeline => (pipeline.Output.Kind & kind) != 0, kind, reason);
        VideoSurfaceSupport.ReportFailure(kind, reason);
    }

    // The screen found a kind does not work; on whatever thread it found out
    private void OnSurfaceFailed(VideoSurfaceKinds kinds) =>
        ScheduleStop(pipeline => (pipeline.Output.Kind & kinds) != 0, kinds, VideoSurfaceSupport.FailureReason);

    // The decoding pipeline posted an error; on the thread of its bus
    private void OnPipelineError(DecoderPipeline failed, string reason) =>
        ScheduleStop(pipeline => pipeline == failed, VideoSurfaceKinds.None, reason);

    /// <summary>
    /// Stops the stream for good and tells why: nothing is rebuilt or switched, the user opens the stream again
    /// or picks another decoder or way to the screen.
    /// </summary>
    private void ScheduleStop(Func<DecoderPipeline, bool> concerns, VideoSurfaceKinds failedSurface, string? reason)
    {
        DecoderPipeline previous;

        lock (_lock)
        {
            // Only the first report of a pipeline stops it
            if (_pipeline is not { IsFailed: false } pipeline || !concerns(pipeline))
                return;

            pipeline.IsFailed = true;
            previous = pipeline;
        }

        LogStopped(_logger, _name, previous.Output.KindName, reason);

        // Off the threads of the pump and of the bus, which disposing the pipeline waits for
        Task.Run(() => Stop(previous, failedSurface, reason));
    }

    private void Stop(DecoderPipeline previous, VideoSurfaceKinds failedSurface, string? reason)
    {
        lock (_lock)
        {
            // Disposed meanwhile, along with the pipeline
            if (_pipeline != previous)
                return;

            _pipeline = null;
        }

        try
        {
            previous.Dispose();
        }
        catch (Exception exception)
        {
            LogDisposeFailed(_logger, exception, _name);
        }

        var decoder = previous.Output.Decoder;
        DecodingChanged?.Invoke(new VideoDecoding(decoder.Factory, !decoder.IsSoftware, VideoSurfaceKinds.None,
            failedSurface, reason) { IsStopped = true });
    }

    public void Dispose()
    {
        DecoderPipeline? pipeline;

        lock (_lock)
        {
            if (_isDisposed)
                return;

            _isDisposed = true;
            pipeline = _pipeline;
            _pipeline = null;
        }

        VideoSurfaceSupport.Failed -= OnSurfaceFailed;
        pipeline?.Dispose();
    }
}
