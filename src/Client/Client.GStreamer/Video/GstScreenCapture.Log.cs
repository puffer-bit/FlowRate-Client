using Client.Application.Ports;
using Gst;
using Microsoft.Extensions.Logging;

namespace Client.GStreamer.Video;

internal sealed partial class GstScreenCapture
{
    [LoggerMessage(LogLevel.Error, "[Capture {Name}] Failed to create the video source for {Input}")]
    private static partial void LogSourceCreateFailed(ILogger logger, string name, VideoInput input);

    [LoggerMessage(LogLevel.Error, "[Capture {Name}] Failed to build the encoding branch: an element is missing or cannot be linked")]
    private static partial void LogBranchBuildFailed(ILogger logger, string name);

    [LoggerMessage(LogLevel.Warning, "[Capture {Name}] Cannot link an encoding branch candidate")]
    private static partial void LogBranchParseFailed(ILogger logger, Exception exception, string name);

    [LoggerMessage(LogLevel.Error, "[Capture {Name}] Failed to prepare a shared VA display for capture and encoding")]
    private static partial void LogVaContextFailed(ILogger logger, string name);

    [LoggerMessage(LogLevel.Information, "[Capture {Name}] Capture, preview and encoder use a shared VA display")]
    private static partial void LogVaContextReady(ILogger logger, string name);

    [LoggerMessage(LogLevel.Error, "[Capture {Name}] Failed to start the pipeline")]
    private static partial void LogStartFailed(ILogger logger, string name);

    [LoggerMessage(LogLevel.Information, "[Capture {Name}] Capturing, encoded with {Description}")]
    private static partial void LogStarted(ILogger logger, string name, string description);

    [LoggerMessage(LogLevel.Debug, "[Capture {Name}] Capture delivers {Rate:0.0} fps of {Wanted}: {Caps}")]
    private static partial void LogCaptureRate(ILogger logger, string name, double rate, int wanted, string caps);

    [LoggerMessage(LogLevel.Debug, "[Capture {Name}] The compositor hands out {Rate:0.0} fps")]
    private static partial void LogCompositorRate(ILogger logger, string name, double rate);

    [LoggerMessage(LogLevel.Debug, "[Capture {Name}] The encoder puts out {Rate:0.0} fps, {Keyframes} of them keyframes " +
        "({Unasked} not asked for); {Requests} keyframe requests, {Merged} of them merged into another")]
    private static partial void LogEncodedRate(ILogger logger, string name, double rate, int keyframes, int unasked,
        int requests, int merged);

    [LoggerMessage(LogLevel.Information, "[Capture {Name}] The encoder is fed at {Framerate:0.#} fps " +
        "(limited: {IsLimited}), at a target of {TargetKbps} kbit/s")]
    private static partial void LogFramerateLimit(ILogger logger, string name, double framerate, bool isLimited, int targetKbps);

    [LoggerMessage(LogLevel.Information, "[Capture {Name}] The encoder made a keyframe nobody asked for, {Bytes} bytes, " +
        "{SinceBitrateMs} ms after the last change of the bitrate (null: none)")]
    private static partial void LogUnaskedKeyFrame(ILogger logger, string name, int bytes, long? sinceBitrateMs);

    [LoggerMessage(LogLevel.Information, "[Capture {Name}] Measuring the stages before the encoder: {IsMeasuring}")]
    private static partial void LogStageTimer(ILogger logger, string name, bool isMeasuring);

    [LoggerMessage(LogLevel.Debug, "[Capture {Name}] Encoder caps: {Caps}")]
    private static partial void LogEncodedCaps(ILogger logger, string name, string caps);

    [LoggerMessage(LogLevel.Warning, "[Capture {Name}] Failed to hand over a captured frame")]
    private static partial void LogCaptureFailed(ILogger logger, Exception exception, string name);

    [LoggerMessage(LogLevel.Warning, "[Capture {Name}] Failed to hand over an encoded frame")]
    private static partial void LogEncodedFrameFailed(ILogger logger, Exception exception, string name);

    [LoggerMessage(LogLevel.Warning, "[Capture {Name}] Failed to hand over a preview frame")]
    private static partial void LogPreviewFrameFailed(ILogger logger, Exception exception, string name);

    [LoggerMessage(LogLevel.Warning, "[Capture {Name}] {Type} from {Source}: {Message} ({Debug})")]
    private static partial void LogPipelineMessage(ILogger logger, string name, MessageType type, string source,
        string message, string? debug);
}
