namespace Client.Core.Media;

/// <summary>
/// How far a received video track is paused while nobody sees it. The track keeps coming either way:
/// the server, those who show it and the sound of a screen know nothing of the pause.
/// </summary>
public enum VideoPause
{
    /// <summary>Decoded and handed out.</summary>
    None,

    /// <summary>
    /// Decoded but not handed out, so nothing is drawn. The decoder keeps up with the stream, and it is shown
    /// again from its next picture.
    /// </summary>
    Render,

    /// <summary>
    /// Not decoded at all, the decoder is let go. Showing it again waits for a keyframe, which is asked for
    /// when it does not come on its own.
    /// </summary>
    Decode
}
