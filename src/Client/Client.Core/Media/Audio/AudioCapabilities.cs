using Client.Core.Settings;

namespace Client.Core.Media;

/// <summary>
/// What the audio of a platform can do, for the settings to offer only that.
/// </summary>
/// <param name="NoiseSuppressionLevels">The levels it runs, <see cref="NoiseSuppressionLevel.Off"/> first.</param>
/// <param name="HasVoiceDetection">Whether the voice gate can wait for a voice, see <see cref="VoiceGateOptions"/>.</param>
/// <param name="CanChooseOutputDevice">Whether the voices can play to another device than the default one.</param>
public sealed record AudioCapabilities(IReadOnlyList<NoiseSuppressionLevel> NoiseSuppressionLevels, bool HasVoiceDetection,
    bool CanChooseOutputDevice)
{
    /// <summary>Everything the settings offer, as the desktop runs it.</summary>
    public static AudioCapabilities Full { get; } = new(Enum.GetValues<NoiseSuppressionLevel>(), true, true);

    /// <summary>
    /// A level that runs here for the saved one: itself, or the strongest that runs below it, or the
    /// first that suppresses at all.
    /// </summary>
    public NoiseSuppressionLevel Resolve(NoiseSuppressionLevel saved)
    {
        if (NoiseSuppressionLevels.Contains(saved))
            return saved;
        if (saved == NoiseSuppressionLevel.Off)
            return NoiseSuppressionLevels[0];

        var suppressing = NoiseSuppressionLevels.Where(level => level != NoiseSuppressionLevel.Off).ToArray();
        if (suppressing.Length == 0)
            return NoiseSuppressionLevel.Off;

        return suppressing.Where(level => level < saved).DefaultIfEmpty(suppressing[0]).Max();
    }
}
