using Avalonia;
using Avalonia.Controls;

namespace Client.Views.Shared.Profile;

/// <summary>
/// What the user has to log in with: the devices, the password, one-time codes and passkeys, the recovery phrase.
/// The dialog or the page around it is of the platform.
/// </summary>
public sealed partial class AccountSecurityOverview : UserControl
{
    public static readonly StyledProperty<bool> IsTouchProperty =
        AvaloniaProperty.Register<AccountSecurityOverview, bool>(nameof(IsTouch));

    /// <summary>Whether it is on a page of a phone</summary>
    public bool IsTouch
    {
        get => GetValue(IsTouchProperty);
        set => SetValue(IsTouchProperty, value);
    }

    public AccountSecurityOverview() => InitializeComponent();
}
