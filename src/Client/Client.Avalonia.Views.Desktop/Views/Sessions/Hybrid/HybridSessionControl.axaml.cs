using System;
using System.Linq;
using System.Reactive.Disposables;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Avalonia.Media;
using Client.Services;
using ReactiveUI.Primitives;
using Client.Views.Common;
using Client.ViewModels.Sessions.Hybrid;

namespace Client.Views.Sessions.Hybrid;

internal partial class HybridSessionControl : ViewControl<ActiveHybridSessionVM>
{
    /// <summary>How long the pointer rests before the controls go</summary>
    private static readonly TimeSpan IdleDelay = TimeSpan.FromSeconds(4);
    /// <summary>How long they stay once the pointer has left the session</summary>
    private static readonly TimeSpan LeaveDelay = TimeSpan.FromSeconds(1.5);

    // The controls only ever go by this timer, never straight away: leaving the area, closing a menu or
    // dragging the edge of the side panel all used to drop them mid-gesture
    private readonly DispatcherTimer _idle = new() { Interval = IdleDelay };
    private bool _shown;
    private bool _pressed;
    private int _openMenus;

    public HybridSessionControl()
    {
        InitializeComponent();

        // The pause is counted from the last move, click or scroll; a pointer resting on the controls
        // themselves keeps them
        _idle.Tick += (_, _) =>
        {
            _idle.Stop();
            // Kept while in use: under the pointer, with a menu open, or while a button is held (a drag)
            if (_openMenus > 0 || _pressed || FullscreenBar.IsPointerOver || SessionHeader.IsPointerOver)
            {
                Wake();
                return;
            }
            SetShown(false);
        };

        this.WhenActivated(disposables =>
        {
            // Each glow wanders along its own smooth closed path and breathes on its own beat.
            // Durations that share no common factor keep the picture from repeating
            new BackdropGlows(Backdrop,
                new BackdropGlows.Glow(FarGlow, TimeSpan.FromSeconds(53), TimeSpan.FromSeconds(17),
                    (0, 0), (160, 110), (240, -20), (90, -90), (-60, -30)),
                new BackdropGlows.Glow(MiddleGlow, TimeSpan.FromSeconds(41), TimeSpan.FromSeconds(13),
                    (0, 0), (-150, -100), (-280, 20), (-170, 110), (-40, 70)),
                new BackdropGlows.Glow(NearGlow, TimeSpan.FromSeconds(31), TimeSpan.FromSeconds(11),
                    (0, 0), (130, -120), (20, -170), (-120, -70), (-70, 40))
            ).DisposeWith(disposables);

            // The full screen is a state of the window: the session follows it
            if (TopLevel.GetTopLevel(this) is Window window)
            {
                ApplyFullscreen(window.WindowState == WindowState.FullScreen);
                ObservableExtensions.Subscribe(window.GetObservable(Window.WindowStateProperty),
                        state => ApplyFullscreen(state == WindowState.FullScreen))
                    .DisposeWith(disposables);
            }
            // In a page it is the full screen of the page, which the host tells
            else if (DesktopHost.Current is { IsPageFullScreen: { } isPageFullScreen } host)
            {
                ApplyFullscreen(isPageFullScreen);
                void OnPageFullScreenChanged() => ApplyFullscreen(host.IsPageFullScreen == true);
                host.PageFullScreenChanged += OnPageFullScreenChanged;
                Disposable.Create(() => host.PageFullScreenChanged -= OnPageFullScreenChanged).DisposeWith(disposables);
            }

            // Handled events too: the tiles handle the moves over the pictures, the buttons their clicks
            MainArea.AddHandler(PointerMovedEvent, OnMainAreaActivity, handledEventsToo: true);
            MainArea.AddHandler(PointerPressedEvent, OnMainAreaPressed, handledEventsToo: true);
            MainArea.AddHandler(PointerReleasedEvent, OnMainAreaReleased, handledEventsToo: true);
            MainArea.AddHandler(PointerCaptureLostEvent, OnMainAreaCaptureLost, handledEventsToo: true);
            MainArea.AddHandler(PointerWheelChangedEvent, OnMainAreaActivity, handledEventsToo: true);
            MainArea.PointerExited += OnMainAreaPointerExited;

            if (FullscreenBar.Parent is Control band)
            {
                band.SizeChanged += OnBandSizeChanged;
                Disposable.Create(() => band.SizeChanged -= OnBandSizeChanged).DisposeWith(disposables);
            }

            // A menu of the bar keeps it shown while it is open. When it closes the pause simply starts
            // again: right after a popup closes, whether the pointer is over the session isn't known yet
            var menus = ObservableExtensions.Subscribe(Popup.IsOpenProperty.Changed, change =>
            {
                if (change.Sender is Popup { PlacementTarget: Visual target }
                    && IsInBars(target))
                {
                    if (change.GetNewValue<bool>())
                        _openMenus++;
                    else
                        _openMenus = Math.Max(0, _openMenus - 1);
                    Wake();
                }
            });
            menus.DisposeWith(disposables);

            Disposable.Create(() =>
            {
                MainArea.RemoveHandler(PointerMovedEvent, OnMainAreaActivity);
                MainArea.RemoveHandler(PointerPressedEvent, OnMainAreaPressed);
                MainArea.RemoveHandler(PointerReleasedEvent, OnMainAreaReleased);
                MainArea.RemoveHandler(PointerCaptureLostEvent, OnMainAreaCaptureLost);
                MainArea.RemoveHandler(PointerWheelChangedEvent, OnMainAreaActivity);
                MainArea.PointerExited -= OnMainAreaPointerExited;

                // A menu of the bar that closes after this is not counted down: start again from none
                _openMenus = 0;
                _pressed = false;
                _idle.Stop();
                SetShown(false);
            }).DisposeWith(disposables);
        });
    }

    /// <summary>Space kept between the name and the controls, and from the edge of the session</summary>
    private const double BandGap = 8;
    private const double BandEdge = 16;
    /// <summary>The name narrower than this isn't worth showing</summary>
    private const double HeaderMinWidth = 120;
    private const double HeaderMaxWidth = 360;
    /// <summary>The signal alone, in its card</summary>
    private const double HeaderTinyWidth = 40;

    private void OnBandSizeChanged(object? sender, SizeChangedEventArgs e) => FitBand(e.NewSize.Width);

    /// <summary>
    /// The controls stay centred, the name takes what is left on their left. When it gets too tight the
    /// secondary buttons go into "more" first, and then the name itself, leaving only the signal.
    /// </summary>
    private void FitBand(double width)
    {
        if (width <= 0)
            return;

        double RoomForHeader(bool compact, bool minimal)
        {
            FullscreenBar.Classes.Set("compact", compact);
            FullscreenBar.IsMinimal = minimal;
            FullscreenBar.Measure(Size.Infinity);
            return (width - FullscreenBar.DesiredSize.Width) / 2 - BandEdge - BandGap;
        }

        var room = RoomForHeader(false, false);
        if (room < HeaderMinWidth)
            room = RoomForHeader(true, false);
        // Not even the signal fits: everything but the microphone, the sound and the way out goes into "more"
        var minimal = room < HeaderTinyWidth;
        if (minimal)
            room = RoomForHeader(true, true);

        // The signal always stays. If the centred controls would still cover it, they move right of it
        var crowded = room < HeaderTinyWidth;
        FullscreenBar.HorizontalAlignment = crowded ? HorizontalAlignment.Left : HorizontalAlignment.Center;
        FullscreenBar.Margin = crowded
            ? new Thickness(BandEdge + HeaderTinyWidth + BandGap, 0, 0, BandEdge)
            : new Thickness(0, 0, 0, BandEdge);

        var tiny = room < HeaderMinWidth;
        SessionHeader.Classes.Set("tiny", tiny);
        SessionHeader.MaxWidth = tiny ? double.PositiveInfinity : Math.Min(HeaderMaxWidth, room);
    }

    private bool IsInBars(Visual target) =>
        target == FullscreenBar || target == SessionHeader
        || target.GetVisualAncestors().Any(a => a == FullscreenBar || a == SessionHeader);

    private void ApplyFullscreen(bool isFullscreen)
    {
        FullscreenBar.IsFullscreen = isFullscreen;
    }

    private void OnMainAreaActivity(object? sender, PointerEventArgs e) => Wake();

    private void OnMainAreaPressed(object? sender, PointerPressedEventArgs e)
    {
        _pressed = true;
        Wake();
    }

    private void OnMainAreaReleased(object? sender, PointerReleasedEventArgs e)
    {
        _pressed = false;
        Wake();
    }

    private void OnMainAreaCaptureLost(object? sender, PointerCaptureLostEventArgs e) => _pressed = false;

    /// <summary>Shows the controls and counts the full pause again</summary>
    private void Wake()
    {
        _idle.Stop();
        _idle.Interval = IdleDelay;
        _idle.Start();
        SetShown(true);
    }

    /// <summary>The pointer has left the session: the controls go soon, unless it comes back or is still in use</summary>
    private void OnMainAreaPointerExited(object? sender, PointerEventArgs e)
    {
        if (!_shown)
            return;
        _idle.Stop();
        _idle.Interval = LeaveDelay;
        _idle.Start();
    }

    private void SetShown(bool shown)
    {
        if (_shown == shown)
            return;
        _shown = shown;
        FullscreenBar.Classes.Set("shown", shown);
        SessionHeader.Classes.Set("shown", shown);
    }
}
