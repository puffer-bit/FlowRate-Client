namespace Client.Core.Settings;

/// <summary>
/// User preferences of the Data and storage tab: what of the chats is kept on this device.
/// </summary>
public sealed class StorageSettings
{
    public static IReadOnlyList<int> ChatCacheMessageChoices { get; } = [500, 1000, 2000, 5000];
    // The files of the browser version are held in the memory of the page as well and all read at its start
    private static readonly IReadOnlyList<int> BrowserMediaCacheLimitChoices = [32, 64, 128, 256];
    private static readonly IReadOnlyList<int> DeviceMediaCacheLimitChoices = [128, 256, 512, 1024, 2048, 4096];

    public static IReadOnlyList<int> MediaCacheLimitChoices =>
        ApplicationRuntime.IsBrowser ? BrowserMediaCacheLimitChoices : DeviceMediaCacheLimitChoices;

    /// <summary>
    /// Messages are kept between runs, so a chat opens at once. Turned off, nothing of the chats
    /// is written to the device and what was kept is removed.
    /// </summary>
    public bool IsChatCacheEnabled { get; set; } = true;

    /// <summary>How many of the newest messages of each chat are kept.</summary>
    public int ChatCacheMessagesPerChat { get; set; } = 2000;

    /// <summary>How much space the images of messages may take, in megabytes.</summary>
    public int MediaCacheLimitMegabytes { get; set; } = ApplicationRuntime.IsBrowser ? 64 : 512;
}

/// <summary>What the kept chats take on this device.</summary>
/// <param name="ChatBytes">The size of the kept messages themselves, without what the database adds.</param>
/// <param name="Quota">The room of the platform for all the data, where it sets one: the browser.</param>
public readonly record struct StorageUsage(int ChatMessages, long ChatBytes, long MediaBytes, StorageQuota? Quota = null);

/// <summary>What the data of the application takes of the room the platform gives it.</summary>
/// <param name="IsPersistent">The platform keeps the data until the user clears it, not only while it has room.</param>
public readonly record struct StorageQuota(long UsedBytes, long TotalBytes, bool IsPersistent);
