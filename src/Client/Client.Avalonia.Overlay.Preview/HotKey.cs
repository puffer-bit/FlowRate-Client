using System;
using System.Collections.Generic;
using Avalonia.Input;
using Avalonia.Threading;
using Client.Core.Settings;
using Client.Services.HotKeys;
using Client.Services.Overlay.Linux;

namespace Client.Avalonia.Overlay.Preview;

/// <summary>
/// One hot key heard in every application, through the listeners of the desktop app. Its keys can be pressed in any order.
/// The application in front gets them too, except for a Shift that is pressed last.
/// </summary>
internal sealed class HotKey : IDisposable
{
    private readonly HotKeyGesture _gesture;
    private readonly Action _pressed;
    private readonly IGlobalKeyListener? _listener;
    private readonly ShiftGrab? _shiftGrab;

    // Touched only by the thread of the listener
    private readonly HashSet<PhysicalKey> _modifiersDown = [];
    private bool _isKeyDown;

    /// <param name="pressed">Called on the UI thread.</param>
    public HotKey(HotKeyGesture gesture, Action pressed)
    {
        _gesture = gesture;
        _pressed = pressed;

        if (OperatingSystem.IsWindows())
            _listener = WindowsKeyListener.TryStart(OnKey);
        else if (OperatingSystem.IsMacOS())
            _listener = MacKeyListener.TryStart(OnKey);
        if (!OperatingSystem.IsLinux())
            return;

        if (gesture.Modifiers == KeyModifiers.Shift)
            _shiftGrab = ShiftGrab.TryCreate();
        _listener = EvdevKeyListener.TryStart(OnKey) ?? (IGlobalKeyListener?)XInputKeyListener.TryStart(OnKey, OnModifierSync);
    }

    public GlobalHotKeysBackend Backend => _listener?.Kind ?? GlobalHotKeysBackend.None;

    private void OnKey(PhysicalKey key, bool isDown, bool isRepeat)
    {
        if (isRepeat)
            return;

        // The modifiers held before the key, which can be a modifier itself
        var modifiers = HeldModifiers();

        if (HotKeyGesture.IsModifier(key))
            OnModifierSync(key, isDown);

        if (key == _gesture.Key)
        {
            _isKeyDown = isDown;
            // The game has a use for Shift of its own, so it does not get the one that finishes the hot key
            _shiftGrab?.Set(isDown && modifiers == KeyModifiers.None);

            if (isDown && HotKeyGesture.Of(modifiers, key) == _gesture)
                Dispatcher.UIThread.Post(_pressed);
        }
        else if (isDown && _isKeyDown && modifiers != _gesture.Modifiers && HeldModifiers() == _gesture.Modifiers)
        {
            Dispatcher.UIThread.Post(_pressed);
        }
    }

    private KeyModifiers HeldModifiers()
    {
        var modifiers = KeyModifiers.None;
        foreach (var modifier in _modifiersDown)
            modifiers |= HotKeyGesture.ModifierOf(modifier);
        return modifiers;
    }

    private void OnModifierSync(PhysicalKey key, bool isDown)
    {
        if (isDown)
            _modifiersDown.Add(key);
        else
            _modifiersDown.Remove(key);
    }

    public void Dispose()
    {
        // The thread of the listener ends first: it uses the grab
        _listener?.Dispose();
        _shiftGrab?.Dispose();
    }
}
