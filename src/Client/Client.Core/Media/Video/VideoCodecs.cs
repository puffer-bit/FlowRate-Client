using Client.Core.Sessions.Hybrid;
using Shared.Enums.WebRTC;
using Shared.Models.Media;

namespace Client.Core.Media;

/// <summary>The video codecs as the protocol names them, and back.</summary>
public static class VideoCodecs
{
    /// <summary>The codec a picture travels in; one the transport does not offer is sent as H.264.</summary>
    public static VideoCodec ToVideoCodec(this WebRTCVideoCodecs codec) => codec switch
    {
        WebRTCVideoCodecs.VP8 => VideoCodec.VP8,
        WebRTCVideoCodecs.AV1 => VideoCodec.AV1,
        _ => VideoCodec.H264
    };

    /// <summary>The codec by its name in the protocol.</summary>
    public static WebRTCVideoCodecs ToProtocol(this VideoCodec codec) => codec switch
    {
        VideoCodec.VP8 => WebRTCVideoCodecs.VP8,
        VideoCodec.VP9 => WebRTCVideoCodecs.VP9,
        VideoCodec.AV1 => WebRTCVideoCodecs.AV1,
        _ => WebRTCVideoCodecs.H264
    };

    /// <summary>The codec as the user is told of it.</summary>
    public static string DisplayName(this VideoCodec codec) => codec == VideoCodec.H264 ? "H.264" : codec.ToString();

    /// <summary>The codec saved by its name; null, the automatic choice, for none or one no longer known.</summary>
    public static VideoCodec? Parse(string? name) =>
        Enum.TryParse<VideoCodec>(name, out var codec) && Enum.IsDefined(codec) ? codec : null;

    /// <summary>What a track of ours or of another peer says of how its picture is sent.</summary>
    public static VideoStreamInfo ToStreamInfo(this MediaTrack track) => new()
    {
        Codec = track.MimeType.ToLowerInvariant() switch
        {
            "video/vp8" => WebRTCVideoCodecs.VP8,
            "video/h264" => WebRTCVideoCodecs.H264,
            "video/av1" => WebRTCVideoCodecs.AV1,
            _ => WebRTCVideoCodecs.Undefined
        },
        Profile = track.Profile,
        IsRtxEnabled = track is OutboundTrack { RtxSSRC: not 0 }
    };
}
