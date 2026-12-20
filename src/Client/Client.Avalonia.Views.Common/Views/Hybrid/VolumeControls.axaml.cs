using Avalonia.Controls;

namespace Client.Views.Shared.Hybrid;

/// <summary>
/// The volume of a peer or of the screen they show, in a menu: the percent, the slider and the mute.
/// The class "touch" gives it the gutters of a phone.
/// </summary>
public sealed partial class VolumeControls : UserControl
{
    public VolumeControls() => InitializeComponent();
}
