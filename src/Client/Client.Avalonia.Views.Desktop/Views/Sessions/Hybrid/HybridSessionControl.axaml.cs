using System;
using System.Linq;
using System.Reactive.Disposables;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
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

    private readonly DispatcherTimer _idle = new() { Interval = IdleDelay };
    private bool _pointerInside;
    private int _openMenus;

    public HybridSessionControl()
    {
        InitializeComponent();

        // The pause is counted from the last move, click or scroll; a pointer resting on the controls
        // themselves keeps them
        _idle.Tick += (_, _) =>
        {
            _idle.Stop();
            if (FullscreenBar.IsPointerOver || SessionHeader.IsPointerOver)
            {
                _idle.Start();
                return;
            }
            _pointerInside = false;
            UpdateBar();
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
            MainArea.AddHandler(PointerPressedEvent, OnMainAreaActivity, handledEventsToo: true);
            MainArea.AddHandler(PointerReleasedEvent, OnMainAreaActivity, handledEventsToo: true);
            MainArea.AddHandler(PointerWheelChangedEvent, OnMainAreaActivity, handledEventsToo: true);
            MainArea.PointerExited += OnMainAreaPointerExited;

            // A menu of the bar keeps it shown while it is open, the pointer being over the menu and not
            // over the area; when it closes, the pause starts again if the pointer is in the session
            var menus = ObservableExtensions.Subscribe(Popup.IsOpenProperty.Changed, change =>
            {
                if (change.Sender is Popup { PlacementTarget: Visual target }
                    && IsInBars(target))
                {
                    if (change.GetNewValue<bool>())
                        _openMenus++;
                    else
                        _openMenus = Math.Max(0, _openMenus - 1);
                    if (_openMenus == 0 && MainArea.IsPointerOver)
                    {
                        Wake();
                        return;
                    }
                    if (_openMenus == 0)
                        _pointerInside = false;
                    UpdateBar();
                }
            });
            menus.DisposeWith(disposables);

            Disposable.Create(() =>
            {
                MainArea.RemoveHandler(PointerMovedEvent, OnMainAreaActivity);
                MainArea.RemoveHandler(PointerPressedEvent, OnMainAreaActivity);
                MainArea.RemoveHandler(PointerReleasedEvent, OnMainAreaActivity);
                MainArea.RemoveHandler(PointerWheelChangedEvent, OnMainAreaActivity);
                MainArea.PointerExited -= OnMainAreaPointerExited;

                // A menu of the bar that closes after this is not counted down: start again from none
                _openMenus = 0;
                _idle.Stop();
                _pointerInside = false;
                UpdateBar();
            }).DisposeWith(disposables);
        });
    }

    private bool IsInBars(Visual target) =>
        target == FullscreenBar || target == SessionHeader
        || target.GetVisualAncestors().Any(a => a == FullscreenBar || a == SessionHeader);

    private void ApplyFullscreen(bool isFullscreen)
    {
        FullscreenBar.IsFullscreen = isFullscreen;
    }

    private void OnMainAreaActivity(object? sender, PointerEventArgs e) => Wake();

    /// <summary>Shows the controls and counts the pause again</summary>
    private void Wake()
    {
        _pointerInside = true;
        _idle.Stop();
        _idle.Start();
        UpdateBar();
    }

    private void OnMainAreaPointerExited(object? sender, PointerEventArgs e)
    {
        _idle.Stop();
        _pointerInside = false;
        UpdateBar();
    }

    /// <summary>The bar stays while it is in use: under the pointer anywhere in the session or with one of its menus open. Not by focus: a click leaves it on a button</summary>
    private void UpdateBar()
    {
        var shown = _pointerInside || _openMenus > 0;
        FullscreenBar.Classes.Set("shown", shown);
        SessionHeader.Classes.Set("shown", shown);
    }
}
