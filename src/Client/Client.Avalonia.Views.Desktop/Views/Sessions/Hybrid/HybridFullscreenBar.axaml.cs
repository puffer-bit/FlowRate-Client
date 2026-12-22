using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Client.ViewModels.Sessions.Hybrid;

namespace Client.Views.Sessions.Hybrid;

public sealed partial class HybridFullscreenBar : UserControl
{
    public static readonly StyledProperty<bool> IsFullscreenProperty =
        AvaloniaProperty.Register<HybridFullscreenBar, bool>(nameof(IsFullscreen));

    /// <summary>Whether the window is in full screen: the bar then offers the way out of it</summary>
    public bool IsFullscreen
    {
        get => GetValue(IsFullscreenProperty);
        set => SetValue(IsFullscreenProperty, value);
    }

    public static readonly StyledProperty<bool> IsMinimalProperty =
        AvaloniaProperty.Register<HybridFullscreenBar, bool>(nameof(IsMinimal));

    /// <summary>Whether the session is too narrow for anything but the microphone, the sound, "more" and the way out</summary>
    public bool IsMinimal
    {
        get => GetValue(IsMinimalProperty);
        set => SetValue(IsMinimalProperty, value);
    }

    public static readonly StyledProperty<bool> IsCompactProperty =
        AvaloniaProperty.Register<HybridFullscreenBar, bool>(nameof(IsCompact));

    /// <summary>Whether the session is narrow: the secondary buttons then go into the "more" menu</summary>
    public bool IsCompact
    {
        get => GetValue(IsCompactProperty);
        set => SetValue(IsCompactProperty, value);
    }

    public HybridFullscreenBar()
    {
        InitializeComponent();
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);

        // The "more" menu lives in a popup, where a binding can't reach this control, so it's set by hand
        if (change.Property == IsFullscreenProperty)
        {
            MenuFullscreen.IsVisible = !IsFullscreen;
            MenuExitFullscreen.IsVisible = IsFullscreen;
        }
        else if (change.Property == IsMinimalProperty)
        {
            MinorItems.IsVisible = IsMinimal;
        }
    }

    private void OnParticipantsClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is HybridSessionStatusBarVM session)
            session.IsUserListVisible = !session.IsUserListVisible;
    }
}
