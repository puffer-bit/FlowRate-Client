using Client.Core.Settings;

namespace Client.Application.Attenuation;

/// <summary>A group of sounds that gets quieter on its own while someone speaks.</summary>
public enum AttenuationTarget
{
    Media,
    UiSounds,
    System
}

/// <summary>
/// Tells by how much each group of sounds is multiplied now, from who speaks in the joined session and the
/// <see cref="AttenuationSettings"/>. The factor goes down quickly when speech starts, stays down for a short
/// while after it ends and comes back smoothly.
/// </summary>
public interface IAttenuationController
{
    /// <summary>Raised with the group and its new factor, on every step of a change. Raised on any thread.</summary>
    event Action<AttenuationTarget, double>? FactorChanged;

    /// <summary>From 0 (silence) to 1 (the volume the user chose).</summary>
    double GetFactor(AttenuationTarget target);

    void Apply(AttenuationSettings settings);

    /// <summary>The user we are on the connected coordinator, whose speech is ours; null while not connected.</summary>
    void SetCurrentUser(int? userId);
}
