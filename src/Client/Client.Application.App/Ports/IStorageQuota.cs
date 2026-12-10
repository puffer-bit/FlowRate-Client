using Client.Core.Settings;

namespace Client.Application.Ports;

/// <summary>
/// The room a platform gives the data of the application, where it sets one: the quota of the browser. A platform
/// without one registers none.
/// </summary>
public interface IStorageQuota
{
    /// <summary>Null when the platform does not tell.</summary>
    Task<StorageQuota?> GetAsync();
}
