using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia.Input;
using Avalonia.Threading;
using Client.Application.Settings;
using Client.Core.Settings;
using Client.Services.Overlay.Linux;
using Microsoft.Extensions.Logging;

namespace Client.Services.HotKeys;

/// <summary>
/// Listens to the keyboard of the whole machine while some hot key is to be heard in other
/// applications, and reports the presses of the assigned keys to <see cref="IHotKeysService"/>.
/// Follows every change of the settings at once.
/// </summary>
public sealed partial class GlobalHotKeys : IDisposable
{
    private readonly IHotKeysService _service;
    private readonly ILogger<GlobalHotKeys> _logger;
    private readonly System.Threading.Lock _lock = new();

    private IGlobalKeyListener? _listener;
    private volatile (HotKeyGesture Gesture, HotKeyAction Action)[] _bindings = [];
    private (HotKeyGesture Gesture, HotKeyAction Action)? _anyOrderBinding;

    // Replaced only while there is no listener, which is the one to use them
    private AnyOrderHotKey? _anyOrder;
    private ShiftGrab? _shiftGrab;

    // Touched only by the thread of the listener
    private readonly HashSet<PhysicalKey> _modifiersDown = [];
    // The actions that act while held, by the key whose release ends them
    private readonly Dictionary<HotKeyAction, PhysicalKey> _held = [];

    public GlobalHotKeys(IHotKeysService service, ILogger<GlobalHotKeys> logger)
    {
        _service = service;
        _logger = logger;
    }

    public void Start()
    {
        _service.SettingsChanged += Update;
        Update();
    }

    private void Update()
    {
        lock (_lock)
        {
            var settings = _service.Current;
            var bindings = settings is { IsEnabled: true, IsGlobalEnabled: true }
                ? settings.Bindings
                    .Where(binding => binding.IsGlobal && _service.IsActive(binding.Action))
                    .Select(binding => (Parsed: HotKeyGesture.TryParse(binding.Gesture, out var gesture), gesture, binding.Action))
                    .Where(binding => binding.Parsed)
                    .Select(binding => (binding.gesture, binding.Action))
                    .ToArray()
                : [];

            (HotKeyGesture Gesture, HotKeyAction Action)? anyOrder =
                bindings.Where(binding => HotKeysSettings.IsAnyOrder(binding.Action))
                    .Select(binding => ((HotKeyGesture, HotKeyAction)?)binding).FirstOrDefault();
            if (anyOrder != _anyOrderBinding)
            {
                StopListener();
                SetAnyOrder(anyOrder);
            }

            _bindings = bindings.Where(binding => !HotKeysSettings.IsAnyOrder(binding.Action)).ToArray();

            if (bindings.Length > 0 && _listener == null)
                _listener = CreateListener();
            else if (bindings.Length == 0 && _listener != null)
            {
                StopListener();
                LogStopped();
            }

            // Raises SettingsChanged again when it changes, and the nested update finds nothing to do
            _service.Backend = _listener?.Kind ?? GlobalHotKeysBackend.None;
        }
    }

    // The thread of the listener has ended once this returns, and the releases it would have heard never come
    private void StopListener()
    {
        _listener?.Dispose();
        _listener = null;
        _modifiersDown.Clear();
        foreach (var key in _held.Values.Distinct().ToList())
            ReleaseHeld(key);
    }

    private void SetAnyOrder((HotKeyGesture Gesture, HotKeyAction Action)? binding)
    {
        _shiftGrab?.Dispose();
        _shiftGrab = null;
        _anyOrder = null;
        _anyOrderBinding = binding;

        if (binding is not { Gesture: var gesture })
            return;

        if (OperatingSystem.IsLinux() && gesture.Modifiers == KeyModifiers.Shift)
            _shiftGrab = ShiftGrab.TryCreate();
        _anyOrder = new AnyOrderHotKey(gesture, _shiftGrab == null ? null : _shiftGrab.Set);
    }

    private IGlobalKeyListener? CreateListener()
    {
        IGlobalKeyListener? listener = null;
        try
        {
            if (OperatingSystem.IsLinux())
                listener = EvdevKeyListener.TryStart(OnKey) ?? (IGlobalKeyListener?)XInputKeyListener.TryStart(OnKey, OnModifierSync);
            else if (OperatingSystem.IsWindows())
                listener = WindowsKeyListener.TryStart(OnKey);
            else if (OperatingSystem.IsMacOS())
                listener = MacKeyListener.TryStart(OnKey);
        }
        catch (Exception exception)
        {
            LogStartFailed(exception);
        }

        if (listener == null)
            LogUnavailable();
        else
            LogStarted(listener.Kind);
        return listener;
    }

    private void OnKey(PhysicalKey key, bool isDown, bool isRepeat)
    {
        if (isDown && (isRepeat || key == PhysicalKey.None))
            return;

        // The modifiers held before the key; a modifier is a hot key of its own as well
        var modifiers = HeldModifiers();
        if (HotKeyGesture.IsModifier(key))
            OnModifierSync(key, isDown);

        if (_anyOrder?.OnKey(key, isDown, modifiers, HeldModifiers()) == true && _anyOrderBinding is { Action: var anyOrder })
            Dispatcher.UIThread.Post(() => _service.Raise(anyOrder));

        if (!isDown)
        {
            ReleaseHeld(key);
            return;
        }

        var pressed = HotKeyGesture.Of(modifiers, key);
        foreach (var (gesture, action) in _bindings)
        {
            if (gesture != pressed)
                continue;

            if (HotKeysSettings.IsHeld(action))
                _held[action] = key;
            Dispatcher.UIThread.Post(() => _service.Raise(action));
        }
    }

    private KeyModifiers HeldModifiers()
    {
        var modifiers = KeyModifiers.None;
        foreach (var modifier in _modifiersDown)
            modifiers |= HotKeyGesture.ModifierOf(modifier);
        return modifiers;
    }

    /// <summary>Ends the actions held by a key that was released.</summary>
    private void ReleaseHeld(PhysicalKey key)
    {
        foreach (var (action, heldKey) in _held.ToList())
        {
            if (heldKey != key)
                continue;

            _held.Remove(action);
            Dispatcher.UIThread.Post(() => _service.RaiseRelease(action));
        }
    }

    /// <summary>The state of a modifier as the system sees it, for a release that never came.</summary>
    private void OnModifierSync(PhysicalKey key, bool isDown)
    {
        if (isDown)
            _modifiersDown.Add(key);
        else
            _modifiersDown.Remove(key);
    }

    public void Dispose()
    {
        _service.SettingsChanged -= Update;
        lock (_lock)
        {
            StopListener();
            SetAnyOrder(null);
        }
    }

    [LoggerMessage(LogLevel.Information, "Hot keys are heard in other applications through {Backend}")]
    private partial void LogStarted(GlobalHotKeysBackend backend);

    [LoggerMessage(LogLevel.Information, "Hot keys are no longer heard in other applications")]
    private partial void LogStopped();

    [LoggerMessage(LogLevel.Warning, "No way to hear hot keys in other applications, they work only in the window")]
    private partial void LogUnavailable();

    [LoggerMessage(LogLevel.Warning, "Failed to start listening to the keyboard")]
    private partial void LogStartFailed(Exception exception);
}
