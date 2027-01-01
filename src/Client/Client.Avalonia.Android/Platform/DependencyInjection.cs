using Client.Application.Ports;
using Client.Droid.Platform.Firebase;
using Client.Droid.Platform.Media;
using Client.Droid.Platform.Media.WebRTC;
using Client.Droid.Platform.Network;
using Client.ViewModels.Main;
using Microsoft.Extensions.DependencyInjection;

namespace Client.Droid.Platform;

internal static class DependencyInjection
{
    /// <summary>
    /// What the desktop gets from Client.GStreamer and Client.OpenAL, as far as loading the application
    /// and the settings of the sounds need it. The ports of voice, screen sharing and the settings dialog
    /// are not registered: nothing on Android opens them yet. Voice and the camera go over libwebrtc, see
    /// <see cref="Media.WebRTC.AndroidMediaPeer"/> and <see cref="Media.WebRTC.AndroidCameraCapture"/>.
    /// </summary>
    public static IServiceCollection AddAndroidPlatform(this IServiceCollection services)
    {
        services.AddSingleton<IScreenAwakeService, AndroidScreenAwakeService>();
        services.AddSingleton<IMediaRuntimeLoader, NoMediaRuntimeLoader>();
        services.AddSingleton<IAudioPlayerService, SilentAudioPlayerService>();
        services.AddSingleton<Client.Services.ChatMediaPlayback>();
        services.AddSingleton<ChatAudioSession>();
        services.AddSingleton<ChatVideoSession>();
        // The players of the views know the sessions by their interfaces
        services.AddSingleton<Client.Services.IChatAudioSession>(provider => provider.GetRequiredService<ChatAudioSession>());
        services.AddSingleton<Client.Services.IChatVideoSession>(provider => provider.GetRequiredService<ChatVideoSession>());
        services.AddSingleton<ISoundPlayer, AndroidSoundPlayer>();
        services.AddSingleton<IAudioDeviceProvider, NoAudioDeviceProvider>();
        services.AddSingleton<IMicrophoneTester, NoMicrophoneTester>();
        services.AddSingleton<IWebRTCTransportFactory, AndroidWebRTCTransportFactory>();
        services.AddSingleton<ILibWebRTCLoader, AndroidLibWebRTCLoader>();
        services.AddSingleton<INativeLog, AndroidWebRTCNativeLog>();
        services.AddSingleton<IMediaCapabilities, AndroidMediaCapabilities>();
        services.AddSingleton<ICameraDeviceProvider, AndroidCameraDeviceProvider>();
        services.AddSingleton<IPushTokenProvider, FirebasePushTokenProvider>();

        // Secrets and device keys stay in the Android Keystore
        services.AddSingleton<ISecureStorage, Security.AndroidKeystoreSecureStorage>();
        services.AddSingleton<IDeviceKeyStore, Security.AndroidKeystoreDeviceKeyStore>();

        // Replaces the one of the runtime, which is not told about the networks of the device here
        services.AddSingleton<IConnectivityMonitor, AndroidConnectivityMonitor>();

        services.AddSingleton(new StartupOptions(
            ShowsDevelopmentWarning: !InstallSource.IsGooglePlay(global::Android.App.Application.Context)));

        return services;
    }
}
