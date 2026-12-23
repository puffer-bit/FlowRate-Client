using Gst;
using Client.Core.Media;

namespace Client.GStreamer.Video;

// The descriptions of the ways from the capture to the encoder, which Build tries in order
internal static partial class ScreenEncodingBranch
{
    // What FrameBuffer.Automatic comes to before the encoder: the queue empties by itself, so there is
    // nothing to follow
    private static readonly TimeSpan AutomaticEncoderBuffer = TimeSpan.FromMilliseconds(33);

    // Hardware encoders of Windows that take Direct3D 11 textures as they are
    private static readonly string[] D3D11Encoders =
        ["nvd3d11h264enc", "amfh264enc", "qsvh264enc", "mfh264enc", "nvd3d11av1enc", "amfav1enc", "qsvav1enc"];

    // The sink never drops:
    // a lost frame would break every one up to the next keyframe; it holds the encoder back instead
    private const string EncodedSink =
        "appsink name=" + EncodedSinkName + " max-buffers=8 drop=false enable-last-sample=false wait-on-eos=false sync=false async=false";

    /// <summary>One way from the capture to the encoder, see <see cref="GetRoutes"/>.</summary>
    /// <param name="Scaler">Where the picture is scaled and converted for the encoder, for the log.</param>
    private sealed record Route(string Scaler, string Description, VideoSurfaceKinds PreviewKind = VideoSurfaceKinds.None);

    // The ways that fit the capture and the encoder, the best first. Each is a tee with a leg for the
    // encoder and one for the preview. Both drop what is late: only the encoder has a short queue, see
    // ReadyQueue
    private static IEnumerable<Route> GetRoutes(VideoCodec codec, ScreenShareSettings settings, VideoEncoderChoice encoder,
        int bufferMs, bool isD3D11Source, bool isDmaBufSource)
    {
        var limit = $"height=[2,{settings.ScaleHeight}],pixel-aspect-ratio=1/1";
        var encode = $"{encoder.ToLaunchString(EncoderName)} ! " +
            $"{VideoCodecPipeline.For(codec, EncodesH264High(codec, settings, encoder)).Capture} ! {EncodedSink} ";
        var preview = $"split. ! valve name={PreviewValveName} ! queue max-size-buffers=1 leaky=downstream ! ";

        // The pictures of an encoder leg wait twice: as captured for the scaler, then ready for the encoder
        string EncoderLeg(string scale) =>
            $"split. ! queue name={EncoderQueueName} max-size-buffers=1 leaky=downstream ! " +
            $"{scale} ! {ReadyQueue(settings.Framerate, bufferMs)} ! {encode}";

        // The frames stay textures from the capture to the encoder. They are scaled and converted once, before
        // the tee: the preview scales them down again. d3d11screencapturesrc keeps to the rate of its caps
        // by the clock, so there is nothing to pace. The preview is scaled on the GPU to the height it is shown
        // at before it is downloaded: the download and the upload into the picture cost by the pixel, and a
        // capture of 2560x1440 at 60 fps shown whole took a seventh of the GPU here and as much again to draw
        if (isD3D11Source && D3D11Encoders.Contains(encoder.Factory) && Has("d3d11convert") && Has("d3d11download"))
            yield return new Route("GPU (Direct3D 11)",
                $"d3d11convert ! video/x-raw(memory:D3D11Memory),format=NV12,{limit} ! tee name={SplitName} " +
                $"split. ! {ReadyQueue(settings.Framerate, bufferMs, EncoderQueueName)} ! {encode}" +
                $"{preview}d3d11convert ! capsfilter name={PreviewSizeName} ! " +
                $"d3d11download ! {VideoFramePump.FrameCaps} ! {VideoFramePump.SinkDescription(PreviewSinkName)}");

        var canScaleOnVa = CanScaleOnVa(encoder);
        var vaScale = $"vapostproc ! video/x-raw(memory:VAMemory),{limit}";

        // The source has limited the rate. Nothing paces the frames again or retains another GPU surface
        // before the tee. A VA surface cannot be handed to the other ways, so there is none after this one
        if (isDmaBufSource)
        {
            if (!canScaleOnVa)
                yield break;

            var isDmaBufPreview = VideoSurfaceSupport.Supports(VideoSurfaceKinds.DmaBuf) &&
                VideoSourceFactory.Nv12DmaBufExportCaps() != null;
            var previewCaps = isDmaBufPreview
                ? $"video/x-raw(memory:DMABuf),format=DMA_DRM ! capsfilter name={PreviewCapsName}"
                : VideoFramePump.FrameCaps;

            yield return new Route("GPU (VA-API, DMA-BUF)",
                $"tee name={SplitName} {EncoderLeg(vaScale)}{preview}vapostproc ! {previewCaps} ! " +
                $"appsink name={PreviewSinkName} max-buffers=1 drop=true enable-last-sample=false wait-on-eos=false " +
                "sync=false async=false processing-deadline=0",
                isDmaBufPreview ? VideoSurfaceKinds.DmaBuf : VideoSurfaceKinds.None);
            yield break;
        }

        // videorate turns the uneven capture into a steady rate, which the rate control of the encoders relies on
        //
        // Each leg scales for itself, after the tee: a limit placed before it is negotiated against both,
        // and the smaller preview would then shrink what is sent as well
        string FromMemory(string scale) =>
            "queue max-size-buffers=2 leaky=downstream ! " +
            $"videorate drop-only=true max-rate={settings.Framerate} ! tee name={SplitName} {EncoderLeg(scale)}" +
            $"{preview}videoscale ! videoconvert ! {VideoFramePump.FrameCaps}," +
            $"height=[2,{PreviewMaxHeight}],pixel-aspect-ratio=1/1 ! {VideoFramePump.SinkDescription(PreviewSinkName)}";

        // The postprocessor may not take what the capture gives
        if (canScaleOnVa)
            yield return new Route("GPU (VA-API)", FromMemory(vaScale));

        yield return new Route("CPU", FromMemory($"videoscale ! video/x-raw,{limit} ! videoconvert"));
    }

    // Evens out an encoder that takes longer than a frame now and then: with a single place every
    // such moment lost a frame. The pictures wait converted, in surfaces of our own, so the capture
    // gets its buffers back at once. It is empty while the encoder keeps up and drops the oldest when
    // full. The number of frames bounds the surfaces where the timestamps do not tell the time
    private static string ReadyQueue(int framerate, int bufferMs, string? name = null)
    {
        var time = Client.Core.Settings.FrameBuffer.ToTime(bufferMs) ?? AutomaticEncoderBuffer;
        var frames = Math.Max(1, (int)Math.Ceiling(time.TotalSeconds * framerate));

        return $"queue {(name == null ? "" : $"name={name} ")}leaky=downstream max-size-bytes=0 " +
            $"max-size-buffers={frames} max-size-time={(long)time.TotalNanoseconds}";
    }

    private static bool Has(string factory) => ElementFactory.Find(factory) != null;

    // The postprocessor of VA-API both scales and converts
    private static bool CanScaleOnVa(VideoEncoderChoice encoder) =>
        encoder.Factory.StartsWith("va", StringComparison.Ordinal) && Has("vapostproc");
}
