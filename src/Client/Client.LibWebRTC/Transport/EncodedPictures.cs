using Client.Application.Ports;
using Client.Core.Media;
using Shared.Models.Media;

namespace Client.LibWebRTC.Transport;

/// <summary>Hands an encoded picture libwebrtc delivered out as an <see cref="EncodedVideoPacket"/>.</summary>
internal static class EncodedPictures
{
    public static unsafe void Deliver(InboundVideoPacketHandler received, int userId, MediaSourceType source,
        VideoCodec codec, EncodedVideoFrame frame) =>
        received(userId, source, new EncodedVideoPacket(codec, new ReadOnlySpan<byte>((void*)frame.Data, frame.Length),
            frame.Timestamp, frame.IsKeyFrame));
}
