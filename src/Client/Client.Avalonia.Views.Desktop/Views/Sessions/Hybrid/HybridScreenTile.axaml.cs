using System;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Client.ViewModels.Sessions.Hybrid;

namespace Client.Views.Sessions.Hybrid;

/// <summary>
/// The tile of one stream: a card that offers to watch it, its picture (<see cref="StreamPictureView"/>), or
/// where the picture went while it is in a window of its own.
/// </summary>
public partial class HybridScreenTile : UserControl
{
    public HybridScreenTile()
    {
        InitializeComponent();

        PointerMoved += (_, e) => Classes.Set("nearControls", e.GetPosition(this).Y <= 120);
        PointerExited += (_, _) => Classes.Set("nearControls", false);

        // The bar stays while a flyout of it is open
        foreach (var button in new[] { ViewersButton.Content as Button, MoreButton })
        {
            if (button?.Flyout is not PopupFlyoutBase flyout)
                continue;

            flyout.Opening += (_, _) => Classes.Set("audienceOpen", true);
            flyout.Closed += (_, _) => Classes.Set("audienceOpen", false);
        }
    }

    private ScreenStreamVM? Stream => DataContext as ScreenStreamVM;

    protected override void OnGotFocus(FocusChangedEventArgs e)
    {
        base.OnGotFocus(e);

        // Pointer focus must not pin the bar open after clicking a control.
        Classes.Set("keyboardControls",
            e.NavigationMethod is NavigationMethod.Tab or NavigationMethod.Directional);
    }

    protected override void OnLostFocus(FocusChangedEventArgs e)
    {
        base.OnLostFocus(e);

        if (!IsKeyboardFocusWithin)
            Classes.Set("keyboardControls", false);
    }

    private void OnPictureDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (Stream is { IsInTile: true } stream)
            stream.ToggleExpandCommand.Execute().Subscribe();

        e.Handled = true;
    }

    // The zone of the bar lies over the top of the picture: a double click there, off the bar's
    // controls, expands the picture just as on the rest of it
    private void OnBarZoneDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (!ReferenceEquals(e.Source, sender) || Stream is not { IsWatched: true })
            return;

        OnPictureDoubleTapped(sender, e);
    }
}
