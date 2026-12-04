using System;

namespace Client.Services;

/// <summary>
/// How the streams of a session look, as the appearance settings say; applied by <see cref="AppearanceApplier"/>.
/// </summary>
public static class StreamAppearance
{
    /// <summary>Whether the tile of our own stream is framed in the accent color.</summary>
    public static bool HighlightOwnStream { get; private set; } = true;

    public static event Action? Changed;

    public static void Apply(bool highlightOwnStream)
    {
        if (HighlightOwnStream == highlightOwnStream)
            return;

        HighlightOwnStream = highlightOwnStream;
        Changed?.Invoke();
    }
}
