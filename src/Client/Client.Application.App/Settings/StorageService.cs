using Client.Application.Chat;
using Client.Application.Ports;
using Client.Application.Ports.Repositories;
using Client.Core.Settings;

namespace Client.Application.Settings;

public sealed class StorageService : IStorageService
{
    private const long Megabyte = 1024 * 1024;

    private readonly IStorageSettingsRepository _settings;
    private readonly IChatCacheRepository _chatCache;
    private readonly IChatCacheStore _chatCaches;
    private readonly IMediaCache _mediaCache;
    private readonly IStorageQuota? _quota;

    /// <param name="quota">The room of the platform for all the data; only a platform that sets one has it.</param>
    public StorageService(IStorageSettingsRepository settings, IChatCacheRepository chatCache,
        IChatCacheStore chatCaches, IMediaCache mediaCache, IStorageQuota? quota = null)
    {
        _quota = quota;
        _settings = settings;
        _chatCache = chatCache;
        _chatCaches = chatCaches;
        _mediaCache = mediaCache;
    }

    public async Task ApplyAsync() => Apply(await _settings.GetAsync());

    public Task<StorageSettings> GetSettingsAsync() => _settings.GetAsync();

    public async Task SaveSettingsAsync(StorageSettings settings)
    {
        await _settings.SaveAsync(settings);
        Apply(settings);

        // Messages the user does not want kept do not stay on the device
        if (!settings.IsChatCacheEnabled)
            await _chatCache.RemoveAllAsync();
    }

    public async Task<StorageUsage> GetUsageAsync()
    {
        var (messages, bytes) = await _chatCache.GetUsageAsync();
        var quota = _quota != null ? await _quota.GetAsync() : null;
        return new StorageUsage(messages, bytes, await _mediaCache.GetSizeAsync(), quota);
    }

    public Task ClearChatCacheAsync() => _chatCache.RemoveAllAsync();

    public Task ClearMediaCacheAsync() => _mediaCache.ClearAsync();

    private void Apply(StorageSettings settings)
    {
        _chatCaches.IsEnabled = settings.IsChatCacheEnabled;
        _chatCache.MaxMessages = settings.ChatCacheMessagesPerChat;
        // Not above the largest choice of this platform, as the browser has less room than a device
        _mediaCache.SizeLimit = Math.Min(settings.MediaCacheLimitMegabytes, StorageSettings.MediaCacheLimitChoices[^1])
            * Megabyte;
    }
}
