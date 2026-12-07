using System.Runtime.InteropServices.JavaScript;
using System.Threading.Tasks;
using Client.Browser.Platform.Storage;
using Client.Views.Common;

namespace Client.Browser.Platform;

/// <summary>
/// Restarting the application in the browser is loading the page again, once the data folder is written: the
/// write when the page is left may not end before it goes.
/// </summary>
internal sealed partial class BrowserHost : IDesktopHost
{
    public void Restart() => _ = FlushAndReloadAsync();

    public void RestartWithoutMedia() => _ = FlushAndReloadAsync();

    private static async Task FlushAndReloadAsync()
    {
        await BrowserStorage.FlushAsync();
        Reload();
    }

    [JSImport("globalThis.location.reload")]
    private static partial void Reload();
}
