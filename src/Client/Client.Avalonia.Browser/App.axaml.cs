using System;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using Client.Application.Settings;
using Client.Api;
using Client.Application;
using Client.Application.Sounds;
using Client.Browser.Platform;
using Client.Infrastructure;
using Client.Platform;
using Client.Services;
using Client.Tools.AppInfo;
using Client.Tools.Logging;
using Client.ViewModels.Main;
using Client.Views.Common;
using Client.Views.Dialogs;
using Client.Views.Main;
using Client.Views.Shared.Common;
using Client.Views.Shared.Dialogs;
using Microsoft.Extensions.DependencyInjection;
using Serilog;

namespace Client.Browser;

public sealed partial class App : global::Avalonia.Application
{
    // Mounted over IndexedDB by wwwroot/storage.js before the application starts: kept between reloads
    private const string DataDirectory = "/flowrate";

    public override void Initialize()
    {
        // The language of the system until the database tells the saved one; not kept for the page, see
        // Platform/BrowserLanguageService
        new LanguageService().Apply(null);

        AvaloniaXamlLoader.Load(this);
        ApplicationFontResources.Initialize(this);
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is ISingleViewApplicationLifetime singleView)
        {
            var services = InitDependencies()
                .AddClientLogging(Log.Logger)
                .BuildServiceProvider();

            // What the views created by markup take from the application
            ViewServices.Provider = services;
            DialogPresenter.Current = new WindowDialogPresenter();
            var host = new BrowserHost();
            DesktopHost.Current = host;

            // The page is the main view, as the window is on the desktop
            // One model for the view and the host: it is made anew on every request
            var main = services.GetRequiredService<MainWindowVM>();
            var mainView = new MainView
            {
                DataContext = main,
                Sounds = services.GetRequiredService<ISoundService>()
            };
            singleView.MainView = mainView;
            host.Attach(main);

            Dispatcher.UIThread.Post(async () =>
            {
                try
                {
                    await mainView.InitializeBeforeShowAsync(() => { });
                }
                catch (Exception exception)
                {
                    Log.Fatal(exception, "Application initialization failed");
                }
            });
        }

        base.OnFrameworkInitializationCompleted();
    }

    private static ServiceCollection InitDependencies()
    {
        var services = new ServiceCollection();

        services
            .AddApplication(DataDirectory)
            .AddApi(new ClientInfo("Browser", DevicePlatform.Name, AppInformation.GetClientVersion(),
                Environment.OSVersion.VersionString, "wasm"))
            .AddInfrastructure(DataDirectory)
            .AddBrowserPlatform();

        services.AddViewModels();
        // Over the one of AddViewModels: the usual data folder is not kept between reloads here
        services.AddSingleton(new StartupMarks(DataDirectory));
        // Over the one of AddViewModels: the screens of the page speak the language of the application too
        services.AddSingleton<ILanguageService, Platform.BrowserLanguageService>();

        return services;
    }
}
