using System.Collections.Generic;
using System.Linq;
using Client.Application.Ports;
using Client.Core.Media;
using Client.Core.Settings;
using Shared.Models.Media;

namespace Client.Browser.Platform.Media;

/// <summary>
/// What the browser decodes, by WebCodecs: per codec "Browser (GPU)" and "Browser (CPU)", as
/// <see cref="BrowserVideo"/> found them. Nothing is encoded or captured here.
/// </summary>
internal sealed class BrowserMediaCapabilities : IMediaCapabilities
{
    // Pictures are not shown yet: until the worker decodes them, nothing is asked for
    private static readonly bool ShowsPictures = false;

    public bool HasHardwareScreenShareEncoder => false;
    public IReadOnlyList<string> ScreenShareDecoders => BrowserVideo.GetDecoders(VideoCodec.H264);
    public IReadOnlyList<string> ScreenShareAv1Decoders => BrowserVideo.GetDecoders(VideoCodec.AV1);
    public IReadOnlyList<string> ScreenShareEncoders => [];
    public IReadOnlyList<string> ScreenShareAv1Encoders => [];
    public bool CanCaptureScreenAudio => false;

    // Every codec has its own choice here, VP8 and VP9 too
    public IReadOnlyList<string> GetScreenShareDecoders(VideoCodec codec) => BrowserVideo.GetDecoders(codec);

    public VideoSendBlock GetSendBlock(VideoCodec codec, VideoSettings settings) => VideoSendBlock.NoEncoder;

    public string? GetEncoder(VideoCodec codec, VideoSettings settings) => null;

    public CodecPropertyOverride? GetScreenShareBitrateOverride(VideoCodec codec, VideoSettings settings) => null;

    public VideoWatchBlock GetWatchBlock(VideoCodec codec, H264Profile profile, VideoSettings settings) =>
        ShowsPictures ? GetDecoderBlock(codec, profile, settings) : VideoWatchBlock.NoDecoder;

    /// <summary>The decoder the settings lead to: the picked mode while the browser has it, or the first; null without any.</summary>
    public static string? GetDecoder(VideoCodec codec, VideoSettings settings)
    {
        if (settings.IsDecoderOff(codec))
            return null;

        var available = BrowserVideo.GetDecoders(codec);
        return settings.GetDecoder(codec) is { } preferred && available.Contains(preferred)
            ? preferred : available.FirstOrDefault();
    }

    /// <summary>
    /// Why a picture is not decoded here: by the settings, with no mode for the codec, or as H.264 High goes to a
    /// mode that does not take it.
    /// </summary>
    private static VideoWatchBlock GetDecoderBlock(VideoCodec codec, H264Profile profile, VideoSettings settings)
    {
        var block = VideoWatch.BySettings(codec, profile, settings);

        if (block != VideoWatchBlock.None)
            return block;

        return GetDecoder(codec, settings) switch
        {
            null => VideoWatchBlock.NoDecoder,
            { } mode when codec == VideoCodec.H264 && profile == H264Profile.High
                          && !BrowserVideo.H264HighDecoders.Contains(mode) => VideoWatchBlock.H264HighUnsupported,
            _ => VideoWatchBlock.None
        };
    }
}
