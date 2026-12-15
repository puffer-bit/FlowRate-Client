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
/// When GPU frames of the chosen kind fail, on the side of the pump or of the screen, the pipeline is
/// built anew for frames in memory. The new decoder needs a keyframe to start from: the frames up to
/// one are dropped and <see cref="KeyFrameNeeded"/> asks the transport for it, so the picture comes
/// back after about a second.
/// </remarks>
internal sealed partial class GstVideoDecoder : IVideoDecoder
{
    private readonly VideoCodec _codec;
    private readonly string _name;
    private readonly ILogger _logger;
    // Keep codec preferences stable when rebuilding after a surface failure.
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

        if (decoder.Build(true) is not { } pipeline)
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

    /// <param name="allowGpuSurfaces">False to deliver the frames in memory whatever the screen supports.</param>
    /// <param name="failedSurface">The GPU kind the previous pipeline failed with, for <see cref="DecodingChanged"/>.</param>
    /// <param name="failureReason">Why it failed, when that is known.</param>
    private DecoderPipeline? Build(bool allowGpuSurfaces, VideoSurfaceKinds failedSurface = VideoSurfaceKinds.None,
        string? failureReason = null)
    {
        if (VideoOutputSelector.Select(_codec, allowGpuSurfaces, _settings) is not { } chosen)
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
                DecodingChanged?.Invoke(new VideoDecoding(output.Decoder.Factory, !output.Decoder.IsSoftware,
                    output.Kind, failedSurface, failureReason));
            }

            FrameReady?.Invoke(frame);
        }, OnPumpSurfaceFailed);
    }

    // A pump found its frames cannot be delivered as they come; on its own thread
    private void OnPumpSurfaceFailed(VideoSurfaceKinds kind, string? reason)
    {
        // First, for the reason of this stream rather than of the one that failed before it. The rebuild
        // waits for this thread, so it finds the kind taken out of the supported ones
        ScheduleRebuild(kind, reason);
        VideoSurfaceSupport.ReportFailure(kind, reason);
    }

    // The screen found a kind does not work; on whatever thread it found out
    private void OnSurfaceFailed(VideoSurfaceKinds kinds) => ScheduleRebuild(kinds, VideoSurfaceSupport.FailureReason);

    private void ScheduleRebuild(VideoSurfaceKinds kinds, string? reason)
    {
        DecoderPipeline previous;

        lock (_lock)
        {
            // Only the first report of a pipeline rebuilds it
            if (_pipeline is not { IsReplaced: false } pipeline || (pipeline.Output.Kind & kinds) == 0)
                return;

            pipeline.IsReplaced = true;
            previous = pipeline;
        }

        LogSurfaceFailed(_logger, _name, previous.Output.KindName, reason);

        // Off the thread of the pump, which disposing the pump waits for
        Task.Run(() => Rebuild(previous, reason));
    }

    private void Rebuild(DecoderPipeline previous, string? failureReason)
    {
        DecoderPipeline? pipeline = null;

        try
        {
            lock (_lock)
            {
                // Disposed meanwhile, along with the pipeline
                if (_pipeline != previous)
                    return;

                _pipeline = null;
            }

            previous.Dispose();
            pipeline = Build(false, previous.Output.Kind, failureReason);
        }
        catch (Exception exception)
        {
            LogRebuildFailed(_logger, exception, _name);
        }

        bool isDisposed;

        lock (_lock)
        {
            isDisposed = _isDisposed;

            if (!isDisposed)
            {
                _pipeline = pipeline;

                // A new decoder starts from a keyframe, and everything before one would only break it
                pipeline?.Gate.WaitForKeyFrame();
            }
        }

        if (isDisposed)
        {
            pipeline?.Dispose();
            return;
        }

        if (pipeline != null)
        {
            KeyFrameNeeded?.Invoke();
            return;
        }

        LogStopped(_logger, _name);
        var decoder = previous.Output.Decoder;
        DecodingChanged?.Invoke(new VideoDecoding(decoder.Factory, !decoder.IsSoftware, VideoSurfaceKinds.None,
            previous.Output.Kind, failureReason) { IsStopped = true });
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
