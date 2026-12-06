using Client.Core.Media;
using Shared.Models.Media;

namespace Client.Application.Ports;

/// <summary>
/// One encoded picture of a screen or a camera we watch, as it came from the network, before any decoder: for a
/// host that decodes or records it itself. Only valid during the call: copy what you keep.
/// </summary>
/// <remarks>
/// <see cref="VideoCodec.H264"/> comes as an Annex B access unit, <see cref="VideoCodec.VP8"/> as a whole frame,
/// <see cref="VideoCodec.AV1"/> as a temporal unit of OBUs. A decoder starts at a keyframe: ask for one when it
/// joins or loses pictures.
/// </remarks>
public readonly ref struct EncodedVideoPacket
{
    public EncodedVideoPacket(VideoCodec codec, ReadOnlySpan<byte> data, long timestamp, bool isKeyFrame)
    {
        Codec = codec;
        Data = data;
        Timestamp = timestamp;
        IsKeyFrame = isKeyFrame;
    }

    public VideoCodec Codec { get; }

    public ReadOnlySpan<byte> Data { get; }

    /// <summary>
    /// When the picture is to be shown, in nanoseconds of its stream, or -1 when it is not known. Only the
    /// differences between the pictures of one stream mean something.
    /// </summary>
    public long Timestamp { get; }

    public bool IsKeyFrame { get; }
}

/// <summary>An encoded picture of the screen or the camera of a user; see <see cref="EncodedVideoPacket"/>.</summary>
public delegate void ReceivedVideoPacketHandler(int userId, EncodedVideoPacket packet);

/// <summary>An encoded picture of a user from one source, as a transport hands it out.</summary>
public delegate void InboundVideoPacketHandler(int userId, MediaSourceType source, EncodedVideoPacket packet);
