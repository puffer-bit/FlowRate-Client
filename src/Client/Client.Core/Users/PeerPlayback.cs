namespace Client.Core.Users;

/// <summary>
/// How a user is played on this client. Local only, the other listeners are not affected.
/// </summary>
/// <param name="Volume">Linear gain of the original level: 1 is 100%, up to <see cref="MaxVolume"/>.</param>
public readonly record struct PeerPlayback(double Volume, bool IsMuted)
{
    public const double NormalMaxVolume = 1.0;
    public const double MaxVolume = 2.0;

    public static PeerPlayback Default => new(1.0, false);

    /// <summary>
    /// The gain actually applied to the stream.
    /// </summary>
    public double EffectiveVolume => IsMuted ? 0 : Math.Clamp(Volume, 0, MaxVolume);
}
