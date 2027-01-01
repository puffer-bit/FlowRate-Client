using System;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Client.Tools.AppInfo;
using Client.ViewModels.Main;

namespace Client.Views.Shared.Main;

/// <summary>
/// What the startup screen of both apps says under the logo: the ring with the current stage and the way
/// past a server that does not answer, or a step the user answers before the application loads.
/// </summary>
public sealed partial class StartupStatus : UserControl
{
    /// <summary>The user does not go on with a step; every platform closes its app its own way.</summary>
    public event Action? ExitRequested;

    /// <summary>A page cannot close its own tab, so the browser client has no exit to offer.</summary>
    public static bool CanExit => !OperatingSystem.IsBrowser();

    public StartupStatus()
    {
        InitializeComponent();
    }

    private void OnSkipConnectionClick(object? sender, RoutedEventArgs e) => (DataContext as MainWindowVM)?.SkipStartupConnection();

    // The names of the links in the text of the terms step
    private void OnDocumentClicked(string name)
    {
        var address = name == "privacy" ? AppInformation.PrivacyUrl : AppInformation.TermsUrl;
        _ = TopLevel.GetTopLevel(this)?.Launcher.LaunchUriAsync(new Uri(address));
    }

    private void OnExitClick(object? sender, RoutedEventArgs e) => ExitRequested?.Invoke();
}
