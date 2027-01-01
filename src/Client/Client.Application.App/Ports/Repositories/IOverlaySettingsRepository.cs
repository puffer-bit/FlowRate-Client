using Client.Core.Settings;

namespace Client.Application.Ports.Repositories;

public interface IOverlaySettingsRepository
{
    Task<OverlaySettings> GetAsync();
    Task SaveAsync(OverlaySettings settings);
}
