namespace Client.Core.Settings;

/// <summary>
/// How much quieter sounds get while someone speaks in the joined session. Each group of sounds reacts on its own
/// to our speech and to the speech of the others, each with its own amount.
/// </summary>
public sealed class AttenuationSettings
{
    public const double DefaultAmount = 0.5;

    /// <summary>The sound of streams and the audio and video of the chat; the voices are never made quieter.</summary>
    public AttenuationGroup Media { get; set; } = new() { WhenOthersSpeak = true };

    /// <summary>The short sounds of the interface.</summary>
    public AttenuationGroup UiSounds { get; set; } = new();

    /// <summary>The sounds of the system and of the other applications, where the platform lets them be changed.</summary>
    public AttenuationGroup System { get; set; } = new();

    /// <summary>
    /// Process names of the applications that the system group leaves alone, compared without case.
    /// </summary>
    public IReadOnlyList<string> ExcludedApps { get; set; } = [];
}

public sealed class AttenuationGroup
{
    public bool WhenISpeak { get; set; }

    /// <summary>The part of the volume taken away while we speak, from 0 (none) to 1 (silence).</summary>
    public double WhenISpeakAmount { get; set; } = AttenuationSettings.DefaultAmount;

    public bool WhenOthersSpeak { get; set; }

    /// <summary>The part of the volume taken away while the others speak, from 0 (none) to 1 (silence).</summary>
    public double WhenOthersSpeakAmount { get; set; } = AttenuationSettings.DefaultAmount;
}
