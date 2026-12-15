using Client.Core.Media;
using Microsoft.Extensions.Logging;

namespace Client.GStreamer.Video;

internal sealed partial class GstVideoDecoder
{
    [LoggerMessage(LogLevel.Information, "[Decoder {Name}] First frame decoded, {Width}x{Height} as {Kind}")]
    private static partial void LogFirstFrame(ILogger logger, string name, int width, int height, string kind);

    [LoggerMessage(LogLevel.Error, "[Decoder {Name}] No decoder of {Codec} in the runtime")]
    private static partial void LogNoDecoder(ILogger logger, string name, VideoCodec codec);

    [LoggerMessage(LogLevel.Warning,
        "[Decoder {Name}] Frames as {Kind} cannot be shown ({Reason}), decoding into memory from the next keyframe")]
    private static partial void LogSurfaceFailed(ILogger logger, string name, string kind, string? reason);

    [LoggerMessage(LogLevel.Warning,
        "[Decoder {Name}] The decoder fell behind, frames dropped up to the next keyframe ({Dropped} so far)")]
    private static partial void LogFramesDropped(ILogger logger, string name, long dropped);

    [LoggerMessage(LogLevel.Warning, "[Decoder {Name}] Failed to rebuild the decoding pipeline")]
    private static partial void LogRebuildFailed(ILogger logger, Exception exception, string name);

    [LoggerMessage(LogLevel.Error,
        "[Decoder {Name}] The decoding pipeline could not be built anew: the picture stays still until the stream is opened again")]
    private static partial void LogStopped(ILogger logger, string name);
}
