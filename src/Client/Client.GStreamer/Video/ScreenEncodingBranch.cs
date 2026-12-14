using System.Globalization;
using Gst;
using Client.Core.Media;

namespace Client.GStreamer.Video;

/// <summary>
/// What a shown screen goes through after its capture: the picture is paced and scaled, and encoded
/// into a sink of encoded frames. A second leg feeds a sink with raw frames, so the sender sees what
/// is being sent.
/// </summary>
internal static class ScreenEncodingBranch
{
    // The sharer sees the capture at its own size
    private const int PreviewMaxHeight = 16384;

    // A preview shown smaller than this is still made this high, so a tile stays readable
    private const int PreviewMinHeight = 180;

    public const string PreviewSinkName = "preview";

    // Closed while nobody looks at the preview to avoid conversion and presentation work
    public const string PreviewValveName = "preview_valve";

    // Only the sharer sees the preview, and each picture of it costs the GPU the game and the encoder need
    public const int PreviewMaxFramerate = 30;

    // Where the Direct3D 11 preview is limited to the height it is shown at, see SetPreviewHeight
    private const string PreviewSizeName = "preview_size";

    // Where the formats the presenter imports are set
    private const string PreviewCapsName = "preview_caps";

    public const string EncodedSinkName = "encoded";
    public const string EncoderName = "encoder";

    // The first queue of the encoder leg, where frames are dropped to lower the rate of an
    // encoder that cannot go down to its bitrate, see EncoderFramerateGovernor
    public const string EncoderQueueName = "encoder_queue";

    // Where the capture comes in after the pacing, for the rate it delivers
    public const string SplitName = "split";

    // What FrameBuffer.Automatic comes to before the encoder: the queue empties by itself, so there is
    // nothing to follow
    private static readonly TimeSpan AutomaticEncoderBuffer = TimeSpan.FromMilliseconds(33);

    // Hardware encoders of Windows that take Direct3D 11 textures as they are
    private static readonly string[] D3D11Encoders =
        ["nvd3d11h264enc", "amfh264enc", "qsvh264enc", "mfh264enc", "nvd3d11av1enc", "amfav1enc", "qsvav1enc"];

    // Takes NV12 in memory: its own textures are of Direct3D 12
    private const string D3D12Encoder = "d3d12h264enc";

    // The sink never drops:
    // a lost frame would break every one up to the next keyframe; it holds the encoder back instead
    private const string EncodedSink =
        "appsink name=" + EncodedSinkName + " max-buffers=8 drop=false enable-last-sample=false wait-on-eos=false sync=false async=false";

    /// <param name="Bin">A bin with a single sink pad, which ends in its two sinks.</param>
    /// <param name="Preview">Sink of the preview leg, for a <see cref="VideoFramePump"/>.</param>
    /// <param name="Encoded">Sink of the encoded frames.</param>
    /// <param name="Scaler">Where the picture is scaled and converted for the encoder, for the log.</param>
    /// <param name="IsH264High">The pictures are H.264 High rather than Constrained Baseline.</param>
    public sealed record Result(Bin Bin, Element Preview, Element Encoded, VideoEncoderChoice Encoder, string Scaler,
        VideoSurfaceKinds PreviewKind = VideoSurfaceKinds.None, bool IsH264High = false);

    /// <summary>
    /// Whether the encoder makes H.264 High for these settings: where they allow it and the encoder is a
    /// hardware one; openh264 makes Constrained Baseline only.
    /// </summary>
    public static bool EncodesH264High(VideoCodec codec, ScreenShareSettings settings, VideoEncoderChoice encoder) =>
        codec == VideoCodec.H264 && settings.IsH264HighAllowed && encoder.IsHardware;

    // A 16:9 picture of the height it is expected to have
    private static long PixelsPerSecond(ScreenShareSettings settings) =>
        (long)settings.ExpectedHeight * settings.ExpectedHeight * 16 / 9 * settings.Framerate;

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

        // The same, with the scaled picture copied through memory for the encoder
        if (isD3D11Source && encoder.Factory == D3D12Encoder && Has("d3d11convert") && Has("d3d11download"))
            yield return new Route("GPU (Direct3D 11, copied)",
                $"d3d11convert ! video/x-raw(memory:D3D11Memory),format=NV12,{limit} ! tee name={SplitName} " +
                $"split. ! queue name={EncoderQueueName} max-size-buffers=1 leaky=downstream ! " +
                $"d3d11download ! video/x-raw,format=NV12 ! {ReadyQueue(settings.Framerate, bufferMs)} ! {encode}" +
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

    // An element that does not take what comes before it raises, so the next description can be tried:
    // an encoder of the list above may still refuse textures, as Media Foundation does without a GPU
    private static Bin? Parse(string description, Action<Exception>? onError)
    {
        try
        {
            return Global.ParseBinFromDescription(description, true);
        }
        catch (Gst.GLib.GException exception)
        {
            onError?.Invoke(exception);
            return null;
        }
    }

    // A preference only applies when it belongs to the negotiated codec's candidates.
    private static VideoEncoderChoice? SelectEncoder(VideoCodec codec, int bitrateKbps, string? preferred = null,
        IReadOnlyList<Client.Core.Settings.CodecPropertyOverride>? encoderOverrides = null) =>
        VideoEncoderSelector.Select(codec, bitrateKbps,
            preferred ?? Client.Core.Settings.VideoSettings.Current.GetEncoder(codec), encoderOverrides);

    /// <summary>
    /// Whether the branch would take DMA-BUF frames: only the VA-API encoder with its postprocessor does.
    /// </summary>
    public static bool CanTakeDmaBuf(VideoCodec codec) =>
        SelectEncoder(codec, 1000) is { } encoder && CanScaleOnVa(encoder);

    /// <summary>
    /// Changes the bitrate of the encoder of a running branch, and the bound of its frames with it.
    /// The properties are the ones the encoder gets for that bitrate when it is created; an encoder
    /// that does not take them while it runs keeps its bitrate.
    /// </summary>
    public static void SetBitrate(Bin branch, VideoCodec codec, VideoEncoderChoice encoder, int kbps)
    {
        using var element = branch.GetByName(EncoderName);

        if (element == null || SelectEncoder(codec, kbps, encoder.Factory, encoder.Overrides ?? []) is not { } choice || choice.Factory != encoder.Factory)
            return;

        foreach (var (name, value) in choice.Properties.Where(property => VideoEncoderSelector.DependsOnBitrate(property.Name)))
            Global.UtilSetObjectArg(element, name, value);
    }

    /// <summary>
    /// Limits the preview of a running branch to the height it is shown at, in pixels; 0 leaves it the
    /// size of the capture. Only the Direct3D 11 branch scales its preview, the others keep theirs.
    /// </summary>
    public static void SetPreviewHeight(Bin branch, int height)
    {
        using var filter = branch.GetByName(PreviewSizeName);

        if (filter == null)
            return;

        var limit = height > 0 ? Math.Clamp(height, PreviewMinHeight, PreviewMaxHeight) : PreviewMaxHeight;

        Global.UtilSetObjectArg(filter, "caps", string.Format(CultureInfo.InvariantCulture,
            "video/x-raw(memory:D3D11Memory),format=BGRA,height=[2,{0}],pixel-aspect-ratio=1/1", limit));
    }

    /// <summary>
    /// Builds the branch the capture is linked to.
    /// </summary>
    /// <param name="settings">
    /// The height the picture is limited to, the rate it is paced at and the bitrate it is encoded with.
    /// </param>
    /// <param name="isD3D11Source">
    /// The source is a Direct3D 11 screen capture, whose textures can go to the encoder without
    /// passing through memory.
    /// </param>
    /// <param name="isDmaBufSource">
    /// The source may hand out DMA-BUF frames, see <see cref="CanTakeDmaBuf"/>.
    /// </param>
    /// <returns>Null when an element is missing.</returns>
    public static Result? Build(VideoCodec codec, ScreenShareSettings settings, bool isD3D11Source = false,
        bool isDmaBufSource = false, Action<Exception>? onError = null,
        Client.Core.Settings.VideoSettings? videoSettings = null)
    {
        var preferences = videoSettings ?? Client.Core.Settings.VideoSettings.Current;

        // Turned off, the codec is not encoded at all rather than by another element
        if (preferences.IsEncoderOff(codec))
            return null;

        var encoder = VideoEncoderSelector.Select(codec, settings.EffectiveBitrateKbps,
            preferences.GetEncoder(codec), preferences.CodecOverrides, PixelsPerSecond(settings),
            codec == VideoCodec.H264 && settings.IsH264HighAllowed);

        if (encoder == null)
            return null;

        foreach (var route in GetRoutes(codec, settings, encoder, preferences.EncoderBufferMs, isD3D11Source, isDmaBufSource))
        {
            if (Parse(route.Description, onError) is not { } branch)
                continue;

            SetPreviewHeight(branch, 0);

            if (route.PreviewKind == VideoSurfaceKinds.DmaBuf)
            {
                using var filter = branch.GetByName(PreviewCapsName);
                Global.UtilSetObjectArg(filter!, "caps", VideoSourceFactory.Nv12DmaBufExportCaps()!);
            }

            // Every way ends in both sinks
            return new Result(branch, branch.GetByName(PreviewSinkName)!, branch.GetByName(EncodedSinkName)!, encoder,
                route.Scaler, route.PreviewKind, EncodesH264High(codec, settings, encoder));
        }

        return null;
    }
}
