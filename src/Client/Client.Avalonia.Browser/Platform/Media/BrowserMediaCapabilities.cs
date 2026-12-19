using System.Collections.Generic;
using Client.Application.Ports;
using Client.Core.Media;
using Client.Core.Settings;
using Shared.Models.Media;

namespace Client.Browser.Platform.Media;

/// <summary>
/// What the browser decodes and encodes: the codecs its receivers and senders take, by the decoder and the encoder it
/// picks itself, so there is none to choose. It captures the screen and its sound itself, see BrowserCapture.
/// </summary>
internal sealed class BrowserMediaCapabilities : IMediaCapabilities
{
    public bool HasHardwareScreenShareEncoder => false;
    public IReadOnlyList<string> ScreenShareDecoders => [];
    public IReadOnlyList<string> ScreenShareAv1Decoders => [];
    public IReadOnlyList<string> ScreenShareEncoders => [];
    public IReadOnlyList<string> ScreenShareAv1Encoders => [];
    public bool CanCaptureScreenAudio => true;

    public IReadOnlyList<string> GetScreenShareDecoders(VideoCodec codec) => [];

    // The encoders of the settings are not shown in the browser, so none of them can block a codec
    public VideoSendBlock GetSendBlock(VideoCodec codec, VideoSettings settings) =>
        BrowserVideo.Encodes(codec) ? VideoSendBlock.None : VideoSendBlock.NoEncoder;

    // The browser names no encoder before it encodes: no advice goes by one
    public string? GetEncoder(VideoCodec codec, VideoSettings settings) => null;

    // Nor does it tell in advance whether the video card encodes: no warning of the processor
    public bool HasHardwareEncoder(VideoCodec codec) => true;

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
