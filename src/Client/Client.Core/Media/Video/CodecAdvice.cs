namespace Client.Core.Media;

/// <summary>A codec that can be sent from here and the element that would encode it.</summary>
public sealed record CodecCandidate(VideoCodec Codec, string Encoder)
{
    public bool IsSoftware => VideoElementNames.IsSoftware(Encoder);
}

/// <summary>The codec recommended for a picture. Only shown to the user: it never replaces a choice made.</summary>
public static class CodecAdvice
{
    /// <summary>
    /// Goes by this device alone, not by who watches: AV1 above 60 fps, where it is the smoothest, H.264 up to it;
    /// hardware before software; and not an encoder that fell behind before while another one may keep up.
    /// </summary>
    /// <returns>Null without candidates.</returns>
    public static VideoCodec? ForScreen(IReadOnlyList<CodecCandidate> candidates, int height, int framerate,
        IReadOnlyList<EncoderRun> runs)
    {
        var usual = framerate > ScreenShareSettings.HighFramerateThreshold ? VideoCodec.AV1 : VideoCodec.H264;

        return candidates
            .OrderBy(candidate => candidate.IsSoftware)
            .ThenBy(candidate => EncoderRun.Find(runs, candidate.Encoder, height, framerate) is { KeptUp: false } run
                ? run.MissedShare
                : 0)
            .ThenBy(candidate => candidate.Codec != usual)
            .FirstOrDefault()?.Codec;
    }

    /// <summary>A camera is small enough for any encoder, so it goes by the codec the server names.</summary>
    /// <returns>Null without candidates.</returns>
    public static VideoCodec? ForCamera(IReadOnlyList<CodecCandidate> candidates, VideoCodec ofServer) =>
        (candidates.FirstOrDefault(candidate => candidate.Codec == ofServer) ?? candidates.FirstOrDefault())?.Codec;
}
