using System;
using System.Runtime.InteropServices.JavaScript;
using System.Threading.Tasks;
using Client.Browser.Platform.Storage;
using Client.Services;
using Client.ViewModels.Main;
using Client.Views.Common;
using ReactiveUI.Primitives;

namespace Client.Browser.Platform;

/// <summary>
/// Restarting the application in the browser is loading the page again, once the data folder is written: the
/// write when the page is left may not end before it goes. The full screen of the content is the full screen of
/// the page, which the browser may refuse or leave by itself: wwwroot/fullscreen.js tells every change back.
/// </summary>
internal sealed partial class BrowserHost : IDesktopHost
{
    public const string FullScreenModule = "flowrate-fullscreen";

    /// <summary>Where the module is, from the folder of dotnet.js.</summary>
    private const string FullScreenModuleUrl = "../fullscreen.js";

    private MainWindowVM? _main;

    public static async Task LoadAsync() => await JSHost.ImportAsync(FullScreenModule, FullScreenModuleUrl);

    public bool? IsPageFullScreen { get; private set; } = false;

    public event Action? PageFullScreenChanged;

    /// <summary>Keeps the full screen of the content and the one of the page together.</summary>
    public void Attach(MainWindowVM main)
    {
        _main = main;
        IsPageFullScreen = IsActive();
        Watch(OnPageFullScreen);

        ObservableExtensions.Subscribe(main.WatchProperty(nameof(MainWindowVM.IsContentFullScreen), vm => vm.IsContentFullScreen),
            isFullScreen =>
            {
                if (isFullScreen == IsPageFullScreen)
                    return;

                if (isFullScreen)
                    Enter();
                else
                    Exit();
            });
    }

    // On the thread of the page, which is the UI thread
    private void OnPageFullScreen(bool isFullScreen)
    {
        if (IsPageFullScreen != isFullScreen)
        {
            IsPageFullScreen = isFullScreen;
            PageFullScreenChanged?.Invoke();
        }

        if (_main is { } main && main.IsContentFullScreen != isFullScreen)
            main.IsContentFullScreen = isFullScreen;
    }

    public void Restart() => _ = FlushAndReloadAsync();

    public void RestartWithoutMedia() => _ = FlushAndReloadAsync();

    private static async Task FlushAndReloadAsync()
    {
        await BrowserStorage.FlushAsync();
        Reload();
    }

    [JSImport("globalThis.location.reload")]
    private static partial void Reload();

    [JSImport("watch", FullScreenModule)]
    private static partial void Watch([JSMarshalAs<JSType.Function<JSType.Boolean>>] Action<bool> changed);

    [JSImport("isActive", FullScreenModule)]
    private static partial bool IsActive();

    [JSImport("enter", FullScreenModule)]
    private static partial void Enter();

    [JSImport("exit", FullScreenModule)]
    private static partial void Exit();
}
