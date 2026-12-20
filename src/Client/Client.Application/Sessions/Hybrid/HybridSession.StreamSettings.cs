using Client.Application.Ports;
using Client.Core.Media;
using Client.Core.Sessions.Hybrid;
using Client.Core.Settings;
using Shared.Enums.WebRTC;
using Shared.Models.Media;
using Shared.Protocol;

namespace Client.Application.Sessions.Hybrid;

/// <summary>How our own pictures are sent: as their sender chose, where the server takes that, or as the session says.</summary>
public sealed partial class HybridSession
{
    private IReadOnlyList<WebRTCVideoCodecs>? _decodedCodecs;

    public bool CanChooseStreamSettings => HasServerFeature(ServerFeatures.StreamSettings);

    private bool HasServerFeature(string feature) =>
        _coordinatorSession.CoordinatorModel?.Features.Contains(feature) ?? false;

    // By the device alone: a decoder turned off in the settings is the choice of its user
    public IReadOnlyList<WebRTCVideoCodecs>? DecodedCodecs => _capabilities == null
        ? null
        : _decodedCodecs ??= MediaSettings.SupportedVideoCodecs
            .Where(codec => _capabilities.GetWatchBlock(codec.ToVideoCodec(), H264Profile.ConstrainedBaseline,
                new VideoSettings()) != VideoWatchBlock.NoDecoder)
            .ToArray();

    public InboundStreamSettings ReceiveSettings => new()
    {
        IsVideoNackEnabled = MediaTransferSettings.Current.IsVideoNackEnabled,
        IsAudioNackEnabled = MediaTransferSettings.Current.IsAudioNackEnabled
    };

    public VideoCodec GetSendCodec(MediaSourceType source, ScreenShareSettings settings) => CanChooseStreamSettings
        ? settings.Codec ?? VideoSending.Automatic(source, Model.Media)
        : VideoSending.OfSession(source, Model.Media);

    // A host that encodes the pictures itself follows the codec of the session unless it picked one
    private VideoCodec SendCodecOf(MediaSourceType source, VideoInput input, ScreenShareSettings settings) =>
        input is EncodedVideoInput && settings.Codec == null
            ? VideoSending.OfSession(source, Model.Media)
            : GetSendCodec(source, settings);

    /// <summary>What we ask of the server for a picture; null where it goes by the settings of the session.</summary>
    private OutboundStreamSettings? StreamSettingsOf(MediaSourceType source, VideoInput input,
        ScreenShareSettings settings) => CanChooseStreamSettings
        ? new OutboundStreamSettings
        {
            VideoCodec = SendCodecOf(source, input, settings).ToProtocol(), IsRtxEnabled = settings.IsRtxEnabled,
            KeyFrameRequestDelayMs = MediaTransferSettings.Current.KeyFrameRequestDelayMs
        }
        : null;

    // The pauses of a screen are part of its sound: only a voice goes quiet
    private OutboundStreamSettings? SoundSettingsOf(MediaSourceType source) => CanChooseStreamSettings
        ? new OutboundStreamSettings
        {
            IsFecEnabled = MediaTransferSettings.Current.IsFecEnabled,
            IsDtxEnabled = source == MediaSourceType.Microphone && MediaTransferSettings.Current.IsVoiceDtxEnabled
        }
        : null;
}
