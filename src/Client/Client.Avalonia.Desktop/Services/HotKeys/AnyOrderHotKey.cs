using System;
using Avalonia.Input;

namespace Client.Services.HotKeys;

/// <summary>
/// A hot key whose modifiers may also come after its key. Used by the thread of the listener.
/// </summary>
/// <param name="holdShift">
/// Told to keep Shift from the application in front while the key alone is held: the game has a use for Shift of its own,
/// so it does not get the one that finishes the hot key. Null where that is not possible.
/// </param>
internal sealed class AnyOrderHotKey(HotKeyGesture gesture, Action<bool>? holdShift = null)
{
    private readonly Action<bool>? _holdShift = gesture.Modifiers == KeyModifiers.Shift ? holdShift : null;
    private bool _isKeyDown;

    /// <param name="before">The modifiers held before the key changed.</param>
    /// <param name="after">The ones held now: the key can be a modifier itself.</param>
    /// <returns>The hot key has just been pressed.</returns>
    public bool OnKey(PhysicalKey key, bool isDown, KeyModifiers before, KeyModifiers after)
    {
        if (key != gesture.Key)
            return isDown && _isKeyDown && before != gesture.Modifiers && after == gesture.Modifiers;

        _isKeyDown = isDown;
        _holdShift?.Invoke(isDown && before == KeyModifiers.None);
        return isDown && HotKeyGesture.Of(before, key) == gesture;
    }
}
