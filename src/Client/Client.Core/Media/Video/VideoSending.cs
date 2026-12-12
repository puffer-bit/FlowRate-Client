using Client.Core.Sessions.Hybrid;
using Client.Core.Settings;
using Shared.Enums.WebRTC;
using Shared.Models.Media;

namespace Client.Core.Media;

/// <summary>Why a picture of ours cannot be sent in a codec.</summary>
public enum VideoSendBlock
{
    None,

    /// <summary>The user turned the encoder of the codec off in the video settings.</summary>
    EncoderOff,

    /// <summary>This device has no encoder for the codec.</summary>
    NoEncoder
}

/// <summary>The codec a screen or a camera of ours is sent in: picked by the user, or on its own.</summary>
public static class VideoSending
{
    /// <summary>The codecs the user picks from, in the order they are offered.</summary>
    public static IReadOnlyList<VideoCodec> Codecs(MediaSourceType source) => source == MediaSourceType.Camera
        ? [VideoCodec.H264, VideoCodec.VP8, VideoCodec.AV1]
        : [VideoCodec.H264, VideoCodec.AV1];

    /// <summary>
    /// The codec used until the user picks one: H.264 for a screen, the one of the session for a camera. Never AV1,
    /// whose encoders do not keep a steady speed: it is only picked by hand.
    /// </summary>
    public static VideoCodec Automatic(MediaSourceType source, MediaSettings session) =>
        source == MediaSourceType.Camera && session.CameraCodec != WebRTCVideoCodecs.AV1
            ? session.CameraCodec.ToVideoCodec()
            : VideoCodec.H264;

    /// <summary>The codec of the session, which every stream goes by on a server that takes no settings of a stream.</summary>
    public static VideoCodec OfSession(MediaSourceType source, MediaSettings session) =>
        (source == MediaSourceType.Camera ? session.CameraCodec : session.ScreenCodec).ToVideoCodec();

    /// <summary>Whether the settings keep a picture from being sent in the codec.</summary>
    public static VideoSendBlock BySettings(VideoCodec codec, VideoSettings settings) =>
        settings.IsEncoderOff(codec) ? VideoSendBlock.EncoderOff : VideoSendBlock.None;
}
