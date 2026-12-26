using System;
using System.Runtime.InteropServices.JavaScript;
using System.Threading.Tasks;
using Client.Application.Ports;

namespace Client.Browser.Platform;

/// <summary>
/// Watches the network through the online and offline events of the page, see wwwroot/connectivity.js. The browser
/// does not tell when one network is replaced by another: the heartbeat of the connection finds that out.
/// </summary>
internal sealed partial class BrowserConnectivityMonitor : IConnectivityMonitor
{
    private const string ModuleName = "flowrate-connectivity";

    /// <summary>Where the module is, from the folder of dotnet.js.</summary>
    private const string ModuleUrl = "../connectivity.js";

    public BrowserConnectivityMonitor() => Watch(isOnline => Changed?.Invoke(isOnline));

    public static async Task LoadAsync() => await JSHost.ImportAsync(ModuleName, ModuleUrl);

    public bool IsNetworkAvailable => IsOnline();

    public event Action<bool>? Changed;

    [JSImport("isOnline", ModuleName)]
    private static partial bool IsOnline();

    [JSImport("watch", ModuleName)]
    private static partial void Watch([JSMarshalAs<JSType.Function<JSType.Boolean>>] Action<bool> changed);
}
