using Client.Application.Ports.Repositories;
using Client.Core.Settings;

namespace Client.Application.Settings;

public sealed class HotKeysService : IHotKeysService
{
    private readonly IHotKeysSettingsRepository _repository;
    private readonly HashSet<HotKeyAction> _inactive = [HotKeyAction.ToggleOverlay];

    public HotKeysService(IHotKeysSettingsRepository repository)
    {
        _repository = repository;
    }

    public HotKeysSettings Current { get; private set; } = new();

    public GlobalHotKeysBackend Backend
    {
        get;
        set
        {
            if (field == value)
                return;

            field = value;
            SettingsChanged?.Invoke();
        }
    }

    public bool IsSuspended { get; set; }

    public event Action? SettingsChanged;
    public event Action<HotKeyAction>? Triggered;
    public event Action<HotKeyAction>? Released;

    public async Task ApplyAsync()
    {
        Current = await _repository.GetAsync();
        SettingsChanged?.Invoke();
    }

    public async Task SaveSettingsAsync(HotKeysSettings settings)
    {
        Current = settings;
        SettingsChanged?.Invoke();

        await _repository.SaveAsync(settings);
    }

    public bool IsHeardGlobally(HotKeyAction action) =>
        Client.Core.ApplicationRuntime.SupportsGlobalHotKeys
        && Backend != GlobalHotKeysBackend.None
        && Current is { IsEnabled: true, IsGlobalEnabled: true }
        && Current.Get(action).IsGlobal;

    public bool IsActive(HotKeyAction action) => !_inactive.Contains(action);

    public void SetActive(HotKeyAction action, bool isActive)
    {
        if (isActive ? _inactive.Remove(action) : _inactive.Add(action))
            SettingsChanged?.Invoke();
    }

    public void Raise(HotKeyAction action)
    {
        if (IsSuspended || !Current.IsEnabled || !IsActive(action) || Current.Get(action).Gesture == null)
            return;

        Triggered?.Invoke(action);
    }

    // A release always goes through: the press it ends may have come before the keys were turned off
    public void RaiseRelease(HotKeyAction action)
    {
        if (HotKeysSettings.IsHeld(action))
            Released?.Invoke(action);
    }
}
