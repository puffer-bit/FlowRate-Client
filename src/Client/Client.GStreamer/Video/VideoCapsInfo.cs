using Client.Core.Media;
using Gst;

namespace Client.GStreamer.Video;

/// <summary>
/// What the caps of a video stream say about its frames.
/// </summary>
internal readonly record struct VideoCapsInfo(int Width, int Height, string? Format, uint DrmFourcc,
    ulong DrmModifier, VideoColorMatrix Matrix, bool IsFullRange)
{
    public static VideoCapsInfo Read(Caps caps)
    {
        using var structure = caps.GetStructure(0);

        structure.GetInt("width", out var width);
        structure.GetInt("height", out var height);

        var (fourcc, modifier) = ParseDrmFormat(structure.GetString("drm-format"));
        var (matrix, isFullRange) = ParseColorimetry(structure.GetString("colorimetry"));

        return new VideoCapsInfo(width, height, structure.GetString("format"), fourcc, modifier, matrix, isFullRange);
    }

    // "NV12:0x0200000000000004", or "NV12" for a linear layout
    private static (uint Fourcc, ulong Modifier) ParseDrmFormat(string? value)
    {
        if (string.IsNullOrEmpty(value))
            return (0, 0);

        var parts = value.Split(':');
        var name = parts[0].PadRight(4)[..4];
        var fourcc = (uint)name[0] | (uint)name[1] << 8 | (uint)name[2] << 16 | (uint)name[3] << 24;
        ulong modifier = 0;

        if (parts.Length > 1)
        {
            var text = parts[1].StartsWith("0x", StringComparison.OrdinalIgnoreCase) ? parts[1][2..] : parts[1];
            ulong.TryParse(text, System.Globalization.NumberStyles.HexNumber, null, out modifier);
        }

        return (fourcc, modifier);
    }

    // A name such as "bt709", or "range:matrix:transfer:primaries" with GstVideoColorRange 1 for full
    // and GstVideoColorMatrix 4 or 5 for BT.601
    private static (VideoColorMatrix, bool) ParseColorimetry(string? value)
    {
        if (string.IsNullOrEmpty(value))
            return (VideoColorMatrix.Bt709, false);

        var parts = value.Split(':');

        if (parts.Length >= 2)
            return (parts[1] is "4" or "5" ? VideoColorMatrix.Bt601 : VideoColorMatrix.Bt709, parts[0] == "1");

        return value switch
        {
            "bt601" or "smpte170m" => (VideoColorMatrix.Bt601, false),
            "jpeg" => (VideoColorMatrix.Bt601, true),
            "sRGB" => (VideoColorMatrix.Bt709, true),
            _ => (VideoColorMatrix.Bt709, false)
        };
    }
}
