using Client.Application.Attenuation;
using Client.Application.Chat;
using Client.Application.Connectivity;
using Client.Application.Coordinator.Users;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Client.Application.Ports;
using Client.Application.Coordinator;
using Client.Application.Push;
using Client.Application.Sessions.Hybrid;
using Client.Application.Settings;
using Client.Application.Sounds;
using Client.Application.Tasks;
using Client.Application.Updates;

namespace Client.Application;

public static class DependencyInjection
{
    /// <param name="dataDirectory">Where the files of the user are kept: the data folder of the platform.</param>
    public static IServiceCollection AddApplication(this IServiceCollection services, string dataDirectory)
    {
        services.AddSingleton<IBehaviorService, BehaviorService>();
        services.AddSingleton<IAudioService, AudioService>();
        services.AddSingleton<IAccountingService, AccountingService>();
        services.AddSingleton<IAppearanceService, AppearanceService>();
        services.AddSingleton<IHotKeysService, HotKeysService>();
        services.AddSingleton<IOverlaySettingsService, OverlaySettingsService>();
        services.AddSingleton<IPlatformSpecificService, PlatformSpecificService>();
        services.AddSingleton<IStorageService, StorageService>();
        services.AddSingleton<IVideoService, VideoService>();
        services.AddSingleton<IMediaTransferService, MediaTransferService>();
        services.AddSingleton<IDatabaseSecurityService, DatabaseSecurityService>();

        // A platform with a keyring registers its own after this one
        services.AddSingleton<ISecureStorage, NoSecureStorage>();
        services.AddSingleton<ISecretVault, Security.SecretVault>();
        // A platform with a hardware key store registers its own after this one
        services.AddSingleton<IDeviceKeyStore, Security.VaultDeviceKeyStore>();

        // A platform that updates the application itself registers its updater after this one
        if (Client.Core.ApplicationRuntime.SupportsUpdates)
            services.AddSingleton<IAppUpdater, NoAppUpdater>();

        // A platform that writes the statistics of the media somewhere registers its records after this one
        services.AddSingleton<IMediaPerfRecords>(NoMediaPerfRecords.Instance);

        // A platform with a network service of its own registers its monitor after this one
        services.AddSingleton<IConnectivityMonitor, SystemConnectivityMonitor>();

        services.AddSingleton<RememberedUsersRecorder>();
        services.AddSingleton<SavedAccountsRecorder>();
        services.AddSingleton<DeletedAccountCleaner>();
        services.AddSingleton<Sync.IAccountBackupService, Sync.AccountBackupService>();
        services.AddSingleton<PushRegistration>();
        services.AddTransient<PushReplies>();
        services.AddSingleton<IPeerPlaybackService, PeerPlaybackService>();
        services.AddSingleton<ITaskTracker, TaskTracker>();
        services.AddSingleton<IVoiceActivityService, VoiceActivityService>();
        services.AddSingleton<IAttenuationController>(provider =>
            new AttenuationController(provider.GetRequiredService<IVoiceActivityService>()));
        services.AddSingleton<IScreenWatchService, ScreenWatchService>();
        services.AddSingleton<ICoordinatorFactory, CoordinatorFactory>();
        services.AddSingleton<IChatCacheStore, ChatCacheStore>();
        services.AddSingleton<IChatMediaUploader, ChatMediaUploader>();
        services.AddSingleton<AttenuatedPeerPlayback>(provider => new AttenuatedPeerPlayback(
            provider.GetRequiredService<IPeerPlaybackService>(), provider.GetRequiredService<IAttenuationController>()));
        // Only the sessions hear the screen sound made quieter; the settings pages keep the stored values
        services.AddSingleton<IHybridSessionFactory>(provider => new HybridSessionFactory(
            provider.GetRequiredService<IWebRTCTransportFactory>(), provider.GetRequiredService<AttenuatedPeerPlayback>(),
            provider.GetRequiredService<IVoiceActivityService>(), provider.GetRequiredService<IScreenWatchService>(),
            provider.GetRequiredService<ILogger<HybridSession>>(), provider.GetRequiredService<ILogger<MediaPerfJournal>>(),
            provider.GetRequiredService<IMediaPerfRecords>(), provider.GetService<IMediaCapabilities>()));
        services.AddSingleton<ISoundPackCatalog>(new DirectorySoundPackCatalog(
            Path.Combine(dataDirectory, DirectorySoundPackCatalog.FolderName)));
        services.AddSingleton<ISoundService, SoundService>();
        // The platform registers an IAppAudioMixer where the other applications can be made quieter
        services.AddSingleton(provider => new SystemAudioAttenuator(provider.GetService<IAppAudioMixer>(),
            new AttenuationJournal(Path.Combine(dataDirectory, "attenuation-journal.txt")),
            provider.GetRequiredService<ILogger<SystemAudioAttenuator>>()));
        services.AddSingleton<IAttenuationService, AttenuationService>();

        return services;
    }
}
