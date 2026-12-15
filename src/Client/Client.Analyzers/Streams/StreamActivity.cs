using Client.Core.Media;

namespace Client.Analyzers.Streams;

/// <summary>Tells a stream that fares well from one nothing is known of yet.</summary>
public static class StreamActivity
{
    /// <summary>
    /// The window holds media of the stream, so having no issues means something. Our own still screen may give
    /// the encoder nothing for a while, so for it being measured is enough.
    /// </summary>
    public static bool HasData(StreamPerf? stream) => stream switch
    {
        null => false,
        { IsOwn: true } => stream.Encoder != null || stream.Send != null,
        _ => stream.Receive is { Packets: > 0 } || stream.Decoder is { InputPerSecond: > 0 }
    };
}
