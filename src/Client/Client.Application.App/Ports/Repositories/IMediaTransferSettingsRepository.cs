using Client.Core.Settings;

namespace Client.Application.Ports.Repositories;

public interface IMediaTransferSettingsRepository
{
    Task<MediaTransferSettings> GetAsync();
    Task SaveAsync(MediaTransferSettings settings);
}
