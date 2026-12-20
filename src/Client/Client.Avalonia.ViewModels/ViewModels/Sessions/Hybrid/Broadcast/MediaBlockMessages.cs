using Client.Avalonia.Localization;
using Client.Core.Media;

namespace Client.ViewModels.Sessions.Hybrid;

/// <summary>Why a picture cannot be sent or watched here, in the same words on every button, tile and list.</summary>
public static class MediaBlockMessages
{
    /// <summary>Null when the picture can be watched.</summary>
    public static string? Get(VideoWatchBlock block, VideoCodec codec) => block switch
    {
        VideoWatchBlock.DecoderOff => Strings.Get("media.block.decoderOff"),
        VideoWatchBlock.H264HighOff => Strings.Get("media.block.h264HighOff"),
        VideoWatchBlock.H264HighUnsupported => Strings.Get("media.block.h264HighUnsupported"),
        VideoWatchBlock.NoDecoder => Strings.Format("media.block.noDecoder", ("codec", codec.DisplayName())),
        _ => null
    };

    /// <summary>Null when the picture can be sent.</summary>
    public static string? Get(VideoSendBlock block, VideoCodec codec) => block switch
    {
        VideoSendBlock.EncoderOff => Strings.Format("media.block.encoderOff", ("codec", codec.DisplayName())),
        VideoSendBlock.NoEncoder => Strings.Format("media.block.noEncoder", ("codec", codec.DisplayName())),
        _ => null
    };

    /// <summary>How many participants could not play the codec; null for none.</summary>
    public static string? CannotDecode(int participants, VideoCodec codec) => participants == 0
        ? null
        : Strings.Format("media.audience.cannotDecode", ("count", participants), ("codec", codec.DisplayName()));
}
