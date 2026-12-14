using Client.Application.Ports;
using Client.Core.Media;
using Client.Core.Settings;
using Client.GStreamer.Video;
using Gst;

internal static class CodecSettingsSmokeChecks
{
    public static void Run()
    {
        Console.WriteLine("Checking encoder and decoder parameters...");
        IMediaCapabilities capabilities = new GstMediaCapabilities();
        foreach (var codec in Enum.GetValues<VideoCodec>())
        {
            foreach (var factory in capabilities.GetScreenShareEncoders(codec)
                         .Concat(capabilities.GetScreenShareDecoders(codec)))
            {
                var parameters = capabilities.GetCodecParameters(factory);
                Require(parameters.Count > 0, $"{factory} exposes editable parameters");
                Require(parameters.All(parameter => parameter.Name is not ("name" or "parent")),
                    $"{factory} excludes object identity parameters");
            }
        }
        foreach (var (codec, factory, bitrateProperty, value) in new[]
        {
            (VideoCodec.H264, "openh264enc", "bitrate", "1500000"),
            (VideoCodec.VP8, "vp8enc", "target-bitrate", "1500000"),
            (VideoCodec.VP9, "vp9enc", "target-bitrate", "1500000")
        })
        {
            CodecPropertyOverride[] saved = [new(factory, bitrateProperty, value), new(factory, "unknown-property", "1")];
            var choice = VideoEncoderSelector.Select(codec, 1000, factory, saved)!;
            Require(choice.Factory == factory && choice.Properties.Contains((bitrateProperty, value)),
                $"{factory} applies its bitrate override");
            Require(choice.Overrides!.Count == 1, $"{factory} ignores unsupported overrides");
            using var element = choice.CreateElement(null)!;
            using var actual = element.GetProperty(bitrateProperty);
            Require(Global.ValueSerialize(actual) == value, $"{factory} receives the override in GStreamer");
            var updated = VideoEncoderSelector.Select(codec, 2000, factory, choice.Overrides)!;
            Require(updated.Properties.Contains((bitrateProperty, value)), $"{factory} retains the bitrate override");
        }
        foreach (var factory in new[] { "openh264dec", "dav1ddec", "vp8dec", "vp9dec" })
        {
            using var element = ElementFactory.Make(factory, null)!;
            var parameter = capabilities.GetCodecParameters(factory).First(p => p.Name == "max-errors");
            Require(parameter.IsValid("7"), $"{factory} validates decoder parameters");
            CodecParameters.Apply(element, factory, [new(factory, "max-errors", "7")]);
            using var actual = element.GetProperty("max-errors");
            Require(actual.GetInt() == 7, $"{factory} receives decoder parameters");

            if (factory != "dav1ddec")
                continue;

            using var filters = element.GetProperty("inloop-filters");
            // Deblocking, CDEF and restoration, serialized by their descriptions
            Require(Global.ValueSerialize(filters)?.Split('+').Length == 3,
                $"{factory} decodes with the filters of AV1 ({Global.ValueSerialize(filters)})");
        }

        CheckFiltersInside();
    }

    // playbin makes the decoder of a video of a chat itself
    private static void CheckFiltersInside()
    {
        var encoder = VideoEncoderSelector.Select(VideoCodec.AV1, 1000);
        if (encoder == null)
        {
            Console.WriteLine("SKIP: no AV1 encoder for the filters inside of playbin");
            return;
        }

        var ranks = new List<(ElementFactory Factory, uint Rank)>();
        foreach (var hardware in VideoDecoderSelector.GetAvailableDecoders(VideoCodec.AV1).Where(name => name != "dav1ddec"))
        {
            var factory = ElementFactory.Find(hardware)!;
            ranks.Add((factory, factory.GetRank()));
            factory.SetRank(0);
        }

        var path = Path.Combine(Path.GetTempPath(), "flowrate-av1-filters-smoke.mp4");
        VideoTranscodeSmokeChecks.Generate(path, 640, 480, 30, 1, $"{encoder.ToLaunchString("encoder")} ! av1parse",
            "mp4mux name=mux", null, rotate: false, tagged: false);

        using var pipeline = (Pipeline)Global.ParseLaunch("playbin");
        using var sink = ElementFactory.Make("fakesink", null);
        pipeline.SetProperty("video-sink", sink);
        pipeline.SetProperty("uri", new System.Uri(path).AbsoluteUri);
        string? filters = null;
        CodecParameters.ApplyRequiredInside(pipeline);
        pipeline.ConnectSignal("deep-element-added", (_, args) =>
        {
            if (args is [_, Element child] && child.GetFactory()?.GetName() == "dav1ddec")
            {
                using var value = child.GetProperty("inloop-filters");
                filters = Global.ValueSerialize(value);
            }
            return null;
        });

        try
        {
            pipeline.SetState(State.Playing);
            using var bus = pipeline.GetBus();
            using var message = bus.TimedPopFiltered(ClockTime.FromNanoseconds(15_000_000_000), MessageType.Eos | MessageType.Error);
            Require(message?.Type == MessageType.Eos, "AV1 plays through playbin to its end");
            Require(filters?.Split('+').Length == 3, $"dav1ddec inside of playbin has the filters of AV1 ({filters})");
        }
        finally
        {
            pipeline.SetState(State.Null);
            foreach (var (factory, rank) in ranks)
            {
                factory.SetRank(rank);
                factory.Dispose();
            }
            File.Delete(path);
        }
    }

    // The SPS of vah264enc (Mesa, 1080p, High, one reference) says max_dec_frame_buffering=2
    private const string VaHighSps = "27640034ac2cc80780227e5ffc0004000440000003004000004827c2211b8000";

    public static void RunH264Load()
    {
        Console.WriteLine("Checking the H.264 preset by load and the SPS of High...");
        var sps = Convert.FromHexString(VaHighSps);
        var rewritten = H264SpsBuffering.RewriteSps(sps);
        Require(rewritten != null, "the SPS of VA High is rewritten");
        Console.WriteLine($"SPS {Convert.ToHexString(rewritten!).ToLowerInvariant()}");
        Require(H264SpsBuffering.RewriteSps(rewritten!) == null, "a rewritten SPS stays as it is");

        byte[] accessUnit = [0, 0, 0, 1, ..sps, 0, 0, 0, 1, 0x28, 0xee, 0x3c, 0xb0, 0, 0, 1, 0x25, 0x88, 0x80];
        var unit = H264SpsBuffering.Rewrite(accessUnit);
        Require(unit != null && unit.Length == accessUnit.Length - sps.Length + rewritten!.Length,
            "the access unit keeps its other NAL units");

        if (!VideoEncoderSelector.GetAvailableEncoders(VideoCodec.H264).Contains("vah264enc"))
            return;

        var light = VideoEncoderSelector.Select(VideoCodec.H264, 8000, "vah264enc", [], 1920L * 1080 * 60)!;
        var heavy = VideoEncoderSelector.Select(VideoCodec.H264, 25000, "vah264enc", [], 1920L * 1080 * 144)!;
        var high = VideoEncoderSelector.Select(VideoCodec.H264, 8000, "vah264enc", [], 1920L * 1080 * 60, true)!;
        Console.WriteLine($"light: {light.ToLaunchString()}");
        Console.WriteLine($"heavy: {heavy.ToLaunchString()}");
        Console.WriteLine($"high:  {high.ToLaunchString()}");
        Require(light.Properties.Contains(("ref-frames", "2")) && light.Properties.Contains(("target-usage", "4")),
            "1080p60 keeps two references and preset 4");
        Require(heavy.Properties.Contains(("ref-frames", "1")) && !heavy.Properties.Contains(("target-usage", "4")),
            "1080p144 takes one reference and the fast preset");
        Require(high.Properties.Contains(("ref-frames", "1")), "High takes one reference");
    }

    private static void Require(bool condition, string message)
    {
        if (!condition)
            throw new InvalidOperationException(message);
    }
}
