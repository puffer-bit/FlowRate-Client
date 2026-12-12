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
