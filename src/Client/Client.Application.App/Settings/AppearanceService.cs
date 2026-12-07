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

    // The loading task keeps what was read at the start; the changes made since then are in Current
    public async Task<AppearanceSettings> GetAsync()
    {
        await _loading.Value;
        lock (_lock)
            return Current;
    }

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
            // The database driver writes synchronously behind its async methods: off the UI thread, so a theme
            // or a color being dragged is shown without waiting for the disk. Steps of a drag that come while
            // a write is under way are left to the last of them, see the version above
            await Task.Run(() => _repository.SaveAsync(toSave));
        }
        finally
        {
            _saving.Release();
        }
    }
}
