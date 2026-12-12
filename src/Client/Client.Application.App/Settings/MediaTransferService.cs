using Client.Application.Ports.Repositories;
using Client.Core.Settings;

namespace Client.Application.Settings;

public sealed class MediaTransferService(IMediaTransferSettingsRepository settings) : IMediaTransferService
{
    public async Task ApplyAsync() => MediaTransferSettings.Apply(await settings.GetAsync());

    public async Task SaveSettingsAsync(MediaTransferSettings value)
    {
        await settings.SaveAsync(value.Normalize());
        MediaTransferSettings.Apply(value);
    }
}
