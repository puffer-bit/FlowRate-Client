using System.Globalization;
using Client.Core.Media;
using Client.Core.Settings;
using Client.GStreamer.Interop;
using Gst;
using Microsoft.Extensions.Logging;

namespace Client.GStreamer.Video;

/// <summary>
/// One pipeline of a <see cref="GstVideoDecoder"/>, until it is replaced or the decoder is disposed: an
/// appsrc, the chain of a <see cref="VideoOutput"/> and a <see cref="VideoFramePump"/>.
/// </summary>
internal sealed partial class DecoderPipeline : IDisposable
{
    private const string SourceName = "input";
    private const string SinkName = "frames";
    private const string DecoderName = "decoder";

    // Past a few queued frames the frames up to the next keyframe are dropped and one is asked for, so
    // a decoder that fell behind, or a stalled drawing, cannot leave the picture late for good, nor
    // broken until the sender's own next keyframe. The frames keep the timestamps of their stream,
    // and nothing waits for the clock. Allow retransmission bursts without the old two seconds of
    // capacity at 60 fps. The gate enforces time and byte limits without silently losing references.
    private const int MaxQueuedFrames = 60;
    private const ulong MaxQueuedBytes = 8 * 1024 * 1024;
    private const ulong MaxQueuedTime = 500_000_000;

    private readonly Pipeline _pipeline;
    private readonly Element _source;
    private readonly VideoFramePump _pump;
    private readonly GstBusWatcher _bus;

    public VideoOutput Output { get; }

    public EncodedFrameGate Gate { get; }

    /// <summary>Measures the decoder; null when it has not the pads for it.</summary>
    public GstCodecTimer? Timer { get; }

    /// <summary>The stop of the decoder was scheduled for a failure of this pipeline.</summary>
    public bool IsFailed { get; set; }

    private DecoderPipeline(Pipeline pipeline, VideoOutput output, string name, ILogger logger,
        Action<VideoOutput, RawVideoFrame> onFrame, Action<VideoSurfaceKinds, string?> onSurfaceFailed,
        Action<DecoderPipeline, string> onError)
    {
        _pipeline = pipeline;
        Output = output;
        _source = pipeline.GetByName(SourceName)!;
        Gate = new EncodedFrameGate(_source, MaxQueuedFrames, MaxQueuedBytes, MaxQueuedTime);

        _bus = new GstBusWatcher(pipeline.GetBus(), GstFailure.Types,
            message =>
            {
                var failure = GstFailure.From(message);
                LogPipelineMessage(logger, name, failure);

                // A warning lets the picture go on; an error ends the pipeline
                if (failure.IsError)
                    onError(this, failure.Message);
            }, $"decoder_{name}", logger);

        _pump = new VideoFramePump(pipeline.GetByName(SinkName)!, output.Kind, $"video_{name}", frame => onFrame(output, frame),
            exception => LogFrameFailed(logger, exception, name), onSurfaceFailed);

        using var decoder = pipeline.GetByName(DecoderName);
        Timer = decoder == null ? null : GstCodecTimer.Attach(decoder);
    }

    /// <summary>Builds and starts a pipeline for the output.</summary>
    /// <param name="onFrame">
    /// Called on the thread of the pump, see <see cref="VideoFramePump"/>, with the output really built.
    /// </param>
    /// <param name="onSurfaceFailed">The same; may be called before this returns.</param>
    /// <param name="onError">
    /// The pipeline posted an error, with its text; called on the thread of the bus, which disposing the
    /// pipeline waits for.
    /// </param>
    /// <returns>Null when it could not be made, which is logged.</returns>
    public static DecoderPipeline? Create(VideoCodec codec, VideoOutput output, string name, ILogger logger,
        VideoSettings settings, Action<VideoOutput, RawVideoFrame> onFrame, Action<VideoSurfaceKinds, string?> onSurfaceFailed,
        Action<DecoderPipeline, string> onError)
    {
        var parsed = Parse(codec, output, name, logger, settings);

        // An element of the chosen chain is missing after all: the plain chain needs none of them
        if (parsed == null && VideoOutputSelector.Plain(output.Decoder) is var plain && plain != output)
        {
            output = plain;
            parsed = Parse(codec, output, name, logger, settings);
        }

        if (parsed == null)
            return null;

        var pipeline = new DecoderPipeline(parsed, output, name, logger, onFrame, onSurfaceFailed, onError);

        if (parsed.SetState(State.Playing) != StateChangeReturn.Failure)
        {
            LogDecoding(logger, name, output, output.KindName);
            return pipeline;
        }

        pipeline._bus.Drain(failure => LogPipelineMessage(logger, name, failure));
        LogStartFailed(logger, name, output);
        pipeline.Dispose();
        return null;
    }

    private static Pipeline? Parse(VideoCodec codec, VideoOutput output, string name, ILogger logger, VideoSettings settings)
    {
        // The parser fills in the caps the decoders negotiate on, such as the profile
        var encoded = VideoCodecPipeline.For(codec);
        var description = string.Format(CultureInfo.InvariantCulture,
            "appsrc name={0} is-live=true format=time do-timestamp=false max-buffers={1} max-bytes={2} max-time={3} " +
            "leaky-type=none block=false caps=\"{4}\" ! {5}{6} ! {7}",
            SourceName, MaxQueuedFrames, MaxQueuedBytes, MaxQueuedTime, encoded.Caps, encoded.Parse,
            output.ToLaunchString(DecoderName), VideoFramePump.SinkDescription(SinkName));
        Pipeline? pipeline = null;

        try
        {
            pipeline = (Pipeline)Global.ParseLaunch(description);
            using var decoder = pipeline.GetByName(DecoderName)!;
            CodecParameters.Apply(decoder, output.Decoder.Factory, settings.CodecOverrides);
            return pipeline;
        }
        catch (Exception exception)
        {
            // A missing element fails the parse
            LogBuildFailed(logger, exception, name, output);
            pipeline?.Dispose();
            return null;
        }
    }

    public void Dispose()
    {
        Timer?.Dispose();

        // Stopped first: the pump must not pull from a sink that is shutting down
        _pump.Dispose();
        _pipeline.SetState(State.Null);
        _bus.Dispose();
        _source.Dispose();
        _pipeline.Dispose();
    }

    [LoggerMessage(LogLevel.Information, "[Decoder {Name}] Decoding: {Chain}, frames as {Kind}")]
    private static partial void LogDecoding(ILogger logger, string name, VideoOutput chain, string kind);

    [LoggerMessage(LogLevel.Error, "[Decoder {Name}] Failed to build the decoding pipeline: {Chain}")]
    private static partial void LogBuildFailed(ILogger logger, Exception exception, string name, VideoOutput chain);

    [LoggerMessage(LogLevel.Error, "[Decoder {Name}] Failed to start the pipeline: {Chain}")]
    private static partial void LogStartFailed(ILogger logger, string name, VideoOutput chain);

    [LoggerMessage(LogLevel.Warning, "[Decoder {Name}] Failed to hand over a video frame")]
    private static partial void LogFrameFailed(ILogger logger, Exception exception, string name);

    [LoggerMessage(LogLevel.Warning, "[Decoder {Name}] {Failure}")]
    private static partial void LogPipelineMessage(ILogger logger, string name, GstFailure failure);
}
