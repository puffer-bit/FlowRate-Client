using Avalonia.Controls;
using Avalonia.Interactivity;
using Client.Mobile.Platform;
using Client.ViewModels.Profile;
using Client.Views.Shared;

namespace Client.Mobile.Views.Profile;

/// <summary>
/// What the user logs in with, on the whole screen: the password, one-time codes and passkeys.
/// </summary>
public sealed partial class AccountSecurityView : UserControl
{
    public AccountSecurityView()
    {
        InitializeComponent();
    }

    // The kept phrase is shown and hidden by one button, as on the desktop
    protected override void OnDataContextChanged(System.EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (DataContext is AccountSecurityVM security)
            security.TogglePhraseVisibility = true;
    }

    private void OnScanLinkClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is AccountSecurityVM viewModel && MobilePlatform.Current is { } platform)
            UiTask.Run(() => viewModel.ScanLinkCodeAsync(platform.ScanQrCodeAsync));
    }
}
