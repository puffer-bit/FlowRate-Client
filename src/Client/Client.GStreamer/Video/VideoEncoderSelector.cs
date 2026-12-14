using System.Collections.Concurrent;
using System.Globalization;
using Gst;
using Client.Core.Media;
using Client.Core.Settings;
using Client.GStreamer.Interop;

namespace Client.GStreamer.Video;

/// <summary>
/// An encoder element and the properties that tune it for low-latency screen sharing.
/// </summary>
public sealed record VideoEncoderChoice(string Factory, IReadOnlyList<(string Name, string Value)> Properties, bool IsHardware,
    IReadOnlyList<CodecPropertyOverride>? Overrides = null)
{
    /// <summary>
    /// The element as a gst-launch fragment, e.g. "openh264enc bitrate=4000000 usage-type=screen".
    /// </summary>
    /// <param name="name">The name the element gets, or null for the one GStreamer gives it.</param>
    public string ToLaunchString(string? name = null) =>
        string.Join(' ', new[] { Factory, name == null ? null : $"name={name}" }
            .Concat(Properties.Select(p => $"{p.Name}={p.Value}")).OfType<string>());

    public Element? CreateElement(string? name)
    {
        var element = ElementFactory.Make(Factory, name);
        if (element == null)
            return null;

        // Converts the string like gst-launch does, so enum nicks work too
        foreach (var (propertyName, value) in Properties)
            Global.UtilSetObjectArg(element, propertyName, value);

        return element;
    }
}

/// <summary>
/// Picks the video encoder by what the GStreamer registry really offers instead of by the GPU vendor:
/// the hardware plugins (nvcodec, va, qsv, amfcodec, mediafoundation) register their elements only when
/// the device and driver support them. Hardware encoders come first, the software one is the last
/// resort. Every candidate is free of GPL code.
/// </summary>
public static class VideoEncoderSelector
{
    /// <param name="Tuning">
    /// Low-latency settings that only some versions of the element have. Each is used where the
    /// element takes it: a description with a property or a value the element does not know fails
    /// to parse, and with it the whole branch.
    /// </param>
    /// <param name="Limit">
    /// The properties that bound the size of a frame, by the bitrate, used where the element has them
    /// (see <see cref="RateBufferMs"/> and <see cref="KeyFrameWindowMs"/>).
    /// </param>
    private sealed record Candidate(string Factory, bool IsHardware, Func<int, (string, string)[]> Properties,
        (string Name, string Value)[]? Tuning = null, Func<int, (string Name, string Value)[]>? Limit = null);

    /// <summary>
    /// How long a keyframe may take of the bitrate, in ms, where the encoder bounds the keyframe alone
    /// (Quick Sync). Left to the encoders, a keyframe of a screen of text is ten to fifty times the
    /// average frame, half a second of the uplink sent in one burst, which loses packets and brings the
    /// PLI of one more keyframe. Bounded, the keyframe comes out blurred and the next few frames sharpen it.
    /// </summary>
    private const int KeyFrameWindowMs = 100;

    /// <summary>
    /// The buffer of the rate control, in ms of the bitrate, where the encoder has one for every frame
    /// (cpb-size of VA; NVENC keeps its own, see Nvidia). A buffer of a second let the frames of a motion
    /// borrow from the still frames around them, but sent frames that big in bursts the path to a viewer
    /// over the internet lost in runs (2-12% of the packets at 35 Mbit/s), each run a freeze. With 100 ms
    /// a frame stays near the average and the same path lost nothing.
    /// </summary>
    private const int RateBufferMs = 100;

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
    /// Whether <see cref="Select"/> takes a hardware encoder for <paramref name="codec"/> by itself, i.e. whether
    /// the device and its driver registered one that comes before the software encoding.
    /// </summary>
    public static bool HasHardwareEncoder(VideoCodec codec) =>
        GetCandidates(codec).FirstOrDefault(c => ElementFactory.Find(c.Factory) != null) is { IsHardware: true };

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

    private static IEnumerable<Candidate> GetAllCandidates(VideoCodec codec) => codec switch
    {
        VideoCodec.H264 => OperatingSystem.IsWindows()
            ? [Nvidia("nvd3d11h264enc"), NvidiaLegacy("nvh264enc"), Qsv("qsvh264enc"), Amf("amfh264enc"),
               MediaFoundation("mfh264enc"), OpenH264, Direct3D12("d3d12h264enc")]
            : OperatingSystem.IsMacOS()
            ? [VideoToolbox("vtenc_h264_hw"), OpenH264]
            : [Nvidia("nvcudah264enc"), NvidiaLegacy("nvh264enc"), Va("vah264enc"), Va("vah264lpenc"), OpenH264],
        VideoCodec.AV1 => OperatingSystem.IsWindows()
            ? [Nvidia("nvd3d11av1enc"), Qsv("qsvav1enc"), Amf("amfav1enc")]
            : [Nvidia("nvcudaav1enc"), Nvidia("nvav1enc"), Va("vaav1enc"), Va("vaav1lpenc")],
        VideoCodec.VP8 => [Vpx("vp8enc")],
        VideoCodec.VP9 => OperatingSystem.IsWindows()
            ? [Qsv("qsvvp9enc"), Vpx("vp9enc")]
            : [Va("vavp9enc"), Va("vavp9lpenc"), Vpx("vp9enc")],
        _ => throw new ArgumentOutOfRangeException(nameof(codec), codec, null)
    };

    // Hardware encoders take the bitrate in kbit/s. Left to their defaults, the NVENC and AMF ones
    // are tuned for quality: a variable rate that sends a keyframe as a burst of several times the
    // average frame, and frames held back for reordering.
    //
    // Keyframes are made only when asked for (see GstScreenCapture): every encoder that has a GOP of
    // its own gets the longest there is, since its default (30 to 90 frames) made several keyframes a
    // second at a high rate, each one a burst.
    //
    // NVENC keeps its own VBV buffer, about one frame in CBR: GStreamer 1.28 takes a change of
    // vbv-buffer-size as a new rate control and starts the encoder over, and a buffer sized by a
    // bitrate that later falls lets out bursts larger than the link takes
    private static Candidate Nvidia(string factory) =>
        new(factory, true, kbps => [("bitrate", Format(kbps))],
            [("rate-control", "cbr"), ("rc-mode", "cbr"), ("tune", "ultra-low-latency"),
             ("zero-reorder-delay", "true"), ("zerolatency", "true"), ("gop-size", "-1")]);

    private static Candidate NvidiaLegacy(string factory) =>
        new(factory, true, kbps => [("bitrate", Format(kbps)), ("preset", "low-latency-hq"), ("zerolatency", "true")],
            [("rc-mode", "cbr"), ("gop-size", "-1")]);

    // In its low-latency usages AMF makes a keyframe only when asked for one: its GOP size gives
    // keyframes in the transcoding usage only. A GOP of 0, an IDR at the start alone, keeps it so
    // where the element does not take the usage. The AV1 encoder has no ultra low latency usage, and
    // left without one it runs in the transcoding usage
    private static Candidate Amf(string factory) =>
        new(factory, true, kbps => [("bitrate", Format(kbps))],
            [("usage", factory == "amfav1enc" ? "low-latency" : "ultra-low-latency"), ("rate-control", "cbr"),
             ("gop-size", "0")]);

    // 1024 frames is the longest GOP VA-API takes; vah264enc (for I/P frames) and vaav1enc of our runtime take
    // 32767 (Build/linux/patches), a keyframe every 4 minutes at 144 fps instead of 7 seconds. The H.264 one runs
    // a slower preset than its fastest: one slice and two references give fewer blocks on motion, and
    // encoding a frame took no longer
    private static Candidate Va(string factory) =>
        new(factory, true, kbps => [("bitrate", Format(kbps)), ("rate-control", "cbr")],
            factory.Contains("h264", StringComparison.Ordinal)
                ? [("key-int-max", "32767"), ("target-usage", "4"), ("ref-frames", "2"),
                   ("num-slices", "1"), ("b-frames", "0")]
                : factory.Contains("av1", StringComparison.Ordinal)
                    ? [("key-int-max", "32767"), ("hierarchical-level", "1"), ("gf-group-size", "1")]
                    : [("key-int-max", "1024")],
            kbps => [("cpb-size", Format(BufferKbits(kbps)))]);

    // Quick Sync bounds a keyframe in kbytes
    private static Candidate Qsv(string factory) =>
        new(factory, true, kbps => [("bitrate", Format(kbps)), ("rate-control", "cbr")],
            [("low-latency", "true"), ("gop-size", "65535")],
            kbps => [("max-frame-size-i", Format(Math.Max(1, WindowKbits(kbps) / 8)))]);

    // On trial, so it comes after the software encoder and is only picked by hand. A GOP of 0 has no
    // keyframes of its own
    private static Candidate Direct3D12(string factory) =>
        new(factory, true, kbps => [("bitrate", Format(kbps)), ("rate-control", "cbr")], [("gop-size", "0")]);

    // Left to the driver, the GOP of Media Foundation is a keyframe every second or two
    private static Candidate MediaFoundation(string factory) =>
        new(factory, true, kbps => [("bitrate", Format(kbps)), ("low-latency", "true")],
            [("rc-mode", "cbr"), ("gop-size", "65535")]);

    // VideoToolbox takes kbit/s. The _hw variant fails where the chip has no encoder rather than falling
    // back to the software one of the system. Its own keyframes come every couple of seconds
    private static Candidate VideoToolbox(string factory) =>
        new(factory, true, kbps => [("bitrate", Format(kbps))],
            [("realtime", "true"), ("allow-frame-reordering", "false"), ("rate-control", "cbr"),
             ("max-keyframe-interval", "2147483647")]);

    // openh264 takes bit/s and has a mode tuned for screen content. Its scene change detection makes
    // a keyframe of a switch of windows, as big as the frame it replaces, but one more burst.
    //
    // It encodes a slice in one thread, and a frame is one slice by default: a game in 1080p60 then took
    // longer than the frame interval on a Ryzen 7 5700X in the slowest 5% of frames (20-23 ms), with four
    // slices 10 ms for about the same CPU time. The slices cost 0.4-0.8 dB at a low bitrate
    private static readonly Candidate OpenH264 = new("openh264enc", false, kbps =>
        [("bitrate", Format(kbps * 1000)), ("usage-type", "screen"), ("rate-control", "bitrate"), ("complexity", "low")],
        [("gop-size", "2147483647"), ("scene-change-detection", "false"), ("slice-mode", "n-slices"),
         ("num-slices", Format(OpenH264Threads)), ("multi-thread", Format(OpenH264Threads))]);

    // A weaker CPU is left with room for the game
    private static int OpenH264Threads => Environment.ProcessorCount >= 8 ? 4 : 2;

    // AV1 has no software encoder. svtav1enc of the bundled runtime (GStreamer 1.28.7, SVT-AV1 3.1.2)
    // encodes one frame in the low-delay structure, which CBR needs, and then blocks for good in
    // svt_av1_enc_get_packet: it does not answer keyframe requests, and stopping it hangs. The
    // random-access structure runs, but holds frames back for a whole mini-GOP

    // libvpx takes bit/s; deadline=1 is its real-time mode. Its own keyframes, one each 128 frames,
    // would be a burst about every second at a high frame rate
    private static Candidate Vpx(string factory) => new(factory, false, kbps =>
        [("target-bitrate", Format(kbps * 1000)), ("deadline", "1"), ("cpu-used", "8"), ("end-usage", "cbr")],
        [("keyframe-mode", "disabled")]);

    private static string Format(int value) => value.ToString(CultureInfo.InvariantCulture);

    // What the bitrate carries in KeyFrameWindowMs, in kbit
    private static int WindowKbits(int kbps) => Math.Max(1, (int)((long)kbps * KeyFrameWindowMs / 1000));

    // What the bitrate carries in RateBufferMs, in kbit
    private static int BufferKbits(int kbps) => Math.Max(1, (int)((long)kbps * RateBufferMs / 1000));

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
