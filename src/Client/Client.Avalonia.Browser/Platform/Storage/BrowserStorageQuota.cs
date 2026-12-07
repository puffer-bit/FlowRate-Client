using System.Text.Json;
using System.Threading.Tasks;
using Client.Application.Ports;
using Client.Core.Settings;

namespace Client.Browser.Platform.Storage;

/// <summary>The room the browser gives the site, see <see cref="BrowserStorage.EstimateAsync"/>.</summary>
internal sealed class BrowserStorageQuota : IStorageQuota
{
    public async Task<StorageQuota?> GetAsync()
    {
        if (await BrowserStorage.EstimateAsync() is not { } json)
            return null;

        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        // Numbers of JavaScript: doubles, whole ones here
        return new StorageQuota((long)root.GetProperty("usage").GetDouble(), (long)root.GetProperty("quota").GetDouble(),
            root.GetProperty("persisted").GetBoolean());
    }
}
