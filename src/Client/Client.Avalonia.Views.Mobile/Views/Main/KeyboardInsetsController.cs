using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Controls.Platform;
using Avalonia.Threading;
using Client.Mobile.Platform;

namespace Client.Mobile.Views.Main;

/// <summary>
/// The keyboard is drawn over the application and nothing moves out of its way by itself: the screens
/// of <see cref="MainView"/> are squeezed into what is left above it, so the field being typed in stays
/// in sight. The room is given to the root as its bottom margin.
/// </summary>
internal sealed class KeyboardInsetsController
{
    // What the application keeps above the keyboard at least, whatever place the keyboard is said to have
    private const double MinRoomAboveKeyboard = 120;

    private readonly UserControl _view;
    private readonly Func<Control?> _root;
    private TopLevel? _topLevel;
    private IInputPane? _inputPane;
    private IInsetsManager? _insets;
    private IActivatableLifetime? _activatable;

    // Where the open keyboard starts, in the coordinates of the top level; null while it is closed
    private double? _keyboardTop;
    // The application is behind another one, from leaving it until coming back
    private bool _isInBackground;

    /// <param name="view">The view whose bottom edge the keyboard covers.</param>
    /// <param name="root">What gives the keyboard its room.</param>
    public KeyboardInsetsController(UserControl view, Func<Control?> root)
    {
        _view = view;
        _root = root;
    }

    /// <summary>Starts following the keyboard of the top level the view is in.</summary>
    public void Attach(TopLevel? topLevel)
    {
        _topLevel = topLevel;

        _inputPane = topLevel?.InputPane;
        if (_inputPane != null)
            _inputPane.StateChanged += OnInputPaneStateChanged;

        // Told of every change of the insets, the keyboard among them, also of one made without animation
        _insets = topLevel?.InsetsManager;
        if (_insets != null)
            _insets.SafeAreaChanged += OnSafeAreaChanged;

        _activatable = global::Avalonia.Application.Current?.TryGetFeature<IActivatableLifetime>();
        if (_activatable != null)
        {
            _activatable.Activated += OnAppActivated;
            _activatable.Deactivated += OnAppDeactivated;
        }
    }

    /// <summary>Stops following the keyboard and gives the room back.</summary>
    public void Detach()
    {
        if (_inputPane != null)
            _inputPane.StateChanged -= OnInputPaneStateChanged;
        if (_insets != null)
            _insets.SafeAreaChanged -= OnSafeAreaChanged;
        if (_activatable != null)
        {
            _activatable.Activated -= OnAppActivated;
            _activatable.Deactivated -= OnAppDeactivated;
        }
        _topLevel = null;
        _inputPane = null;
        _insets = null;
        _activatable = null;
        _keyboardTop = null;
        MakeRoom();
    }

    private void OnInputPaneStateChanged(object? sender, InputPaneStateEventArgs e)
    {
        if (e.NewState != InputPaneState.Open)
            MobilePlatform.Current?.DismissTextMenu();
        _keyboardTop = e.NewState == InputPaneState.Open ? e.EndRect.Y : null;
        MakeRoom();
    }

    // Leaving for another application hides the keyboard without its animation, and the input pane
    // reports a change only with one: the room it took would stay empty at the bottom on return
    private void OnAppDeactivated(object? sender, ActivatedEventArgs e)
    {
        if (e.Kind != ActivationKind.Background)
            return;
        _isInBackground = true;
        _keyboardTop = null;
        MakeRoom();
    }

    // A keyboard that comes back with the app may do it without its animation, which the input pane
    // does not report: the room is worked out again from where the keyboard is
    private void OnAppActivated(object? sender, ActivatedEventArgs e)
    {
        if (e.Kind != ActivationKind.Background)
            return;
        _isInBackground = false;
        Dispatcher.UIThread.Post(MakeRoom, DispatcherPriority.Background);
    }

    // Raised before the input pane takes its new state from the same insets: the room is worked out after it
    private void OnSafeAreaChanged(object? sender, SafeAreaChangedArgs e) =>
        Dispatcher.UIThread.Post(MakeRoom);

    /// <summary>
    /// Works out the room again; the view calls it when its padding or size changes, since the system
    /// changes the padding as its bars come and go, which moves the edge the room is counted from.
    /// </summary>
    public void MakeRoom()
    {
        double covered = 0;

        // Counted from where the content ends, not from the edge of the screen: the gesture area
        // under the content is a part of what the keyboard takes
        // The pane may have closed without telling, see OnAppDeactivated
        if (_inputPane is { State: not InputPaneState.Open })
            _keyboardTop = null;
        // The keyboard is open with no animation that told of it, e.g. back with the app from the
        // background: its place is read from the insets
        // Only in front: a window going away or not yet back has no size to count from
        else if (_keyboardTop == null && !_isInBackground && _topLevel is { ClientSize.Height: > 0 } topLevel
                 && _inputPane is { State: InputPaneState.Open, OccludedRect: { Height: > 0 } occluded }
                 && occluded.Y > 0 && occluded.Bottom <= topLevel.ClientSize.Height + 1)
            _keyboardTop = occluded.Y;

        var bounds = _view.Bounds;
        var padding = _view.Padding;
        if (_keyboardTop is { } top && _topLevel != null
            && _view.TranslatePoint(new Point(0, bounds.Height), _topLevel) is { } bottom)
        {
            // A keyboard never takes the whole screen: a wrong place must not leave the application without room
            covered = Math.Clamp(bottom.Y - padding.Bottom - top, 0, Math.Max(0, bounds.Height - MinRoomAboveKeyboard));
        }

        if (_root() is { } root && root.Margin.Bottom != covered)
            root.Margin = new Thickness(0, 0, 0, covered);
    }
}
