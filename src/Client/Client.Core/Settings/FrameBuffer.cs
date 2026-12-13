namespace Client.Core.Settings;

/// <summary>
/// How long frames may wait for what comes after them, in ms: the choices are the same before the
/// encoder of a sender and before the screen of a viewer.
/// </summary>
public static class FrameBuffer
{
    /// <summary>The value that leaves the time to the side the frames wait on.</summary>
    public const int Automatic = 0;

    public static IReadOnlyList<int> Choices { get; } = [Automatic, 33, 66, 100];

    /// <summary>The value itself, or <see cref="Automatic"/> for one that cannot be chosen.</summary>
    public static int Normalize(int milliseconds) => Choices.Contains(milliseconds) ? milliseconds : Automatic;

    /// <returns>Null for <see cref="Automatic"/>.</returns>
    public static TimeSpan? ToTime(int milliseconds) =>
        Normalize(milliseconds) == Automatic ? null : TimeSpan.FromMilliseconds(milliseconds);

    public static int IndexOf(int milliseconds) => Choices.ToList().IndexOf(Normalize(milliseconds));

    public static int FromIndex(int index) => Choices[Math.Clamp(index, 0, Choices.Count - 1)];
}
