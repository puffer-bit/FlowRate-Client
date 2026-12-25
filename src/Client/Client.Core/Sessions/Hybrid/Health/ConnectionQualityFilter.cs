namespace Client.Core.Sessions.Hybrid;

/// <summary>
/// Holds a rating of a connection until several readings in a row disagree with it, so that one bad reading
/// does not make the indicator blink.
/// </summary>
public sealed class ConnectionQualityFilter
{
    /// <summary>
    /// How many readings in a row have to differ from the rating to change it.
    /// </summary>
    public const int ReadingsToChange = 2;

    private int _differing;

    public ConnectionQuality Current { get; private set; }

    /// <summary>
    /// Takes the rating of a new reading. The first one known and the loss of it count at once.
    /// </summary>
    /// <returns>The rating to show.</returns>
    public ConnectionQuality Update(ConnectionQuality reading)
    {
        if (reading == Current)
        {
            _differing = 0;
            return Current;
        }

        if (Current != ConnectionQuality.Unknown && reading != ConnectionQuality.Unknown &&
            ++_differing < ReadingsToChange)
            return Current;

        _differing = 0;
        return Current = reading;
    }

    public void Reset()
    {
        _differing = 0;
        Current = ConnectionQuality.Unknown;
    }
}
