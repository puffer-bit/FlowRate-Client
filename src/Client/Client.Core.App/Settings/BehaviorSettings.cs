namespace Client.Core.Settings;

/// <summary>
/// User preferences of the Behavior tab. The remembered auto connection identity is data, not a
/// preference, and lives outside of this model.
/// </summary>
public sealed class BehaviorSettings
{
    public bool KeepScreenOnWhileWatching { get; set; } = true;

    /// <summary>Whether the display is kept on while we share the screen: one that sleeps may end the capture.</summary>
    public bool KeepScreenOnWhileSharing { get; set; } = true;

    /// <summary>
    /// Seconds a stream nobody sees is still decoded, before its decoder is let go and showing it again waits
    /// for a keyframe; 0 decodes it for as long as it is hidden. It stops being drawn at once either way.
    /// </summary>
    public int HiddenStreamDecodeStopSeconds { get; set; } = DefaultHiddenStreamDecodeStopSeconds;

    public const int DefaultHiddenStreamDecodeStopSeconds = 60;

    /// <summary>The decoding of a hidden stream as a delay; null never stops it.</summary>
    public TimeSpan? HiddenStreamDecodeStop =>
        HiddenStreamDecodeStopSeconds > 0 ? TimeSpan.FromSeconds(HiddenStreamDecodeStopSeconds) : null;

    /// <summary>
    /// Whether the watched stream goes into picture in picture when the session is left for another page, and
    /// back when the session is open again.
    /// </summary>
    public bool IsAutoPictureInPictureEnabled { get; set; }

    public bool IsAutoConnectEnabled { get; set; } = true;

    public bool IsFallbackConnectionEnabled { get; set; } = false;
    public bool IsFallbackConnectionWarningEnabled { get; set; } = true;
    public bool IsPropagatedConnectionWarningEnabled { get; set; } = true;

    public CloseButtonAction CloseButtonAction { get; set; } = CloseButtonAction.Ask;

    public bool IsUpdateCheckOnStartupEnabled { get; set; } = true;
    public UpdateChannel UpdateChannel { get; set; } = UpdateChannel.Release;

    /// <summary>
    /// Whether the status turns idle, then sleeping, while the computer gets no input; shown so only while the user
    /// picked online.
    /// </summary>
    public bool IsAutoIdleEnabled { get; set; } = true;

    /// <summary>Minutes without input before the status turns idle.</summary>
    public int IdleAfterMinutes { get; set; } = DefaultIdleAfterMinutes;

    /// <summary>Minutes without input before the status turns sleeping; 0 never does.</summary>
    public int SleepAfterMinutes { get; set; } = DefaultSleepAfterMinutes;

    /// <summary>Whether the status stays online during a call, when listening without touching anything.</summary>
    public bool KeepActiveDuringCalls { get; set; }

    /// <summary>Whether the microphone button blinks when we talk with the microphone off.</summary>
    public bool IsMutedMicrophoneWarningEnabled { get; set; } = true;

    /// <summary>Whether the microphone button blinks when we talk without holding the key of push to talk.</summary>
    public bool IsPushToTalkWarningEnabled { get; set; } = true;

    public const int DefaultIdleAfterMinutes = 10;
    public const int DefaultSleepAfterMinutes = 120;

    /// <summary>The reaction a double tap puts on a message.</summary>
    public string QuickReaction { get; set; } = DefaultQuickReaction;

    public const string DefaultQuickReaction = "❤️";
}
