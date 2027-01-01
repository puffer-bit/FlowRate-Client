namespace Client.Core.Settings;

/// <summary>What a hot key does. The values are saved, so they are never reused.</summary>
public enum HotKeyAction
{
    ToggleMicrophone = 1,
    ToggleSound = 2,

    /// <summary>Held to talk: while it has keys the microphone sends only while they are held.</summary>
    PushToTalk = 3,
    ToggleAfk = 4,
    ToggleScreenShare = 5,
    LeaveSession = 6,
    AcceptCall = 7,
    DeclineCall = 8,

    /// <summary>Opens the clickable overlay over the game and closes it.</summary>
    ToggleOverlay = 9
}

/// <summary>How the hot keys are heard outside of the window of the application.</summary>
public enum GlobalHotKeysBackend
{
    /// <summary>Only while the window has the focus.</summary>
    None,

    /// <summary>The keyboards are read from /dev/input.</summary>
    Evdev,

    /// <summary>Raw key events of the X server, also of XWayland when the desktop lets them out.</summary>
    XInput,

    /// <summary>A low level keyboard hook of Windows.</summary>
    WindowsHook,

    /// <summary>A listening event tap of macOS, allowed under Input Monitoring.</summary>
    MacEventTap
}

/// <summary>
/// The keys of one action.
/// </summary>
/// <param name="Gesture">
/// Modifiers and one physical key, as "Ctrl+Shift+M" with the names of the Avalonia physical keys;
/// null when nothing is assigned.
/// </param>
/// <param name="IsGlobal">Heard in other applications as well, not only in the window.</param>
public sealed record HotKeyBinding(HotKeyAction Action, string? Gesture, bool IsGlobal = true);

/// <summary>
/// User preferences of the Hotkeys tab. A key is only listened to and never taken away: it still
/// types where it is pressed.
/// </summary>
public sealed record HotKeysSettings
{
    public static IReadOnlyList<HotKeyAction> Actions { get; } =
    [
        HotKeyAction.ToggleMicrophone, HotKeyAction.ToggleSound, HotKeyAction.PushToTalk, HotKeyAction.ToggleAfk,
        HotKeyAction.ToggleScreenShare, HotKeyAction.LeaveSession, HotKeyAction.AcceptCall, HotKeyAction.DeclineCall,
        HotKeyAction.ToggleOverlay
    ];

    /// <summary>Acts while its keys are held, so their release is reported as well.</summary>
    public static bool IsHeld(HotKeyAction action) => action == HotKeyAction.PushToTalk;

    /// <summary>
    /// Its keys can be pressed in any order. Not for the others: a key that is down already would act once a modifier
    /// of something else comes to it.
    /// </summary>
    public static bool IsAnyOrder(HotKeyAction action) => action == HotKeyAction.ToggleOverlay;

    /// <summary>Push to talk has keys and the hot keys are on.</summary>
    public bool IsPushToTalkEnabled => IsEnabled && Get(HotKeyAction.PushToTalk).Gesture != null;

    public bool IsEnabled { get; init; } = true;

    public bool IsGlobalEnabled { get; init; } = true;

    /// <summary>One binding for each of <see cref="Actions"/>. By default only the overlay has keys: it is turned on by itself.</summary>
    public IReadOnlyList<HotKeyBinding> Bindings { get; init; } =
        Actions.Select(CreateDefault).ToList();

    public HotKeyBinding Get(HotKeyAction action) =>
        Bindings.FirstOrDefault(binding => binding.Action == action) ?? CreateDefault(action);

    public HotKeysSettings With(HotKeyBinding binding) => this with
    {
        Bindings = Actions.Select(action => action == binding.Action ? binding : Get(action)).ToList()
    };

    private static HotKeyBinding CreateDefault(HotKeyAction action) =>
        new(action, action == HotKeyAction.ToggleOverlay ? "Shift+Backquote" : null);
}
