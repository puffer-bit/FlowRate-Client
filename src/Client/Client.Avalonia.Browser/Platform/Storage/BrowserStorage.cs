using System.Runtime.InteropServices.JavaScript;
using System.Threading.Tasks;

namespace Client.Browser.Platform.Storage;

/// <summary>
/// The imports of wwwroot/storage.js: the data folder that main.js mounted over IndexedDB before the application
/// started. The module is the one main.js loaded, so it knows the mount.
/// </summary>
internal static partial class BrowserStorage
{
    public const string ModuleName = "flowrate-storage";

    /// <summary>Where the module is, from the folder of dotnet.js.</summary>
    public const string ModuleUrl = "../storage.js";

    public static async Task LoadAsync() => await JSHost.ImportAsync(ModuleName, ModuleUrl);

    /// <summary>Writes what changed in the data folder to IndexedDB now, as before a reload.</summary>
    [JSImport("flush", ModuleName)]
    public static partial Task FlushAsync();

    /// <summary>What the data of the site takes and may take, as JSON; null where the browser does not tell.</summary>
    [JSImport("estimate", ModuleName)]
    public static partial Task<string?> EstimateAsync();
}
