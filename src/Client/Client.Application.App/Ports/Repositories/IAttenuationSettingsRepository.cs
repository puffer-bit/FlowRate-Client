using Client.Core.Settings;

namespace Client.Application.Ports.Repositories;

public interface IAttenuationSettingsRepository
{
    Task<AttenuationSettings> GetAsync();
    Task SaveAsync(AttenuationSettings settings);
}
