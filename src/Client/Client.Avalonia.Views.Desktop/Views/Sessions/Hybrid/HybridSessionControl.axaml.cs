using System;
using System.Linq;
using System.Reactive.Disposables;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.VisualTree;
using Avalonia.Media;
using Client.Services;
using ReactiveUI.Primitives;
using Client.Views.Common;
using Client.ViewModels.Sessions.Hybrid;

namespace Client.Views.Sessions.Hybrid;

internal partial class HybridSessionControl : ViewControl<ActiveHybridSessionVM>
{
    /// <summary>How near the bottom edge the pointer brings the controls of the session in: a share of
    /// the height, so a large window or a full screen gets a wider band, but never less than a floor</summary>
    private const double BarReachShare = 0.25;
    private const double MinBarReach = 160;

    private bool _nearBar;
    private int _openMenus;

    public HybridSessionControl()
    {
        InitializeComponent();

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

            // Handled events too: the tiles handle the moves over the pictures
            MainArea.AddHandler(PointerMovedEvent, OnMainAreaPointerMoved, handledEventsToo: true);
            MainArea.PointerExited += OnMainAreaPointerExited;

            // A menu of the bar keeps it shown while it is open, the pointer being over the menu and not
            // over the area; when it closes, the bar goes unless the pointer is still near
            var menus = ObservableExtensions.Subscribe(Popup.IsOpenProperty.Changed, change =>
            {
                if (change.Sender is Popup { PlacementTarget: Visual target }
                    && (target == FullscreenBar || target.GetVisualAncestors().Contains(FullscreenBar)))
                {
                    if (change.GetNewValue<bool>())
                        _openMenus++;
                    else
                        _openMenus = Math.Max(0, _openMenus - 1);
                    if (_openMenus == 0)
                        _nearBar = MainArea.IsPointerOver && _nearBar;
                    UpdateBar();
                }
            });
            menus.DisposeWith(disposables);

            Disposable.Create(() =>
            {
                MainArea.RemoveHandler(PointerMovedEvent, OnMainAreaPointerMoved);
                MainArea.PointerExited -= OnMainAreaPointerExited;

                // A menu of the bar that closes after this is not counted down: start again from none
                _openMenus = 0;
                _nearBar = false;
                UpdateBar();
            }).DisposeWith(disposables);
        });
    }

    private void ApplyFullscreen(bool isFullscreen)
    {
        Root.RowDefinitions[0].Height = isFullscreen ? new GridLength(0) : new GridLength(56);
        Header.IsVisible = !isFullscreen;
        FullscreenBar.IsFullscreen = isFullscreen;
    }

    private void OnMainAreaPointerMoved(object? sender, PointerEventArgs e)
    {
        var height = MainArea.Bounds.Height;
        _nearBar = height - e.GetPosition(MainArea).Y <= Math.Max(MinBarReach, height * BarReachShare);
        UpdateBar();
    }

    private void OnMainAreaPointerExited(object? sender, PointerEventArgs e)
    {
        _nearBar = false;
        UpdateBar();
    }

    /// <summary>The bar stays while it is in use: near the pointer or with one of its menus open. Not by focus: a click leaves it on a button</summary>
    private void UpdateBar()
    {
        var shown = _nearBar || _openMenus > 0;
        FullscreenBar.Classes.Set("shown", shown);
    }
}
