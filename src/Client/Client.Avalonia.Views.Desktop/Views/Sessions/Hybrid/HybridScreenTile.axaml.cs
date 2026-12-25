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
    private bool _pointerActive;
    private bool _keyboardControls;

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
            _pointerActive = false;
            UpdateBar();
        };
        EventHandler<PointerEventArgs> wake = (_, _) =>
        {
            _pointerActive = true;
            UpdateBar();
            _idle.Stop();
            _idle.Start();
        };
        AddHandler(PointerMovedEvent, wake, handledEventsToo: true);
        AddHandler(PointerPressedEvent, wake, handledEventsToo: true);
        AddHandler(PointerReleasedEvent, wake, handledEventsToo: true);
        AddHandler(PointerWheelChangedEvent, wake, handledEventsToo: true);
        BarZone.PropertyChanged += (_, e) =>
        {
            if (e.Property == IsPointerOverProperty)
                UpdateBar();
        };
        PointerExited += (_, _) =>
        {
            _idle.Stop();
            _pointerActive = false;
            UpdateBar();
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

    private void OnStreamAppearanceChanged()
    {
        Tile.Classes.Set("highlight", StreamAppearance.HighlightOwnStream);
        TileContent.Classes.Set("highlight", StreamAppearance.HighlightOwnStream);
    }

    // The bar shows while the pointer is near it or moving over the tile, and while the keyboard is in
    // the tile's controls
    private void UpdateBar() =>
        Bar.Classes.Set("shown", BarZone.IsPointerOver || _pointerActive || _keyboardControls);

    private ScreenStreamVM? Stream => DataContext as ScreenStreamVM;

    protected override void OnGotFocus(FocusChangedEventArgs e)
    {
        base.OnGotFocus(e);

        // Pointer focus must not pin the bar open after clicking a control.
        _keyboardControls = e.NavigationMethod is NavigationMethod.Tab or NavigationMethod.Directional;
        UpdateBar();
    }

    protected override void OnLostFocus(FocusChangedEventArgs e)
    {
        base.OnLostFocus(e);

        if (!IsKeyboardFocusWithin)
        {
            _keyboardControls = false;
            UpdateBar();
        }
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
