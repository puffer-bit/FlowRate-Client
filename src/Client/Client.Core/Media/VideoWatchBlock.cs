using Client.Core.Settings;
using Shared.Models.Media;

namespace Client.Core.Media;

/// <summary>Why a picture of another peer cannot be watched here; <see cref="None"/> when it can.</summary>
public enum VideoWatchBlock
{
    None,

    /// <summary>The user turned the decoder of the codec off.</summary>
    DecoderOff,

    /// <summary>The picture is H.264 High, and the user turned decoding it off.</summary>
    H264HighOff,

    /// <summary>The picture is H.264 High, and the decoder in use makes Constrained Baseline only.</summary>
    H264HighUnsupported,

    /// <summary>This device has no decoder of the codec.</summary>
    NoDecoder
}

public static class VideoWatch
{
    /// <summary>What the settings alone say of watching a picture; the decoder itself is not asked.</summary>
    public static VideoWatchBlock BySettings(VideoCodec codec, H264Profile profile, VideoSettings settings) =>
        settings.IsDecoderOff(codec) ? VideoWatchBlock.DecoderOff
        : codec == VideoCodec.H264 && profile == H264Profile.High && !settings.IsH264HighDecodingEnabled
            ? VideoWatchBlock.H264HighOff
            : VideoWatchBlock.None;
}
