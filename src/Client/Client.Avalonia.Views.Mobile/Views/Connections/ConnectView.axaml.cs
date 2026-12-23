using Avalonia.Controls;
using Avalonia.Interactivity;
using Client.Mobile.Platform;
using Client.ViewModels.Connections;
using Client.Views.Shared;

namespace Client.Mobile.Views.Connections;

public sealed partial class ConnectView : UserControl
{
    public ConnectView()
    {
        InitializeComponent();

        // Once the user is done with the address, a port typed into it moves to the port field
        AddressInput.LostFocus += (_, _) => (DataContext as ConnectWindowVM)?.NormalizeAddress();
    }

    private void OnScanClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is ConnectWindowVM viewModel && MobilePlatform.Current is { } platform)
            UiTask.Run(() => viewModel.ScanAsync(platform.ScanQrCodeAsync));
    }
}
