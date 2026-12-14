namespace Client.Core.Media;

/// <summary>Why a codec is recommended.</summary>
public enum CodecAdviceReason
{
    /// <summary>It suits the rate that is asked for.</summary>
    Usual,

    /// <summary>It gives the smoothest picture at a high frame rate.</summary>
    HighFramerate,

    /// <summary>The video card encodes it, and the codec that would suit better only the processor.</summary>
    Hardware,

    /// <summary>The encoder of the codec that would suit better did not keep up before.</summary>
    OtherFellBehind,

    /// <summary>The codec that would suit better cannot be sent from here.</summary>
    OtherUnavailable
}

/// <summary>A codec that can be sent from here and the element that would encode it.</summary>
public sealed record CodecCandidate(VideoCodec Codec, string Encoder)
{
    public bool IsSoftware => VideoElementNames.IsSoftware(Encoder);
}

/// <summary>The codec recommended for a screen share. Only shown to the user: it never replaces a choice made.</summary>
/// <param name="Other">The codec that would suit the rate better, where <paramref name="Codec"/> is not it.</param>
public sealed record CodecAdvice(VideoCodec Codec, CodecAdviceReason Reason, VideoCodec? Other = null)
{
    /// <summary>
    /// Goes by this device alone, not by who watches: AV1 above 60 fps, where it is the smoothest, H.264 up to it;
    /// hardware before software; and not an encoder that fell behind before while another one may keep up.
    /// </summary>
    /// <returns>Null without candidates.</returns>
    public static CodecAdvice? ForScreen(IReadOnlyList<CodecCandidate> candidates, int height, int framerate,
        IReadOnlyList<EncoderRun> runs)
    {
        var isHighFramerate = framerate > ScreenShareSettings.HighFramerateThreshold;
        var usual = isHighFramerate ? VideoCodec.AV1 : VideoCodec.H264;

        var best = candidates
            .OrderBy(candidate => candidate.IsSoftware)
            .ThenBy(candidate => EncoderRun.Find(runs, candidate.Encoder, height, framerate) is { KeptUp: false } run
                ? run.MissedShare
                : 0)
            .ThenBy(candidate => candidate.Codec != usual)
            .FirstOrDefault();

        if (best == null)
            return null;

        if (best.Codec == usual)
            return new CodecAdvice(usual, isHighFramerate ? CodecAdviceReason.HighFramerate : CodecAdviceReason.Usual);

        var other = candidates.FirstOrDefault(candidate => candidate.Codec == usual);

        return new CodecAdvice(best.Codec, other == null ? CodecAdviceReason.OtherUnavailable
            : other.IsSoftware && !best.IsSoftware ? CodecAdviceReason.Hardware
            : CodecAdviceReason.OtherFellBehind, usual);
    }
}
