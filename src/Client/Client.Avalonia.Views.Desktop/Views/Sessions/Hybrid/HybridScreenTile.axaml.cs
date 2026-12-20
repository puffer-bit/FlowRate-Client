using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;
using Client.Services;
using Client.ViewModels.Sessions.Hybrid;

namespace Client.Views.Sessions.Hybrid;

/// <summary>
/// The tile of one stream: a card that offers to watch it, its picture (<see cref="StreamPictureView"/>), or
/// where the picture went while it is in a window of its own.
/// </summary>
public sealed partial class HybridScreenTile : UserControl
{
    /// <summary>How long the pointer rests before the bar goes</summary>
    private static readonly TimeSpan IdleDelay = TimeSpan.FromSeconds(4);

    private readonly DispatcherTimer _idle;

    public HybridScreenTile()
    {
        InitializeComponent();

        // The bar shows while the pointer moves over the tile and goes after a pause, as a player's does,
        _idle = new DispatcherTimer { Interval = IdleDelay };
        // counted from the last move, click or scroll. A pointer resting on the bar itself keeps it
        _idle.Tick += (_, _) =>
        {
            _idle.Stop();
            if (Bar.IsPointerOver)
            {
                _idle.Start();
                return;
            }
            Classes.Set("pointerActive", false);
        };
        EventHandler<PointerEventArgs> wake = (_, _) =>
        {
            Classes.Set("pointerActive", true);
            _idle.Stop();
            _idle.Start();
        };
        AddHandler(PointerMovedEvent, wake, handledEventsToo: true);
        AddHandler(PointerPressedEvent, wake, handledEventsToo: true);
        AddHandler(PointerReleasedEvent, wake, handledEventsToo: true);
        AddHandler(PointerWheelChangedEvent, wake, handledEventsToo: true);
        PointerExited += (_, _) =>
        {
            _idle.Stop();
            Classes.Set("pointerActive", false);
        };
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);

        StreamAppearance.Changed += OnStreamAppearanceChanged;
        OnStreamAppearanceChanged();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);

        StreamAppearance.Changed -= OnStreamAppearanceChanged;
    }

    private void OnStreamAppearanceChanged() =>
        Classes.Set("highlightOwn", StreamAppearance.HighlightOwnStream);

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
