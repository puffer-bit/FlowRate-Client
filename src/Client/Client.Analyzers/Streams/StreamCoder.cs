using Client.Core.Media;

namespace Client.Analyzers.Streams;

/// <summary>What encodes the stream we show, or decodes the one we watch, on this device.</summary>
/// <param name="Name">The name users know it by, such as "NVIDIA NVENC".</param>
/// <param name="IsHardware">The GPU does the work, not the CPU; null when it cannot be told.</param>
/// <remarks>The encoder of the one who shows a watched stream is not known here: nothing sends it to us.</remarks>
public sealed record StreamCoder(bool IsEncoder, string Name, bool? IsHardware)
{
    // What libwebrtc calls the decoders that run on the CPU
    private static readonly string[] SoftwareImplementations =
        ["libvpx", "dav1d", "ffmpeg", "openh264", "libaom", "c2.android.", "omx.google."];

    public static StreamCoder? Of(StreamPerf? stream)
    {
        if (stream?.Encoder is { } encoder)
            return new StreamCoder(true, VideoElementNames.Of(encoder.Element), !VideoElementNames.IsSoftware(encoder.Element));

        if (stream?.Decoder is { } decoder)
            return new StreamCoder(false, VideoElementNames.Of(decoder.Element), decoder.IsHardware);

        // libwebrtc decodes itself, as on Android
        return stream?.Receive?.DecoderImplementation is { Length: > 0 } implementation
            ? new StreamCoder(false, implementation, IsHardwareImplementation(implementation))
            : null;
    }

    private static bool? IsHardwareImplementation(string implementation)
    {
        if (SoftwareImplementations.Any(name => implementation.Contains(name, StringComparison.OrdinalIgnoreCase)))
            return false;

        return implementation.StartsWith("c2.", StringComparison.OrdinalIgnoreCase) ||
               implementation.StartsWith("omx.", StringComparison.OrdinalIgnoreCase)
            ? true
            : null;
    }
}
