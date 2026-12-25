using Avalonia;
using Avalonia.Controls;

namespace Client.Views.Shared.Hybrid;

/// <summary>
/// The volume of a peer or of the screen they show, in a menu: the percent, the slider and the mute.
/// <see cref="IsTouch"/> gives it the gutters of a phone.
/// </summary>
public sealed partial class VolumeControls : UserControl
{
    public static readonly StyledProperty<bool> IsTouchProperty =
        AvaloniaProperty.Register<VolumeControls, bool>(nameof(IsTouch));

    /// <summary>Whether the controls are on a phone</summary>
    public bool IsTouch
    {
        get => GetValue(IsTouchProperty);
        set => SetValue(IsTouchProperty, value);
    }

    public VolumeControls() => InitializeComponent();
}
