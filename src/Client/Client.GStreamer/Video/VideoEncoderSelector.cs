using System.Collections.Concurrent;
using Gst;
using Client.Core.Media;
using Client.Core.Settings;
using Client.GStreamer.Interop;

namespace Client.GStreamer.Video;

/// <summary>
/// Picks the video encoder by what the GStreamer registry really offers instead of by the GPU vendor:
/// the hardware plugins (nvcodec, va, qsv, amfcodec, mediafoundation) register their elements only when
/// the device and driver support them. Hardware encoders come first, the software one is the last
/// resort. Every candidate is free of GPL code.
/// </summary>
public static partial class VideoEncoderSelector
{
    // The properties of Limit, which change with the bitrate
    private static readonly HashSet<string> LimitProperties = ["cpb-size", "max-frame-size-i"];

    // Whether the element of a factory takes a property with a value, once found out
    private static readonly ConcurrentDictionary<(string Factory, string Name, string Value), bool> Accepted = new();
    private static readonly ConcurrentDictionary<string, bool> MesaEncoders = new();

    /// <summary>
    /// Pixels a second above which the VA H.264 encoder runs its fast preset with one reference: a
    /// fifth over 1080p60. At 1080p144 the default preset of radeonsi took 11.3 ms a frame against a
    /// budget of 6.9 ms, the balanced one 6.3 ms, for 0.1–0.5 dB of PSNR at the same bitrate.
    /// </summary>
    internal const long HeavyPixelsPerSecond = 1920L * 1080 * 60 * 6 / 5;

    /// <param name="preferred">The factory to use when this system has it, before the usual order.</param>
    /// <param name="pixelsPerSecond">What the encoder is to take, for its preset; 0 when not known.</param>
    /// <param name="isH264High">H.264 is made in High, see <see cref="VaH264Load"/>.</param>
    public static VideoEncoderChoice? Select(VideoCodec codec, int bitrateKbps, string? preferred = null,
        IReadOnlyList<CodecPropertyOverride>? encoderOverrides = null, long pixelsPerSecond = 0, bool isH264High = false)
    {
        var candidates = GetCandidates(codec).ToList();
        var first = candidates.FindIndex(candidate => candidate.Factory == preferred);

        if (first > 0)
        {
            candidates.Insert(0, candidates[first]);
            candidates.RemoveAt(first + 1);
        }

        foreach (var candidate in candidates)
        {
            if (ElementFactory.Find(candidate.Factory) == null)
                continue;

            var tuning = (candidate.Tuning ?? []).Where(property => Accepts(candidate.Factory, property.Name, property.Value));

            // Tried with the value that leaves the encoder its default, which every bitrate gives the same answer for
            var limit = (candidate.Limit?.Invoke(bitrateKbps) ?? []).Where(property => Accepts(candidate.Factory, property.Name, "0"));

            // Mesa interprets quality levels as packed preset flags, not the usual VA speed scale.
            // Its recommended value 1 enables the balanced preset and adaptive quantization.
            // The default 4 selects a slower custom preset; 7 is not its fastest preset either.
            (string, string)[] driverTuning = IsMesaAv1(candidate.Factory) && Accepts(candidate.Factory, "target-usage", "1")
                ? [("target-usage", "1")]
                : [];

            List<(string Name, string Value)> properties = [..candidate.Properties(bitrateKbps), ..tuning, ..driverTuning, ..limit];

            if (candidate.Factory is "vah264enc" or "vah264lpenc")
                VaH264Load(properties, candidate.Factory, pixelsPerSecond, isH264High);
            var saved = encoderOverrides ?? VideoSettings.Current.CodecOverrides;
            var overrides = CodecParameters.GetOverrides(candidate.Factory, saved);
            foreach (var item in overrides)
            {
                properties.RemoveAll(p => p.Name == item.Name);
                properties.Add((item.Name, item.Value));
            }
            return new VideoEncoderChoice(candidate.Factory, properties, candidate.IsHardware, overrides);
        }

        return null;
    }

    private static bool IsMesaAv1(string factory) =>
        factory.Contains("av1", StringComparison.Ordinal) && IsMesa(factory);

    // One reference wherever the picture is heavy or High: a decoder of High holds back as many frames
    // as it may need to reorder (VideoToolbox, see H264SpsBuffering), and a second reference costs time.
    // A heavy picture gets the fastest preset VA lets choose. radeonsi reads target-usage as packed bits
    // (va_private.h vlVaQualityBits): bits 1-2 the preset (0 speed, 1 balance, 2 quality, 3 high
    // quality), bit 3 pre-encoding, bit 4 VBAQ; 4 is the quality preset, 3 the balanced one, and speed
    // takes 0 or 8, which GStreamer does not let through. Intel reads 1 as the best quality, 7 as the fastest
    private static void VaH264Load(List<(string Name, string Value)> properties, string factory, long pixelsPerSecond,
        bool isH264High)
    {
        var isHeavy = pixelsPerSecond > HeavyPixelsPerSecond;

        if (isHeavy || isH264High)
            Replace(properties, factory, "ref-frames", "1");

        if (isHeavy)
            Replace(properties, factory, "target-usage", IsMesa(factory) ? "3" : "7");
    }

    private static void Replace(List<(string Name, string Value)> properties, string factory, string name, string value)
    {
        if (!Accepts(factory, name, value))
            return;

        properties.RemoveAll(property => property.Name == name);
        properties.Add((name, value));
    }

    private static bool IsMesa(string factory) => OperatingSystem.IsLinux() &&
        factory.StartsWith("va", StringComparison.Ordinal) &&
        MesaEncoders.GetOrAdd(factory, name =>
        {
            using var encoder = ElementFactory.Make(name, null);
            return encoder != null && GstVaContext.UsesMesaGallium(encoder);
        });

    /// <summary>
    /// The encoder elements of <paramref name="codec"/> this system can use, in order of preference.
    /// </summary>
    public static IReadOnlyList<string> GetAvailableEncoders(VideoCodec codec) =>
        GetCandidates(codec).Where(c => ElementFactory.Find(c.Factory) != null).Select(c => c.Factory).ToList();

    /// <summary>
    /// Whether a hardware encoder for <paramref name="codec"/> is available, i.e. whether the device and its
    /// driver registered one. Without it <see cref="Select"/> falls back to software encoding.
    /// </summary>
    public static bool HasHardwareEncoder(VideoCodec codec) =>
        GetCandidates(codec).Any(c => c.IsHardware && ElementFactory.Find(c.Factory) != null);

    // Saved parameters of a hardware encoder stay known while acceleration is off
    internal static bool IsKnownEncoder(string factory) =>
        Enum.GetValues<VideoCodec>().SelectMany(GetAllCandidates).Any(candidate => candidate.Factory == factory);

    /// <summary>
    /// Whether the value of the property follows the bitrate the encoder was made for.
    /// </summary>
    public static bool DependsOnBitrate(string name) =>
        name.Contains("bitrate", StringComparison.Ordinal) || LimitProperties.Contains(name);

    // Without hardware acceleration only the software encoders are offered
    private static IEnumerable<Candidate> GetCandidates(VideoCodec codec) =>
        GetAllCandidates(codec).Where(candidate => GStreamerSettings.AllowHardwareCodecs || !candidate.IsHardware);

    /// <summary>
    /// Whether the element of <paramref name="factory"/> takes <paramref name="value"/> for
    /// <paramref name="name"/>, tried on an element of its own the way the branch will set it.
    /// </summary>
    internal static bool Accepts(string factory, string name, string value) =>
        Accepted.GetOrAdd((factory, name, value), key =>
        {
            try
            {
                using var element = Global.ParseLaunch($"{key.Factory} {key.Name}={key.Value}");

                return element != null;
            }
            catch (Exception)
            {
                return false;
            }
        });
}
