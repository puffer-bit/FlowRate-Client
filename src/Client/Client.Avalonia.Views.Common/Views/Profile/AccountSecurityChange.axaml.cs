using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;

namespace Client.Views.Shared.Profile;

/// <summary>
/// The fields of a change the user has chosen in <see cref="AccountSecurityOverview"/>: the proof of who it is and
/// the new password, code or device.
/// </summary>
public sealed partial class AccountSecurityChange : UserControl
{
    public static readonly StyledProperty<bool> IsTouchProperty =
        AvaloniaProperty.Register<AccountSecurityChange, bool>(nameof(IsTouch));

    /// <summary>Whether it is on a page of a phone</summary>
    public bool IsTouch
    {
        get => GetValue(IsTouchProperty);
        set => SetValue(IsTouchProperty, value);
    }

    /// <summary>Raised by the button that scans the code of a new device, which only a phone has.</summary>
    public event Action? ScanRequested;

    public AccountSecurityChange() => InitializeComponent();

    private void OnScanLinkClick(object? sender, RoutedEventArgs e) => ScanRequested?.Invoke();
}
