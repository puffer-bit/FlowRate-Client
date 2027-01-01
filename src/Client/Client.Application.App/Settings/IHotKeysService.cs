using Client.Core.Settings;

namespace Client.Application.Settings;

/// <summary>
/// The hot keys: what is assigned, and the actions they trigger. The platform listens to the keys
/// and reports a press with <see cref="Raise"/>; everything else follows <see cref="SettingsChanged"/>
/// at once.
/// </summary>
public interface IHotKeysService
{
    /// <summary>The settings in effect, the defaults until <see cref="ApplyAsync"/>.</summary>
    HotKeysSettings Current { get; }

    /// <summary>How the keys are heard outside of the window, set by the platform.</summary>
    GlobalHotKeysBackend Backend { get; set; }

    /// <summary>
    /// The keys trigger nothing, while the user presses the ones to assign.
    /// </summary>
    bool IsSuspended { get; set; }

    /// <summary>The settings or <see cref="Backend"/> changed. Raised on the thread of the change.</summary>
    event Action? SettingsChanged;

    /// <summary>A key of an action was pressed and the keys are on.</summary>
    event Action<HotKeyAction>? Triggered;

    /// <summary>Puts the saved settings into effect. Called once at start.</summary>
    Task ApplyAsync();

    /// <summary>Saves the settings and puts them into effect at once.</summary>
    Task SaveSettingsAsync(HotKeysSettings settings);

    /// <summary>
    /// Whether a press of the keys of the action is heard by <see cref="Backend"/>, so the window
    /// must not report it once more.
    /// </summary>
    bool IsHeardGlobally(HotKeyAction action);

    /// <summary>The keys of an action that acts while held were released, see <see cref="HotKeysSettings.IsHeld"/>.</summary>
    event Action<HotKeyAction>? Released;

    /// <summary>
    /// Whether the action has anything to act on. The keys of one that has not are not listened to. Only the overlay
    /// starts without it: nobody listens to the keyboard for an overlay that is off.
    /// </summary>
    bool IsActive(HotKeyAction action);

    /// <summary>See <see cref="IsActive"/>. Raises <see cref="SettingsChanged"/> when that changes.</summary>
    void SetActive(HotKeyAction action, bool isActive);

    /// <summary>Reports a press of the keys of an action.</summary>
    void Raise(HotKeyAction action);

    /// <summary>Reports the release of the keys of an action that acts while held.</summary>
    void RaiseRelease(HotKeyAction action);
}
