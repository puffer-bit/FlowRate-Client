using Avalonia;
using Avalonia.Controls;
using Avalonia.Styling;

namespace Client.Views.Sessions.Hybrid;

public sealed partial class HybridBroadcastButton : UserControl
{
    public static readonly StyledProperty<ControlTheme?> ButtonThemeProperty =
        AvaloniaProperty.Register<HybridBroadcastButton, ControlTheme?>(nameof(ButtonTheme));

    /// <summary>The theme of the two buttons: the same one as the buttons next to it in its host</summary>
    public ControlTheme? ButtonTheme
    {
        get => GetValue(ButtonThemeProperty);
        set => SetValue(ButtonThemeProperty, value);
    }

    public static readonly StyledProperty<double> IconSizeProperty =
        AvaloniaProperty.Register<HybridBroadcastButton, double>(nameof(IconSize), 22);

    /// <summary>The size of the broadcast icon, to match the other icons of the host</summary>
    public double IconSize
    {
        get => GetValue(IconSizeProperty);
        set => SetValue(IconSizeProperty, value);
    }

    public HybridBroadcastButton() => InitializeComponent();
}
