using System.Globalization;
using Client.Core.Media;

namespace Client.GStreamer.Video;

// The encoders of each system, in order of preference, and the properties each is made with
public static partial class VideoEncoderSelector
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

    private static IEnumerable<Candidate> GetAllCandidates(VideoCodec codec) => codec switch
    {
        VideoCodec.H264 => OperatingSystem.IsWindows()
            ? [Nvidia("nvd3d11h264enc"), NvidiaLegacy("nvh264enc"), Qsv("qsvh264enc"), Amf("amfh264enc"),
               MediaFoundation("mfh264enc"), OpenH264]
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
}
