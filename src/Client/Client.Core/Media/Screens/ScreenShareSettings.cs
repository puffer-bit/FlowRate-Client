namespace Client.Core.Media;

/// <summary>
/// How a screen is shared, as the user set it up before starting. It travels from the dialog to the
/// start of the share, and the last choice is stored for the next one.
/// </summary>
public sealed record ScreenShareSettings
{
    public const int DefaultMaxHeight = 1080;

    /// <summary>
    /// <see cref="MaxHeight"/> of a picture sent at the size of the source, unscaled.
    /// </summary>
    public const int NativeHeight = 0;

    /// <summary>
    /// Heights from this one up ask a lot of the hardware and the network of everyone involved.
    /// </summary>
    public const int HighHeightThreshold = 2160;

    // The limit a native picture is held to: no screen is taller, while the scaling caps want a number
    private const int NativeScaleLimit = 4320;

    // The height a native picture is taken for when its source did not tell: between a usual
    // screen and a 4K one
    private const int UnknownNativeHeight = 1440;
    public const int DefaultFramerate = 30;

    /// <summary>
    /// The largest bitrate that can be set, in kbit/s. Every encoder takes a value up to it.
    /// </summary>
    public const int MaxBitrateKbps = 999_999;

    // What a picture of 1080 lines takes at 30 frames per second, the others are counted from it
    private const int ReferenceBitrateKbps = 6000;
    private const int ReferenceHeight = 1080;
    private const int ReferenceFramerate = 30;

    // Up to this rate a frame differs little from the one before it; above it the frames get no
    // smaller, and each one more takes about as many bits
    private const int LinearFramerate = 60;
    private const int MinRecommendedBitrateKbps = 500;

    // How far a bitrate may be from the recommended one before the picture or the viewers suffer
    private const double LowBitrateFactor = 0.5;
    private const double HighBitrateFactor = 3.0;

    /// <summary>
    /// The heights the user chooses from, in pixels, and <see cref="NativeHeight"/>.
    /// </summary>
    public static IReadOnlyList<int> MaxHeights { get; } = [480, 720, 1080, 1440, 2160, NativeHeight];

    /// <summary>
    /// The frame rates the user chooses from, in frames per second.
    /// </summary>
    public static IReadOnlyList<int> Framerates { get; } = [15, 30, 60, 120];

    // The highest rate before 120 replaced it; settings saved with it keep a high rate
    private const int FormerHighFramerate = 144;

    /// <summary>
    /// Rates above this one load the GPUs and the network of everyone involved and are worth a warning.
    /// </summary>
    public const int HighFramerateThreshold = 60;

    /// <summary>
    /// The height a larger picture is scaled down to, keeping its proportions. A smaller one is sent as it
    /// is, and every one with <see cref="NativeHeight"/>.
    /// </summary>
    public int MaxHeight { get; init; } = DefaultMaxHeight;

    public bool IsNative => MaxHeight == NativeHeight;

    /// <summary>
    /// The height of the shared picture where the system told it, or null. Not stored: it belongs to the
    /// source of one share. Only a native picture takes its bitrate from it.
    /// </summary>
    public int? SourceHeight { get; init; }

    /// <summary>
    /// The height the picture is scaled down to, for the scalers and the encoders: a number even where
    /// the picture is sent as it is.
    /// </summary>
    public int ScaleHeight => IsNative ? NativeScaleLimit : MaxHeight;

    /// <summary>
    /// The height the picture is expected to have once scaled: what the bitrate is counted for.
    /// </summary>
    public int ExpectedHeight => IsNative
        ? SourceHeight is > 0 and <= NativeScaleLimit and var height ? height : UnknownNativeHeight
        : MaxHeight;

    /// <summary>
    /// Frames sent per second.
    /// </summary>
    public int Framerate { get; init; } = DefaultFramerate;

    public bool IsHighFramerate => Framerate > HighFramerateThreshold;

    /// <summary>
    /// 4K or larger, or a native picture of a source that may be one.
    /// </summary>
    public bool IsHighResolution => IsNative ? SourceHeight is not { } height || height >= HighHeightThreshold
        : MaxHeight >= HighHeightThreshold;

    /// <summary>
    /// The bitrate the user set, in kbit/s, or null to use <see cref="RecommendedBitrateKbps"/>. It is
    /// taken as it is, however far from the recommended one.
    /// </summary>
    public int? BitrateKbps { get; init; }

    /// <summary>
    /// The sound goes along with the picture: of the shown window, of the whole system for a
    /// monitor, or on Linux of the application in <see cref="AudioAppKey"/>.
    /// </summary>
    public bool IsAudioEnabled { get; init; }

    /// <summary>
    /// The application whose sound is shared on Linux, or null for none.
    /// </summary>
    public string? AudioAppKey { get; init; }

    /// <summary>The codec the user picked, or null for <see cref="VideoSending.Automatic"/>.</summary>
    public VideoCodec? Codec { get; init; }

    /// <summary>Lost packets are sent again when the viewers ask, which takes some bitrate more.</summary>
    public bool IsRtxEnabled { get; init; } = true;

    /// <summary>
    /// H.264 may go out in High where the encoder can: the user did not turn it off and the server takes
    /// it. Set for each start, never saved.
    /// </summary>
    public bool IsH264HighAllowed { get; init; }

    /// <summary>
    /// The bitrate that suits a picture of this size and rate, in kbit/s.
    /// </summary>
    /// <remarks>
    /// It follows the number of pixels, which goes with the square of the height. Up to 60 frames per
    /// second twice the frames take far less than twice the bits, since neighbouring frames of a screen
    /// differ little; above it the bits follow the frames (1080p60 8500, 1080p120 17000, 1440p60 15100,
    /// 2160p60 33900, 2160p120 67900).
    /// </remarks>
    public int RecommendedBitrateKbps
    {
        get
        {
            var size = Math.Pow((double)ExpectedHeight / ReferenceHeight, 2);
            var rate = Math.Sqrt((double)Math.Min(Framerate, LinearFramerate) / ReferenceFramerate) *
                       Math.Max(1.0, (double)Framerate / LinearFramerate);

            return Math.Max(MinRecommendedBitrateKbps, (int)Math.Round(ReferenceBitrateKbps * size * rate / 100) * 100);
        }
    }

    /// <summary>
    /// The bitrate the encoder is given, in kbit/s.
    /// </summary>
    public int EffectiveBitrateKbps => BitrateKbps ?? RecommendedBitrateKbps;

    /// <summary>
    /// Whether <paramref name="bitrateKbps"/> is too little for this size and rate to look good.
    /// </summary>
    public bool IsBitrateTooLow(int bitrateKbps) => bitrateKbps < RecommendedBitrateKbps * LowBitrateFactor;

    /// <summary>
    /// Whether <paramref name="bitrateKbps"/> is far more than this size and rate need.
    /// </summary>
    public bool IsBitrateTooHigh(int bitrateKbps) => bitrateKbps > RecommendedBitrateKbps * HighBitrateFactor;

    /// <summary>
    /// The same settings with every value that cannot be chosen replaced by its default.
    /// </summary>
    public ScreenShareSettings Normalize() => new()
    {
        MaxHeight = MaxHeights.Contains(MaxHeight) ? MaxHeight : DefaultMaxHeight,
        Framerate = Framerates.Contains(Framerate) ? Framerate
            : Framerate == FormerHighFramerate ? Framerates[^1]
            : DefaultFramerate,
        SourceHeight = SourceHeight is > 0 ? SourceHeight : null,
        BitrateKbps = BitrateKbps is > 0 and <= MaxBitrateKbps ? BitrateKbps : null,
        IsAudioEnabled = IsAudioEnabled,
        AudioAppKey = string.IsNullOrWhiteSpace(AudioAppKey) ? null : AudioAppKey,
        Codec = Codec,
        IsRtxEnabled = IsRtxEnabled,
        IsH264HighAllowed = IsH264HighAllowed
    };
}
