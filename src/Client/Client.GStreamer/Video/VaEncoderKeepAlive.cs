using Gst;

namespace Client.GStreamer.Video;

/// <summary>
/// Keeps the video engine of an AMD GPU awake while a screen is encoded with VA-API, by encoding
/// a tiny blank picture beside it, many times a second, and throwing the result away.
/// </summary>
/// <remarks>
/// <para>
/// A frame of 1440p takes the engine about 2.7 ms, and at 144 fps the next one comes 6.9 ms later.
/// In that gap the engine powers down, and a frame that finds it asleep takes 15–17 ms: every one
/// of those cost the frame after it in the single-frame queue before the encoder, about 10–15% of
/// the frames under a game on an RX 7700 XT. Neither the VIDEO power profile of amdgpu nor more
/// frames in flight changed that (forcing high clocks does, but takes root); work on the engine
/// between the frames did, which brought the same capture from about 125 to 143 fps.
/// </para>
/// <para>
/// The picture is 256×144, made by fakesrc and rawvideoparse (the runtime has no videotestsrc), and
/// fakesink paces it on the clock. It costs about an eighth of a CPU core.
/// </para>
/// </remarks>
internal sealed class VaEncoderKeepAlive : IDisposable
{
    private const int Width = 256;
    private const int Height = 144;
    private const int Framerate = 500;
    private const string AmdVendor = "0x1002";

    private readonly Pipeline _pipeline;

    private VaEncoderKeepAlive(Pipeline pipeline) => _pipeline = pipeline;

    /// <summary>Starts keeping the engine of the encoder awake where it needs it.</summary>
    /// <param name="factory">The VA-API encoder of the screen, used for the tiny picture as well.</param>
    /// <returns>Null when the GPU needs none or the pipeline cannot start.</returns>
    public static VaEncoderKeepAlive? Start(string factory)
    {
        if (!OperatingSystem.IsLinux() || !factory.StartsWith("va", StringComparison.Ordinal) || !IsAmdGpu())
            return null;

        Pipeline? pipeline = null;

        try
        {
            pipeline = Global.ParseLaunch(
                $"fakesrc sizetype=fixed sizemax={Width * Height * 3 / 2} filltype=zero ! " +
                $"rawvideoparse width={Width} height={Height} format=nv12 framerate={Framerate}/1 ! " +
                $"{factory} ! fakesink sync=true async=false") as Pipeline;

            if (pipeline == null || pipeline.SetState(State.Playing) == StateChangeReturn.Failure)
            {
                pipeline?.SetState(State.Null);
                pipeline?.Dispose();
                return null;
            }

            return new VaEncoderKeepAlive(pipeline);
        }
        catch (Gst.GLib.GException)
        {
            pipeline?.Dispose();
            return null;
        }
    }

    // VA-API opens the first render node, as the encoders do
    private static bool IsAmdGpu()
    {
        try
        {
            var node = Directory.GetDirectories("/sys/class/drm", "renderD*").Order(StringComparer.Ordinal).FirstOrDefault();

            return node != null &&
                   File.ReadAllText(Path.Combine(node, "device", "vendor")).Trim()
                       .Equals(AmdVendor, StringComparison.OrdinalIgnoreCase);
        }
        catch (IOException)
        {
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
    }

    public void Dispose()
    {
        _pipeline.SetState(State.Null);
        _pipeline.Dispose();
    }
}
