using Avalonia;
using Avalonia.Controls;

namespace Client.Views.Sessions.Hybrid;

public partial class HybridFullscreenBar : UserControl
{
    public static readonly StyledProperty<bool> IsFullscreenProperty =
        AvaloniaProperty.Register<HybridFullscreenBar, bool>(nameof(IsFullscreen));

    /// <summary>Whether the window is in full screen: the bar then offers the way out of it</summary>
    public bool IsFullscreen
    {
        get => GetValue(IsFullscreenProperty);
        set => SetValue(IsFullscreenProperty, value);
    }

    public HybridFullscreenBar()
    {
        InitializeComponent();
    }
}
