using Client.Core.Settings;

namespace Client.Application.Ports.Repositories;

public interface IAppearanceSettingsRepository
{
    /// <returns>The saved settings, or the defaults when nothing is saved.</returns>
    Task<AppearanceSettings> LoadAsync();

    Task SaveAsync(AppearanceSettings settings);
}
