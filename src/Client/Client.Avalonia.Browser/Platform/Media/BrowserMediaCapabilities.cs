using System.Collections.Generic;
using Client.Application.Ports;
using Client.Core.Media;
using Client.Core.Settings;
using Shared.Models.Media;

namespace Client.Browser.Platform.Media;

/// <summary>
/// What the browser decodes: the codecs its receivers take, by the decoder it picks itself, so there is no decoder to
/// choose. Nothing is encoded or captured here.
/// </summary>
internal sealed class BrowserMediaCapabilities : IMediaCapabilities
{
    public bool HasHardwareScreenShareEncoder => false;
    public IReadOnlyList<string> ScreenShareDecoders => [];
    public IReadOnlyList<string> ScreenShareAv1Decoders => [];
    public IReadOnlyList<string> ScreenShareEncoders => [];
    public IReadOnlyList<string> ScreenShareAv1Encoders => [];
    public bool CanCaptureScreenAudio => false;

    public IReadOnlyList<string> GetScreenShareDecoders(VideoCodec codec) => [];

    public VideoSendBlock GetSendBlock(VideoCodec codec, VideoSettings settings) => VideoSendBlock.NoEncoder;

    public string? GetEncoder(VideoCodec codec, VideoSettings settings) => null;

    public CodecPropertyOverride? GetScreenShareBitrateOverride(VideoCodec codec, VideoSettings settings) => null;

    /// <summary>
    /// Why a picture is not decoded here: the browser does not take the codec, or not H.264 High. The settings of the
    /// decoders are not shown in the browser, so none of them can block it.
    /// </summary>
    public VideoWatchBlock GetWatchBlock(VideoCodec codec, H264Profile profile, VideoSettings settings)
    {
        if (!BrowserVideo.Decodes(codec))
            return VideoWatchBlock.NoDecoder;

        return codec == VideoCodec.H264 && profile == H264Profile.High && !BrowserVideo.DecodesH264High
            ? VideoWatchBlock.H264HighUnsupported
            : VideoWatchBlock.None;
    }
}
