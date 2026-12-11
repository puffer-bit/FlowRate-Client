using Client.Core.Media;

namespace Client.GStreamer.Video;

/// <summary>Encoded frame boundaries shared by capture and decoding.</summary>
public sealed record VideoCodecPipeline(string Caps, string? Parser, string? EncoderCaps = null)
{
    public string Parse => Parser is { } parser ? parser + " ! " : "";

    public string Capture => (EncoderCaps is { } caps ? caps + " ! " : "") + Parse + Caps;

    /// <param name="isH264High">H.264 is encoded in High instead of Constrained Baseline.</param>
    public static VideoCodecPipeline For(VideoCodec codec, bool isH264High = false) => codec switch
    {
        VideoCodec.H264 => isH264High ? H264High : H264,
        VideoCodec.VP8 => Vp8,
        VideoCodec.AV1 => Av1,
        VideoCodec.VP9 => Vp9,
        _ => throw new ArgumentOutOfRangeException(nameof(codec), codec, null)
    };

    // The SFU announces constrained baseline; parameter sets accompany every keyframe for late viewers.
    // VideoToolbox names no constrained baseline, only a baseline that uses none of what the
    // constrained one leaves out, so on macOS it is taken where the encoder offers nothing else
    private static readonly VideoCodecPipeline H264 = new(
        "video/x-h264,stream-format=byte-stream,alignment=au", "h264parse config-interval=-1",
        OperatingSystem.IsMacOS()
            ? "video/x-h264,profile=(string){constrained-baseline,baseline}"
            : "video/x-h264,profile=constrained-baseline");

    // High: CABAC and 8x8 transforms, the same picture in fewer bits; only hardware encoders make it here
    private static readonly VideoCodecPipeline H264High = new(
        "video/x-h264,stream-format=byte-stream,alignment=au", "h264parse config-interval=-1",
        "video/x-h264,profile=high");
    private static readonly VideoCodecPipeline Vp8 = new("video/x-vp8", null);
    private static readonly VideoCodecPipeline Av1 = new(
        "video/x-av1,parsed=true,stream-format=obu-stream,alignment=tu", "av1parse");
    private static readonly VideoCodecPipeline Vp9 = new("video/x-vp9", null);
}
