using Client.Application.Ports.Repositories;
using Client.Core.Settings;

namespace Client.Application.Settings;

public sealed class AppearanceService : IAppearanceService
{
    private readonly IAppearanceSettingsRepository _repository;
    private readonly Lazy<Task<AppearanceSettings>> _loading;
    private readonly Lock _lock = new();
    private readonly SemaphoreSlim _saving = new(1, 1);

    // Bumped by every change; a save that finds a newer one pending leaves the write to it
    private long _version;

    public AppearanceSettings Current { get; private set; } = new();

    public event Action<AppearanceSettings, AppearanceSettings>? Changed;

    public AppearanceService(IAppearanceSettingsRepository repository)
    {
        _repository = repository;
        _loading = new Lazy<Task<AppearanceSettings>>(LoadAsync);
    }

    public Task<AppearanceSettings> GetAsync() => _loading.Value;

    private async Task<AppearanceSettings> LoadAsync()
    {
        var settings = await _repository.LoadAsync();
        lock (_lock)
        {
            // A change made before the first read wins over what was saved
            if (_version == 0)
                Current = settings;
            return Current;
        }
    }

    public async Task UpdateAsync(Func<AppearanceSettings, AppearanceSettings> change)
    {
        await GetAsync();

        AppearanceSettings old, updated;
        long version;
        lock (_lock)
        {
            old = Current;
            updated = change(old);
            if (updated == old)
                return;
            Current = updated;
            version = ++_version;
        }

        Changed?.Invoke(old, updated);

        await _saving.WaitAsync();
        try
        {
            AppearanceSettings toSave;
            lock (_lock)
            {
                // A later change is saved by its own call, with this one in it
                if (version != _version)
                    return;
                toSave = Current;
            }
            await _repository.SaveAsync(toSave);
        }
        finally
        {
            _saving.Release();
        }
    }
}
