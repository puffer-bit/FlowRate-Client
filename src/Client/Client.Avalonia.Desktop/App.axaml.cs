using System;
using System.Collections.Specialized;
using System.Linq;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using Client.Api;
using Client.Application;
using Client.GStreamer.Loader;
using Client.Infrastructure;
using Client.LibWebRTC;
using Client.OpenAL;
using Client.Platform;
using Client.Services;
using Client.Services.HotKeys;
using Client.Services.Keyring;
using Client.Services.Platform;
using Client.Services.Chat;
using Client.Services.ScreenCast;
using Client.Services.Tray;
using Client.Services.Updates;
using Client.Application.Ports;
using Client.Tools.Logging;
using Client.Tools.AppInfo;
using Client.Views.Common;
using Client.Views.Shared.Common;
using Microsoft.Extensions.DependencyInjection;
using Client.Application.Settings;
using Client.Application.Sounds;
using Microsoft.Extensions.Logging;
using Serilog;
using Client.ViewModels.Main;
using Client.ViewModels.Notifications;
using MainWindow = Client.Views.Main.MainWindow;

namespace Client;

public sealed partial class App : global::Avalonia.Application
{
    public static IServiceProvider? Services { get; private set; }

    private TrayService? _trayService;
    private MemoryTrimmer? _memoryTrimmer;
    
    public override void Initialize()
    {
        global::Client.Avalonia.Styles.Animation.FlyoutMotion.Initialize();

        // The saved language is applied after the database is unlocked, before the window is shown.
        new LanguageService().Apply(null);

        AvaloniaXamlLoader.Load(this);
        ApplicationFontResources.Initialize(this);
        Views.Common.DesktopImagePreview.Initialize();
    }

    public override void OnFrameworkInitializationCompleted()
    {
        // Program.Main has created the logger already, so every service gets a working one from the start
        Services = InitDependencies()
            .AddClientLogging(Log.Logger)
            .BuildServiceProvider();

        // What the views created by markup take from the application
        ViewServices.Provider = Services;
        Client.Views.Shared.Dialogs.DialogPresenter.Current = new Client.Views.Overlay.OverlayDialogPresenter();
        DesktopHost.Current = new ProgramHost();

        // macOS hands flowrate:// links to the running application as an activation, also the one it starts with
        if (TryGetFeature(typeof(IActivatableLifetime)) is IActivatableLifetime activatable)
            activatable.Activated += (_, e) =>
            {
                if (e is ProtocolActivatedEventArgs { Uri: { } uri })
                    IncomingLinks.Post(uri.OriginalString);
            };
        
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            // Subscribe before startup applies the saved window chrome.
            ExperimentalFeatures.Changed += () => WindowChrome.Apply(ExperimentalFeatures.UseCustomTitleBar);

            MacDockIcon.Apply();

            var mainWindow = new MainWindow
            {
                DataContext = Services.GetRequiredService<MainWindowVM>(),
                Sounds = Services.GetRequiredService<ISoundService>(),
            };
            PlayErrorNotifications(Services.GetRequiredService<INotificationService>(),
                Services.GetRequiredService<ISoundService>());

            // Before the settings are read: the keys follow them once they are
            var hotKeys = Services.GetRequiredService<IHotKeysService>();
            WindowHotKeys.Attach(mainWindow, hotKeys);
            var globalHotKeys = new GlobalHotKeys(hotKeys, Services.GetRequiredService<ILogger<GlobalHotKeys>>());
            if (!LaunchOptions.Current.SafeMode)
                globalHotKeys.Start();

            var overlay = new Client.Views.Overlay.OverlayHost(mainWindow, (MainWindowVM)mainWindow.DataContext!,
                Services.GetRequiredService<IOverlaySettingsService>(), hotKeys,
                Services.GetRequiredService<INotificationService>(), () => _trayService?.ShowWindow(),
                Services.GetRequiredService<ILogger<Client.Views.Overlay.OverlayHost>>());
            if (!LaunchOptions.Current.SafeMode)
                overlay.Start();

            desktop.Exit += (_, _) =>
            {
                // First: the server takes the user out of the calls as soon as the socket is closed
                ((MainWindowVM)mainWindow.DataContext!).DisconnectOnExit(TimeSpan.FromSeconds(1));
                Services.GetRequiredService<IScreenAwakeService>().Dispose();
                Services.GetRequiredService<AutoIdleService>().Dispose();
                Services.GetRequiredService<DesktopUserIdleProvider>().Dispose();
                overlay.Dispose();
                globalHotKeys.Dispose();
                Services.GetRequiredService<ChatAudioSession>().Dispose();
                Services.GetRequiredService<ChatVideoSession>().Dispose();
                // Gives back the volumes of the other applications
                Services.GetRequiredService<Client.Application.Attenuation.SystemAudioAttenuator>().Dispose();
                _trayService?.Dispose();
                _memoryTrimmer?.Dispose();
            };

            // Leave MainWindow unset while the lifetime starts, otherwise Avalonia shows it before
            // the database has supplied the theme, custom colors, scale and window decorations.
            Dispatcher.UIThread.Post(async () =>
            {
                try
                {
                    await mainWindow.InitializeBeforeShowAsync(() =>
                    {
                        desktop.MainWindow = mainWindow;
                        if (!mainWindow.IsVisible)
                            mainWindow.Show();
                        _trayService ??= new TrayService(desktop, mainWindow,
                            Services.GetRequiredService<IBehaviorService>(),
                            Services.GetRequiredService<ILogger<TrayService>>());
                        _memoryTrimmer ??= new MemoryTrimmer(mainWindow, (MainWindowVM)mainWindow.DataContext!,
                            Services.GetRequiredService<ChatVideoSession>());
                    });
                    // Prompts during unlock must stay visible; minimize only once initialization completes.
                    if (LaunchOptions.Current.Minimized)
                        _trayService?.HideToTray();
                    // Requests received during startup are replayed once initialization has finished.
                    Program.Instance?.SetActivationHandler(() => Dispatcher.UIThread.Post(() =>
                        _trayService?.ShowWindow()));
                }
                catch (Exception exception)
                {
                    Log.Fatal(exception, "Application initialization failed");
                    desktop.Shutdown(-1);
                }
            });
        }

        base.OnFrameworkInitializationCompleted();
    }

    // An error or a warning in the corner of the window is heard as well as seen, unless the notifications are silenced
    private static void PlayErrorNotifications(INotificationService notifications, ISoundService sounds)
    {
        ((INotifyCollectionChanged)notifications.Notifications).CollectionChanged += (_, e) =>
        {
            if (notifications.IsSoundMuted || e.NewItems is null)
                return;

            var toasts = e.NewItems.OfType<ToastVM>().ToList();
            if (toasts.Any(toast => toast.IsError))
                sounds.Play(SoundEvent.Error);
            else if (toasts.Any(toast => toast.IsWarning))
                sounds.Play(SoundEvent.Warning);
        };
    }

    private ServiceCollection InitDependencies()
    {
        var services = new ServiceCollection();

        services
            .AddApplication(AppDirectories.Data)
            .AddApi(new ClientInfo(DeviceInformation.Name, DevicePlatform.Name, AppInformation.GetClientVersion(),
                DevicePlatform.OsVersion, DevicePlatform.Architecture))
            .AddInfrastructure()
            .AddScreenCast()
            .AddGStreamer()
            .AddLibWebRTC()
            .AddOpenAL();

        services.AddSingleton<Client.Services.ChatMediaPlayback>();
        services.AddSingleton<IScreenAwakeService, DesktopScreenAwakeService>();
        services.AddSingleton<DesktopUserIdleProvider>();
        services.AddSingleton<IUserIdleProvider>(provider => provider.GetRequiredService<DesktopUserIdleProvider>());
        services.AddSingleton<AutoIdleService>();
        if (OperatingSystem.IsMacOS())
            services.AddSingleton<IProcessActivityService, MacProcessActivityService>();
        // The other applications made quieter while someone speaks; macOS has no way to change their volume
        if (OperatingSystem.IsWindows())
            services.AddSingleton<Client.Application.Ports.IAppAudioMixer, WindowsAppAudioMixer>();
        else if (OperatingSystem.IsLinux())
            // Null without a sound server, which leaves the other applications alone
            services.AddSingleton<Client.Application.Ports.IAppAudioMixer>(_ =>
                (OperatingSystem.IsLinux() ? LinuxAppAudioMixer.TryCreate() : null)!);
        services.AddSingleton<ChatAudioSession>();
        services.AddSingleton<ChatVideoSession>();
        // The players of the views know the sessions by their interfaces
        services.AddSingleton<IChatAudioSession>(provider => provider.GetRequiredService<ChatAudioSession>());
        services.AddSingleton<IChatVideoSession>(provider => provider.GetRequiredService<ChatVideoSession>());

        // Over the one of AddApplication, which does nothing
        if (!LaunchOptions.Current.DisableUpdates)
            services.AddSingleton<IAppUpdater, VelopackUpdater>();

        // Over the one of AddApplication, which has no keyring
        if (OperatingSystem.IsLinux())
            services.AddSingleton<ISecureStorage, SecretServiceStorage>();
        else if (OperatingSystem.IsWindows())
        {
            services.AddSingleton<ISecureStorage, DpapiStorage>();
            // Device keys in the TPM where there is one
            services.AddSingleton<IDeviceKeyStore, TpmDeviceKeyStore>();
        }
        else if (OperatingSystem.IsMacOS())
            services.AddSingleton<ISecureStorage, KeychainStorage>();

        services.AddViewModels();

        return services;
    }
}
