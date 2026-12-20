using System;
using System.Globalization;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Client.Api;
using Client.Application;
using Client.Avalonia.Localization;
using Client.Avalonia.Styles.ScrollBars;
using Client.Droid.Platform;
using Client.Mobile.Platform;
using Client.Mobile.Views.Main;
using Client.Infrastructure;
using Client.Platform;
using Client.Services;
using Client.Tools.AppInfo;
using Client.Tools.Logging;
using Client.Views.Shared.Common;
using Client.Views.Shared.Dialogs;
using Client.ViewModels.Main;
using Microsoft.Extensions.DependencyInjection;
using Serilog;

namespace Client.Droid;

public sealed partial class App : global::Avalonia.Application
{
    internal static IServiceProvider? Services { get; private set; }

    public override void Initialize()
    {
        Strings.SetLanguage(CultureInfo.CurrentUICulture.Name);

        AvaloniaXamlLoader.Load(this);
        ScrollingClass.Install();
        ApplicationFontResources.Initialize(this);
    }

    public override void OnFrameworkInitializationCompleted()
    {
        // Android has no windows: the application shows one root view
        if (ApplicationLifetime is ISingleViewApplicationLifetime singleView)
        {
            var services = InitDependencies()
                .AddClientLogging(Log.Logger)
                .BuildServiceProvider();

            Services = services;

            // What the shared views take from the application and the phone
            ViewServices.Provider = services;
            MobilePlatform.Current = new AndroidMobilePlatform();

            var viewModel = services.GetRequiredService<MainWindowVM>();
            var mainView = new MainView(viewModel, services);
            DialogPresenter.Current = mainView.Dialogs;
            _ = new AndroidMainViewIntegration(mainView, viewModel, services);
            singleView.MainView = mainView;
        }

        base.OnFrameworkInitializationCompleted();
    }

    private static ServiceCollection InitDependencies()
    {
        var services = new ServiceCollection();

        services
            // The place of the executable is read-only on Android; this is the data directory of the application
            .AddApplication(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData))
            .AddApi(new ClientInfo(DeviceInformation.Name, DevicePlatform.Name, ApplicationDetails.PackageVersion,
                ApplicationDetails.SystemDescription, DevicePlatform.Architecture))
            .AddInfrastructure(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData))
            .AddAndroidPlatform();

        services.AddViewModels();

        return services;
    }
}
