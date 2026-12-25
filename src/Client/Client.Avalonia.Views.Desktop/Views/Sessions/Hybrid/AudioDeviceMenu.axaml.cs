using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Client.Application.Links;
using Client.ViewModels.Sessions.Hybrid;
using Client.Views.Main;

namespace Client.Views.Sessions.Hybrid;

public sealed partial class AudioDeviceMenu : UserControl
{
    /// <summary>The button the menu belongs to: the menu itself lies in a popup, outside the main view.</summary>
    public Control? Owner { get; set; }

    public AudioDeviceMenu() => InitializeComponent();

    private void OnSettingsClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is AudioDeviceMenuVM menu
            && FlowRateLinks.Parse(FlowRateLinks.Settings("audio", menu.Section)) is { } link)
            _ = Owner?.FindAncestorOfType<MainView>()?.ViewModel?.OpenLinkAsync(link);
    }
}
