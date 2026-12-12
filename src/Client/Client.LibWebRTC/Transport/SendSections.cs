using System.Globalization;
using Client.Core.Media;
using Client.Core.Sessions.Hybrid;
using Client.WebRTC.Sdp;
using Shared.Models.Media;

namespace Client.LibWebRTC.Transport;

/// <summary>
/// The sections we send in, as the description of the SFU answers our offer of them and offers them in later
/// rounds. libwebrtc encodes by what the receiver asks for in its description, and the receiver here is the
/// SFU, described by us: so these sections are what sets the codecs, FEC, DTX and the bitrates of what we send.
/// </summary>
internal static class SendSections
{
    // The bitrate of the voice
    private const int VoiceBitrate = 64000;

    // The sound of a screen, stereo at a bitrate that keeps music clean
    private const int ScreenSoundBitrate = 128000;

    private const string TransportCcFeedback = "transport-cc";

    /// <summary>
    /// The header extensions of a section we send in, by the ids of our offer. Where the SFU answers with
    /// transport-cc feedback, every packet carries its number on the transport, and libwebrtc estimates the
    /// bandwidth by the delays the feedback reports. Where it does not, the section has none: libwebrtc
    /// would take the missing feedback for a network that delivers nothing, and lower the bitrate of a
    /// screen to its least. AV1 needs the dependency descriptor, by which the SFU finds its keyframes.
    /// </summary>
    public static IReadOnlyList<SdpHeaderExtension> HeaderExtensionsOf(OutboundTrack outbound, OfferedSection offered)
    {
        var extensions = new List<SdpHeaderExtension>();

        if (outbound.TransportCcExtensionId > 0)
            extensions.Add(new SdpHeaderExtension(outbound.TransportCcExtensionId, SdpHeaderExtension.TransportWideCcUri));

        if (RtpCodec.VideoCodecOf(outbound.MimeType) == VideoCodec.AV1 &&
            offered.ExtensionId(SdpHeaderExtension.Av1DependencyDescriptorUri) is > 0 and var dependencyDescriptor)
            extensions.Add(new SdpHeaderExtension(dependencyDescriptor, SdpHeaderExtension.Av1DependencyDescriptorUri));

        return extensions;
    }

    /// <summary>The codec with transport-cc feedback where its section has the extension for it.</summary>
    public static RtpCodec WithFeedback(RtpCodec codec, IReadOnlyList<SdpHeaderExtension> extensions) =>
        extensions.Any(extension => extension.Uri == SdpHeaderExtension.TransportWideCcUri)
            ? codec.RtcpFeedback.Contains(TransportCcFeedback)
                ? codec
                : codec with { RtcpFeedback = [..codec.RtcpFeedback, TransportCcFeedback] }
            : codec with { RtcpFeedback = codec.RtcpFeedback.Where(feedback => feedback != TransportCcFeedback).ToList() };

    /// <summary>
    /// The codec of a section we send a voice or the sound of a screen in: its format parameters set
    /// FEC, DTX and the bitrate.
    /// </summary>
    public static RtpCodec SoundCodecOf(OutboundTrack outbound) => RtpCodec.FromOutbound(outbound) with
    {
        // The sound of a screen is stereo, and never has DTX: a quiet passage of a film is not a pause
        FormatParameters = outbound.SourceType == MediaSourceType.Screen
            ? string.Create(CultureInfo.InvariantCulture,
                $"minptime=10;useinbandfec={(outbound.IsFecEnabled ? 1 : 0)};usedtx=0;stereo=1;sprop-stereo=1;maxaveragebitrate={ScreenSoundBitrate}")
            : string.Create(CultureInfo.InvariantCulture,
                $"minptime=10;useinbandfec={(outbound.IsFecEnabled ? 1 : 0)};usedtx={(outbound.IsDtxEnabled ? 1 : 0)};maxaveragebitrate={VoiceBitrate}")
    };

    /// <summary>The format parameters without the bitrates <see cref="VideoCodecOf"/> adds.</summary>
    public static string WithoutBitrates(string? formatParameters) => formatParameters is null ? string.Empty : string.Join(';',
        formatParameters.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(parameter => !parameter.StartsWith("x-google-", StringComparison.OrdinalIgnoreCase) ||
                                !parameter.Contains("-bitrate=", StringComparison.OrdinalIgnoreCase)));

    /// <summary>
    /// The codec of a section we send a screen or a camera in. libwebrtc takes the bitrates of the remote
    /// description as the bounds of its estimate: it starts at the one the user set, never goes above
    /// it, and goes down when the network loses packets.
    /// </summary>
    /// <param name="offeredFormat">The fmtp our offer has for the payload type, which the answer keeps.</param>
    public static RtpCodec VideoCodecOf(OutboundTrack outbound, OutgoingVideo video, string offeredFormat = "")
    {
        var codec = RtpCodec.FromOutbound(outbound);

        if (!string.IsNullOrEmpty(offeredFormat))
            codec = codec with { FormatParameters = offeredFormat };
        var bitrates = string.Create(CultureInfo.InvariantCulture,
            $"x-google-start-bitrate={video.Settings.EffectiveBitrateKbps};x-google-max-bitrate={video.Settings.EffectiveBitrateKbps};x-google-min-bitrate={video.MinKbps}");

        return codec with
        {
            FormatParameters = string.IsNullOrEmpty(codec.FormatParameters) ? bitrates : $"{codec.FormatParameters};{bitrates}",
            // The SFU asks for lost packets only where it took the RTX stream of our offer, and takes them only there
            RtxPayloadType = outbound.RtxPayloadType > 0 && outbound.RtxSSRC != 0 ? outbound.RtxPayloadType : null
        };
    }
}
