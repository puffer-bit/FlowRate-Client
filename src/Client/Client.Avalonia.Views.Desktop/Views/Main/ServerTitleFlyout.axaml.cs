using Avalonia.Controls;
using Avalonia.Interactivity;
using Client.ViewModels.Main;
using Client.Views.Common;
using Client.Views.Shared;

namespace Client.Views.Main;

public sealed partial class ServerTitleFlyout : UserControl
{
    public ServerTitleFlyout()
    {
        InitializeComponent();
    }

    private void CopyAddress_Click(object? sender, RoutedEventArgs e)
    {
        // The menu closes on this click and takes its data context away, so the address is read first.
        // The clipboard is taken from the main window: the popup of the menu is on its way out
        if ((DataContext as ServerTitleVM)?.Address is { } address)
            UiTask.Run(() => ClipboardAccess.SetTextAsync(null, address));
    }

    private void CopyLink_Click(object? sender, RoutedEventArgs e)
    {
        if ((DataContext as ServerTitleVM)?.ServerLink is { } link)
            UiTask.Run(() => ClipboardAccess.SetTextAsync(null, link));
    }
}
