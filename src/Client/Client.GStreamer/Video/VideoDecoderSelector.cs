using Client.Core.Media;
using Client.Core.Settings;
using Gst;

namespace Client.GStreamer.Video;

/// <summary>A decoder of the runtime and what it can do here.</summary>
/// <param name="Factory">The name of its element.</param>
/// <param name="Surface">
/// The way its frames can reach the screen without passing through memory, or
/// <see cref="VideoSurfaceKinds.None"/> for a decoder that delivers in memory only.
/// </param>
/// <param name="GpuCaps">What it has to be asked to output to stay on the GPU, when it would not by itself.</param>
/// <param name="IsTrial">Picked by hand in the settings, never by itself.</param>
internal sealed record VideoDecoderElement(string Factory, VideoSurfaceKinds Surface = VideoSurfaceKinds.None,
    string? GpuCaps = null, bool IsTrial = false)
{
    public bool IsSoftware => VideoElementNames.IsSoftware(Factory);
}

/// <summary>
/// Picks the video decoder the same way <see cref="VideoEncoderSelector"/> picks the encoder: by
/// what the registry offers, hardware first and the software one as the last resort. AV1 on Windows and
/// Linux is the exception: dav1d comes first, and the hardware is picked by hand in the settings.
/// </summary>
public static class VideoDecoderSelector
{
    // VideoToolbox decodes every codec in one element
    private const string VideoToolbox = "vtdec_hw";

    // All the decoders of this system, in order of preference. The ones on trial deliver in memory
    private static readonly Dictionary<VideoCodec, VideoDecoderElement[]> Elements =
        OperatingSystem.IsWindows() ? new()
        {
            [VideoCodec.H264] =
                [D3D11("d3d11h264dec"), Nvidia("nvh264dec"), new("openh264dec"), Trial("d3d12h264dec"), Trial("qsvh264dec")],
            [VideoCodec.AV1] = [new("dav1ddec"), D3D11("d3d11av1dec"), Nvidia("nvav1dec"), Trial("d3d12av1dec")],
            [VideoCodec.VP8] = [new("vp8dec")],
            [VideoCodec.VP9] = [D3D11("d3d11vp9dec"), new("vp9dec"), Trial("d3d12vp9dec")]
        }
        : OperatingSystem.IsMacOS() ? new()
        {
            [VideoCodec.H264] = [new(VideoToolbox), new("openh264dec")],
            // Only the chips from M3 on decode AV1; the others take dav1d
            [VideoCodec.AV1] = [new(VideoToolbox), new("dav1ddec")],
            [VideoCodec.VP8] = [new("vp8dec")],
            [VideoCodec.VP9] = [new("vp9dec")]
        }
        : new()
        {
            [VideoCodec.H264] = [Va("vah264dec"), Nvidia("nvh264dec"), new("openh264dec")],
            [VideoCodec.AV1] = [new("dav1ddec"), Va("vaav1dec"), Nvidia("nvav1dec")],
            [VideoCodec.VP8] = [new("vp8dec")],
            [VideoCodec.VP9] = [Va("vavp9dec"), new("vp9dec")]
        };

    private static VideoDecoderElement Va(string factory) => new(factory, VideoSurfaceKinds.DmaBuf);

    private static VideoDecoderElement D3D11(string factory) => new(factory, VideoSurfaceKinds.D3D11Shared);

    private static VideoDecoderElement Nvidia(string factory) => OperatingSystem.IsWindows()
        ? new(factory, VideoSurfaceKinds.D3D11Shared, "video/x-raw(memory:D3D11Memory)")
        : new(factory, VideoSurfaceKinds.CudaGl);

    private static VideoDecoderElement Trial(string factory) => new(factory, IsTrial: true);

    /// <returns>The factory name of the decoder, or null when the runtime has none for the codec.</returns>
    public static string? Select(VideoCodec codec) =>
        GetAvailable(codec).FirstOrDefault(decoder => !decoder.IsTrial)?.Factory;

    /// <summary>
    /// The decoder elements of <paramref name="codec"/> this system can use, in order of preference.
    /// </summary>
    public static IReadOnlyList<string> GetAvailableDecoders(VideoCodec codec) =>
        GetAvailable(codec).Select(decoder => decoder.Factory).ToList();

    /// <summary>The decoder the settings lead to; null when they turn it off or the system has none.</summary>
    internal static VideoDecoderElement? Select(VideoCodec codec, VideoSettings settings)
    {
        if (settings.IsDecoderOff(codec))
            return null;

        var decoders = GetAvailable(codec).ToList();
        var automatic = decoders.Find(decoder => !decoder.IsTrial);

        if (!settings.IsHardwareDecodingEnabled)
            return decoders.Find(decoder => decoder.IsSoftware) ?? automatic;

        var preferred = settings.GetDecoder(codec);

        return decoders.Find(decoder => decoder.Factory == preferred) ?? automatic;
    }

    /// <summary>
    /// Why a picture is not decoded here: by the settings, with no decoder of the codec, or as H.264 High
    /// goes to openh264, which makes Constrained Baseline only.
    /// </summary>
    internal static VideoWatchBlock GetWatchBlock(VideoCodec codec, Shared.Models.Media.H264Profile profile,
        VideoSettings settings)
    {
        var block = VideoWatch.BySettings(codec, profile, settings);

        if (block != VideoWatchBlock.None)
            return block;

        return Select(codec, settings)?.Factory switch
        {
            null => VideoWatchBlock.NoDecoder,
            "openh264dec" when profile == Shared.Models.Media.H264Profile.High => VideoWatchBlock.H264HighUnsupported,
            _ => VideoWatchBlock.None
        };
    }

    internal static bool IsKnownDecoder(string factory) =>
        Elements.Values.Any(decoders => decoders.Any(decoder => decoder.Factory == factory));

    // Without hardware acceleration only the software decoders are offered
    private static IEnumerable<VideoDecoderElement> GetAvailable(VideoCodec codec) =>
        Elements[codec].Where(decoder => (GStreamerSettings.AllowHardwareCodecs || decoder.IsSoftware) &&
                                         Decodes(decoder.Factory, codec));

    // VideoToolbox takes only the codecs the chip decodes in hardware
    private static bool Decodes(string factory, VideoCodec codec)
    {
        using var found = ElementFactory.Find(factory);

        if (found == null || factory != VideoToolbox)
            return found != null;

        using var caps = Caps.FromString(codec == VideoCodec.AV1 ? "video/x-av1" : "video/x-h264");

        return caps != null && found.CanSinkAnyCaps(caps);
    }
}
