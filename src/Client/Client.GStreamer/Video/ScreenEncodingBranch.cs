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
    public const string EncodedSinkName = "encoded";
    public const string EncoderName = "encoder";

    // The first queue of the encoder leg, where frames are dropped to lower the rate of an
    // encoder that cannot go down to its bitrate, see EncoderFramerateGovernor
    public const string EncoderQueueName = "encoder_queue";

    // The postprocessor of a VA-API encoder, see GstVaStageTimer
    public const string VaScalerName = "va_scaler";

    // Where the capture comes in after the pacing, for the rate it delivers
    public const string SplitName = "split";

    // The leg of the encoder where the capture comes as it is: {6} scales and converts, then the ready
    // pictures wait in {1} for the encoder in {2}.
    private const string EncoderLeg =
        "split. ! queue name=" + EncoderQueueName + " max-size-buffers=1 leaky=downstream ! {6}{1}" +
        "{2} ! " +
        "{3} ";

    // The same where the pictures reach the tee already scaled and converted on the GPU: they wait in
    // the ready queue alone, which is the first one of the leg then
    private const string ReadyEncoderLeg =
        "split. ! {1}" +
        "{2} ! " +
        "{3} ";

    // Evens out an encoder that takes longer than a frame now and then: with a single place every
    // such moment lost a frame. The pictures wait converted, in surfaces of our own, so the capture
    // gets its buffers back at once. It is empty while the encoder keeps up and drops the oldest when
    // full. The number of frames bounds the surfaces where the timestamps do not tell the time
    private const string ReadyQueue =
        "queue{2} leaky=downstream max-size-bytes=0 max-size-buffers={0} max-size-time={1} ! ";

    // What FrameBuffer.Automatic comes to before the encoder: the queue empties by itself, so there is
    // nothing to follow
    private static readonly TimeSpan AutomaticEncoderBuffer = TimeSpan.FromMilliseconds(33);

    // videorate turns the uneven capture into a steady rate, which the rate control of the encoders
    // relies on. Both legs drop what is late: only the encoder has a short queue, see ReadyQueue.
    //
    // Each leg scales for itself, after the tee: a limit placed before it is negotiated against
    // both legs, and the smaller preview would then shrink what is sent as well.
    //
    // The encoded picture ends in {3}, described by VideoCodecPipeline.
    private const string Description =
        "queue max-size-buffers=2 leaky=downstream ! " +
        "videorate drop-only=true max-rate={0} ! tee name=split " +

        EncoderLeg +

        "split. ! valve name=" + PreviewValveName + " ! queue max-size-buffers=1 leaky=downstream ! " +
        "videoscale ! videoconvert ! " +
        VideoFramePump.FrameCaps + ",height=[2,{4}],pixel-aspect-ratio=1/1 ! {5}";

    // CaptureBridge already limits the variable-rate PipeWire stream, or the source does. Do not pace it
    // again or retain another GPU surface before the tee. Each consumer takes the capture
    // through its own single-frame queue; the encoder's output is never dropped.
    private const string VaDmaBufDescription =
        "tee name=split " +

        EncoderLeg +

        "split. ! valve name=" + PreviewValveName + " ! queue max-size-buffers=1 leaky=downstream ! " +
        "{7} ! {5}";

    // The same for a Direct3D 11 capture on Windows: the frames stay textures from the capture to the
    // encoder. d3d11convert scales and converts once, before the tee: d3d11screencapturesrc keeps to the
    // rate of its caps by the clock, so there is nothing to pace. The preview is scaled down on the
    // GPU to the height it is shown at before it is downloaded: the download and the upload into the
    // picture cost by the pixel, and a capture of 2560x1440 at 60 fps shown whole took a seventh of the
    // GPU here and as much again to draw
    private const string D3D11Description =
        "{6}tee name=split " +

        ReadyEncoderLeg +

        "split. ! valve name=" + PreviewValveName + " ! queue max-size-buffers=1 leaky=downstream ! " +
        "d3d11convert ! capsfilter name=" + PreviewSizeName + " ! " +
        "d3d11download ! " + VideoFramePump.FrameCaps + " ! {5}";

    // Hardware encoders of Windows that take Direct3D 11 textures as they are
    private static readonly string[] D3D11Encoders =
        ["nvd3d11h264enc", "amfh264enc", "qsvh264enc", "mfh264enc", "nvd3d11av1enc", "amfav1enc", "qsvav1enc"];

    // The sink never drops:
    // a lost frame would break every one up to the next keyframe; it holds the encoder back instead
    private const string EncodedSink =
        "appsink name=" + EncodedSinkName + " max-buffers=8 drop=false enable-last-sample=false wait-on-eos=false sync=false async=false";

    // Scales and converts for the encoder: on the GPU where the encoder is a VA-API one, whose
    // postprocessor does both, or takes Direct3D 11 textures, otherwise on the CPU
    private const string CpuScale = "videoscale ! video/x-raw,height=[2,{0}],pixel-aspect-ratio=1/1 ! videoconvert ! ";
    private const string VaScale = "vapostproc name=" + VaScalerName + " ! video/x-raw(memory:VAMemory),height=[2,{0}],pixel-aspect-ratio=1/1 ! ";
    private const string D3D11Scale = "d3d11convert ! video/x-raw(memory:D3D11Memory),format=NV12,height=[2,{0}],pixel-aspect-ratio=1/1 ! ";

    /// <param name="Bin">A bin with a single sink pad, which ends in its two sinks.</param>
    /// <param name="Preview">Sink of the preview leg, for a <see cref="VideoFramePump"/>.</param>
    /// <param name="Encoded">Sink of the encoded frames.</param>
    /// <param name="Scaler">Where the picture is scaled and converted for the encoder, for the log.</param>
    /// <param name="IsH264High">The pictures are H.264 High rather than Constrained Baseline.</param>
    public sealed record Result(Bin Bin, Element Preview, Element Encoded, VideoEncoderChoice Encoder, string Scaler,
        VideoOutputKind PreviewKind = VideoOutputKind.Memory, bool IsH264High = false);

    /// <summary>
    /// Whether the encoder makes H.264 High for these settings: where they allow it and the encoder is a
    /// hardware one; openh264 makes Constrained Baseline only.
    /// </summary>
    public static bool EncodesH264High(VideoCodec codec, ScreenShareSettings settings, VideoEncoderChoice encoder) =>
        codec == VideoCodec.H264 && settings.IsH264HighAllowed && encoder.IsHardware;

    // A 16:9 picture of the height it is expected to have
    private static long PixelsPerSecond(ScreenShareSettings settings) =>
        (long)settings.ExpectedHeight * settings.ExpectedHeight * 16 / 9 * settings.Framerate;

    private static string DescribeReadyQueue(int framerate, int bufferMs, bool isFirst)
    {
        var time = Client.Core.Settings.FrameBuffer.ToTime(bufferMs) ?? AutomaticEncoderBuffer;
        var frames = Math.Max(1, (int)Math.Ceiling(time.TotalSeconds * framerate));

        return string.Format(CultureInfo.InvariantCulture, ReadyQueue, frames, (long)time.TotalNanoseconds,
            isFirst ? " name=" + EncoderQueueName : "");
    }

    private static string Describe(VideoCodec codec, ScreenShareSettings settings, VideoEncoderChoice encoder,
        int bufferMs, string scale, string description = Description) =>
        string.Format(CultureInfo.InvariantCulture, description, settings.Framerate,
            DescribeReadyQueue(settings.Framerate, bufferMs, description == D3D11Description),
            encoder.ToLaunchString(EncoderName),
            VideoCodecPipeline.For(codec, EncodesH264High(codec, settings, encoder)).Capture + " ! " + EncodedSink, PreviewMaxHeight,
            description == VaDmaBufDescription
                ? $"appsink name={PreviewSinkName} max-buffers=1 drop=true enable-last-sample=false wait-on-eos=false sync=false async=false processing-deadline=0"
                : VideoFramePump.SinkDescription(PreviewSinkName),
            string.Format(CultureInfo.InvariantCulture, scale, settings.ScaleHeight),
            (VideoSurfaceSupport.Supports(VideoSurfaceKinds.DmaBuf) && VideoSourceFactory.Nv12DmaBufExportCaps() != null)
                ? "vapostproc ! video/x-raw(memory:DMABuf),format=DMA_DRM ! capsfilter name=preview_caps"
                : "vapostproc ! " + VideoFramePump.FrameCaps);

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
        SelectEncoder(codec, 1000) is { } encoder &&
        encoder.Factory.StartsWith("va", StringComparison.Ordinal) && ElementFactory.Find("vapostproc") != null;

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
        Bin? ParseBranch(string description) => Parse(description, onError);
        var preferences = videoSettings ?? Client.Core.Settings.VideoSettings.Current;

        // Turned off, the codec is not encoded at all rather than by another element
        if (preferences.IsEncoderOff(codec))
            return null;

        var encoder = VideoEncoderSelector.Select(codec, settings.EffectiveBitrateKbps,
            preferences.GetEncoder(codec), preferences.CodecOverrides, PixelsPerSecond(settings),
            codec == VideoCodec.H264 && settings.IsH264HighAllowed);

        if (encoder == null)
            return null;

        var scale = encoder.Factory.StartsWith("va", StringComparison.Ordinal) && ElementFactory.Find("vapostproc") != null
            ? VaScale
            : CpuScale;
        string scaler;
        Bin? branch = null;
        var previewKind = VideoOutputKind.Memory;

        // Both legs end in their sinks, so the only open end is the input
        if (isD3D11Source && D3D11Encoders.Contains(encoder.Factory) &&
            ElementFactory.Find("d3d11convert") != null && ElementFactory.Find("d3d11download") != null)
        {
            branch = ParseBranch(Describe(codec, settings, encoder, preferences.EncoderBufferMs, D3D11Scale, D3D11Description));
            scaler = "GPU (Direct3D 11)";

            if (branch != null)
                SetPreviewHeight(branch, 0);
        }
        else
        {
            scaler = "";
        }

        if (branch == null && isDmaBufSource && scale == VaScale)
        {
            branch = ParseBranch(Describe(codec, settings, encoder, preferences.EncoderBufferMs, scale, VaDmaBufDescription));
            scaler = "GPU (VA-API, DMA-BUF)";
            if (branch != null && VideoSurfaceSupport.Supports(VideoSurfaceKinds.DmaBuf) &&
                VideoSourceFactory.Nv12DmaBufExportCaps() != null)
                previewKind = VideoOutputKind.DmaBuf;
        }

        if (previewKind == VideoOutputKind.DmaBuf)
        {
            using var filter = branch!.GetByName("preview_caps");
            Global.UtilSetObjectArg(filter!, "caps", VideoSourceFactory.Nv12DmaBufExportCaps()!);
        }

        // A VA surface cannot be handed to the generic CPU branch unchanged.
        if (branch == null && isDmaBufSource)
            return null;

        if (branch == null)
        {
            branch = ParseBranch(Describe(codec, settings, encoder, preferences.EncoderBufferMs, scale));
            scaler = scale == VaScale ? "GPU (VA-API)" : "CPU";
        }

        // The postprocessor may not take what the capture gives
        if (branch == null && scale != CpuScale)
        {
            scaler = "CPU";
            branch = ParseBranch(Describe(codec, settings, encoder, preferences.EncoderBufferMs, CpuScale));
        }

        if (branch?.GetByName(PreviewSinkName) is not { } preview)
        {
            branch?.Dispose();
            return null;
        }

        if (branch.GetByName(EncodedSinkName) is not { } encoded)
        {
            preview.Dispose();
            branch.Dispose();
            return null;
        }

        return new Result(branch, preview, encoded, encoder, scaler, previewKind, EncodesH264High(codec, settings, encoder));
    }
}
