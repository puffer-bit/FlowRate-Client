using System.Globalization;
using Gst;
using Client.Core.Media;

namespace Client.GStreamer.Video;

/// <summary>
/// What a shown screen goes through after its capture: the picture is paced and scaled, and encoded
/// into a sink of encoded frames. A second leg feeds a sink with raw frames, so the sender sees what
/// is being sent.
/// </summary>
internal static partial class ScreenEncodingBranch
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
