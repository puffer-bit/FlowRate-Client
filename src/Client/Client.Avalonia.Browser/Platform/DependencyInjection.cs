using Client.Application.Ports;
using Client.Browser.Platform.Audio;
using Client.Browser.Platform.Media;
using Client.Browser.Platform.Storage;
using Microsoft.Extensions.DependencyInjection;

namespace Client.Browser.Platform;

internal static class DependencyInjection
{
    public static IServiceCollection AddBrowserPlatform(this IServiceCollection services)
    {
        services.AddSingleton<IMediaRuntimeLoader, NoMediaRuntimeLoader>();
        services.AddSingleton<ILibWebRTCLoader, BrowserLibWebRTCLoader>();
        services.AddSingleton<IWebRTCTransportFactory, BrowserWebRTCTransportFactory>();
        services.AddSingleton<IMediaCapabilities, BrowserMediaCapabilities>();
        services.AddSingleton<IAudioDeviceProvider, BrowserAudioDeviceProvider>();
        services.AddSingleton<IAudioPlayerService, SilentAudioPlayerService>();
        services.AddSingleton<ISoundPlayer, BrowserSoundPlayer>();
        services.AddSingleton<IMicrophoneTester, BrowserMicrophoneTester>();

        // The screen is picked in the dialog of the browser, as in the one of a portal
        services.AddSingleton<System.Func<IScreenCastClient>>(_ => () => new BrowserScreenCast());
        // The cameras getUserMedia opens, sent as the screen is
        services.AddSingleton<ICameraDeviceProvider, BrowserCameraDeviceProvider>();

        services.AddSingleton<Client.Services.ChatMediaPlayback>();
        services.AddSingleton<NoChatMediaSession>();
        services.AddSingleton<Client.Services.IChatAudioSession>(provider => provider.GetRequiredService<NoChatMediaSession>());
        services.AddSingleton<Client.Services.IChatVideoSession>(provider => provider.GetRequiredService<NoChatMediaSession>());

        // Over the ones of AddApplication: the keyring of the page and the quota of the browser
        services.AddSingleton<ISecureStorage, BrowserSecureStorage>();
        services.AddSingleton<IStorageQuota, BrowserStorageQuota>();

        // Over the one of AddApplication: NetworkChange is not in the browser
        services.AddSingleton<IConnectivityMonitor, BrowserConnectivityMonitor>();

        return services;
    }
}
