using Client.Application.Ports.Repositories;
using Client.Core.Settings;

namespace Client.Application.Settings;

public sealed class OverlaySettingsService(IOverlaySettingsRepository repository) : IOverlaySettingsService
{
    private readonly SemaphoreSlim _saving = new(1);

    public OverlaySettings Current { get; private set; } = new();

    public event Action? SettingsChanged;

    public async Task ApplyAsync()
    {
        Current = await repository.GetAsync();
        SettingsChanged?.Invoke();
    }

    public async Task SaveSettingsAsync(OverlaySettings settings)
    {
        Current = settings;
        SettingsChanged?.Invoke();

        await _saving.WaitAsync();
        try
        {
            // The size changes many times while its slider is moved: whoever is last writes what is in effect by then
            await repository.SaveAsync(Current);
        }
        finally
        {
            _saving.Release();
        }
    }
}
