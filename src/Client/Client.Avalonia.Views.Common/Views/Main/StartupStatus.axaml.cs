using System;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Client.ViewModels.Main;

namespace Client.Views.Shared.Main;

/// <summary>
/// What the startup screen of both apps says under the logo: the ring with the current stage and the way
/// past a server that does not answer, or the warning about a development build.
/// </summary>
public sealed partial class StartupStatus : UserControl
{
    /// <summary>The user does not go on with a development build; every platform closes its app its own way.</summary>
    public event Action? ExitRequested;

    public StartupStatus()
    {
        InitializeComponent();
    }

    private void OnContinueClick(object? sender, RoutedEventArgs e) => (DataContext as MainWindowVM)?.ContinueStartup();

    private void OnSkipConnectionClick(object? sender, RoutedEventArgs e) => (DataContext as MainWindowVM)?.SkipStartupConnection();

    private void OnExitClick(object? sender, RoutedEventArgs e) => ExitRequested?.Invoke();
}
