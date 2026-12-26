using System.Threading.Tasks;
using Avalonia;
using Avalonia.Browser;
using Client.Avalonia.Icons;
using Client.Core.Media;
using Client.Tools.Logging;
using ReactiveUI.Avalonia;
using Serilog;

namespace Client.Browser;

internal sealed class Program
{
    private static async Task Main(string[] args)
    {
        // Logs go to the console of the browser; there are no log files
        Log.Logger = ClientLogging.CreateSerilogLogger(new LoggingOptions { WriteToFiles = false, UseConsoleColors = false });

        // Host-only mode: browser capabilities are independent of desktop launch overrides.
        Client.Core.ApplicationRuntime.Configure(["--browser"]);
        MediaRuntime.Configure([]);
        // Browser .NET has neither ECDsa nor AesGcm: BouncyCastle stands in for both
        Client.Application.Security.EcdsaKeys.Factory = () => new Platform.BouncyCastleECDsa();
        Client.Application.Security.AesGcmCiphers.Factory = (key, tagLength) => new Platform.BouncyCastleAesGcm(key, tagLength);

        // The data folder main.js mounted over IndexedDB and the keyring of the page, see Platform/Storage
        await Platform.Storage.BrowserStorage.LoadAsync();
        await Platform.Storage.BrowserSecureStorage.LoadAsync();
        await Platform.BrowserLanguageService.LoadAsync();
        // The full screen of the page, which the content asks for, see Platform/BrowserHost
        await Platform.BrowserHost.LoadAsync();
        // The online and offline events, for the reconnects
        await Platform.BrowserConnectivityMonitor.LoadAsync();

        // The audio of the page, then the peer connection of the voice that takes it, see Platform/Audio and
        // Platform/Media
        await Platform.Audio.BrowserAudio.LoadAsync();
        // The screen we show, whose tracks peer.js takes
        await Platform.Media.BrowserCapture.LoadAsync();
        await Platform.Media.BrowserMediaPeer.LoadModuleAsync();
        // Which codecs the browser decodes and encodes, for what can be watched and shown
        await Platform.Media.BrowserVideo.LoadAsync();

        TakeLinks(args);

        await BuildAvaloniaApp().StartBrowserAppAsync("out");
    }

    /// <summary>
    /// The links main.js found on the site: --link, the one after the # of the address, opened as a link the system
    /// hands over; --server-link, the server the site belongs to, offered when no server is saved.
    /// </summary>
    private static void TakeLinks(string[] args)
    {
        for (var i = 0; i + 1 < args.Length; i += 2)
        {
            switch (args[i])
            {
                case "--link":
                    Client.Services.IncomingLinks.Post(args[i + 1]);
                    break;
                case "--server-link":
                    Client.Services.IncomingLinks.PostSiteServer(args[i + 1]);
                    break;
            }
        }
    }

    public static AppBuilder BuildAvaloniaApp()
        => AppBuilder.Configure<App>()
            .WithAppFonts()
            .UseReactiveUI(_ => { });
}
