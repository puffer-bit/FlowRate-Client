using System.Collections.Generic;
using Client.Application.Ports;
using Client.Core.Media;
using Client.Core.Settings;
using Com.Flowrate.Rtc;
using Shared.Models.Media;

namespace Client.Droid.Platform.Media.WebRTC;

/// <summary>
/// Screens are not shared from Android, so there is no encoder to miss; the camera is encoded by
/// libwebrtc itself, see <see cref="AndroidCameraCapture"/>. The ones watched are decoded by
/// libwebrtc, which picks MediaCodec itself: there are no decoders to choose from.
/// </summary>
internal sealed class AndroidMediaCapabilities : IMediaCapabilities
{
    public bool HasHardwareScreenShareEncoder => true;

    public IReadOnlyList<string> ScreenShareDecoders => [];

    public IReadOnlyList<string> ScreenShareAv1Decoders => [];

    public IReadOnlyList<string> ScreenShareEncoders => [];

    public IReadOnlyList<string> ScreenShareAv1Encoders => [];

    public bool CanCaptureScreenAudio => false;

    /// <summary>The settings, then whether libwebrtc encodes the codec on this device: H.264 not on every one.</summary>
    public VideoSendBlock GetSendBlock(VideoCodec codec, VideoSettings settings)
    {
        var block = VideoSending.BySettings(codec, settings);

        return block != VideoSendBlock.None ? block
            : MediaPeer.Encodes(global::Android.App.Application.Context, codec.ToString()) ? VideoSendBlock.None
            : VideoSendBlock.NoEncoder;
    }

    /// <summary>The settings, then whether libwebrtc decodes the codec on this device: AV1 not on every one.</summary>
    public VideoWatchBlock GetWatchBlock(VideoCodec codec, H264Profile profile, VideoSettings settings)
    {
        var block = VideoWatch.BySettings(codec, profile, settings);

        if (block != VideoWatchBlock.None)
            return block;

        // VideoCodec is named as the codecs are in SDP
        return MediaPeer.Decodes(global::Android.App.Application.Context, codec.ToString())
            ? VideoWatchBlock.None
            : VideoWatchBlock.NoDecoder;
    }
}
