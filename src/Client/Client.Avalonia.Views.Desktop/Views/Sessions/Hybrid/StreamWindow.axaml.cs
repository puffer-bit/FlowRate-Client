using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Client.ViewModels.Sessions.Hybrid;
using Client.Views.Common;

namespace Client.Views.Sessions.Hybrid;

/// <summary>
/// The picture of one stream in a window of its own: an ordinary window (<see cref="StreamPlacement.Window"/>),
/// or picture in picture, a small window without a frame over all the others
/// (<see cref="StreamPlacement.PictureInPicture"/>). Neither has an owner, so both stay while the main window
/// is minimized or hidden to the tray. Opened and closed by <see cref="StreamWindowsHost"/>.
/// </summary>
public partial class StreamWindow : Window
{
    private const double PictureInPictureMargin = 16;
    private static readonly Size DefaultWindowSize = new(960, 540);
    private static readonly Size DefaultPictureInPictureSize = new(400, 225);

    // Where the last window of each kind was, for the next one of the run
    private static SavedBounds? _lastWindow;
    private static SavedBounds? _lastPictureInPicture;

    // What the window was before it went fullscreen
    private WindowState _stateBeforeFullScreen = WindowState.Normal;

    public StreamWindow()
    {
        InitializeComponent();
    }

    public StreamWindow(ScreenStreamVM stream, StreamPlacement mode) : this()
    {
        DataContext = stream;
        Mode = mode;

        var isPictureInPicture = mode == StreamPlacement.PictureInPicture;
        Topmost = isPictureInPicture;
        ShowInTaskbar = !isPictureInPicture;
        ApplyChrome();
        FullScreenButton.IsVisible = !isPictureInPicture;
        ResizeGrips.IsVisible = isPictureInPicture;
        Picture.IsLarge = !isPictureInPicture;
        Picture.AspectChanged += OnAspectChanged;

        KeyDown += OnKeyDown;
        Closing += (_, _) => Remember();

        WindowChrome.Changed += ApplyChrome;
        Closed += (_, _) => WindowChrome.Changed -= ApplyChrome;
    }

    /// <summary>Which of the two windows this is.</summary>
    public StreamPlacement Mode { get; } = StreamPlacement.Window;

    public ScreenStreamVM? Stream => DataContext as ScreenStreamVM;

    /// <summary>Closed by the host, not by the user: the picture goes wherever the host decided.</summary>
    public bool IsClosedByHost { get; private set; }

    public void CloseByHost()
    {
        IsClosedByHost = true;
        Close();
    }

    /// <summary>
    /// Sizes and places the window before it is shown: at <paramref name="at"/>, where the window it replaces
    /// was, else where the last one of its kind was, else in the middle of the screen of the main window, or in
    /// its corner for picture in picture. Always whole on one screen.
    /// </summary>
    public void Place(Window main, PixelPoint? at)
    {
        var last = Mode == StreamPlacement.PictureInPicture ? _lastPictureInPicture : _lastWindow;
        var size = last?.Size ?? (Mode == StreamPlacement.PictureInPicture ? DefaultPictureInPictureSize : DefaultWindowSize);
        var anchor = at ?? last?.Position;
        var screen = (anchor is { } point ? main.Screens.ScreenFromPoint(point) : null)
                     ?? main.Screens.ScreenFromWindow(main)
                     ?? main.Screens.Primary;

        Width = size.Width;
        Height = size.Height;

        if (screen == null)
        {
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            return;
        }

        var area = screen.WorkingArea;
        var scaling = screen.Scaling;
        var width = (int)Math.Ceiling(size.Width * scaling);
        var height = (int)Math.Ceiling(size.Height * scaling);
        var margin = (int)(PictureInPictureMargin * scaling);

        var position = anchor ?? (Mode == StreamPlacement.PictureInPicture
            ? new PixelPoint(area.Right - width - margin, area.Bottom - height - margin)
            : new PixelPoint(area.X + (area.Width - width) / 2, area.Y + (area.Height - height) / 2));

        WindowStartupLocation = WindowStartupLocation.Manual;
        Position = new PixelPoint(
            Math.Clamp(position.X, area.X, Math.Max(area.X, area.Right - width)),
            Math.Clamp(position.Y, area.Y, Math.Max(area.Y, area.Bottom - height)));
    }

    // Picture in picture has no frame at all. A window has the title bar of the system, or only its border
    // where the application draws its own title bars, as the main window does: then the bar of the stream
    // is its title bar
    private void ApplyChrome()
    {
        if (Mode == StreamPlacement.PictureInPicture)
        {
            WindowDecorations = WindowDecorations.None;
            return;
        }

        ExtendClientAreaToDecorationsHint = WindowChrome.IsCustom;
        WindowDecorations = WindowChrome.IsCustom ? WindowDecorations.BorderOnly : WindowDecorations.Full;
    }

    // Buttons handle their presses, so only a press on the free space of the bar gets here
    private void OnBarPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed || WindowState == WindowState.FullScreen)
            return;

        if (e.ClickCount == 2)
        {
            if (Mode == StreamPlacement.Window)
                WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
        }
        else if (e.ClickCount == 1)
        {
            BeginMoveDrag(e);
        }

        e.Handled = true;
    }

    private void Remember()
    {
        if (WindowState != WindowState.Normal)
            return;

        var bounds = new SavedBounds(Position, ClientSize);

        if (Mode == StreamPlacement.PictureInPicture)
            _lastPictureInPicture = bounds;
        else
            _lastWindow = bounds;
    }

    // Picture in picture takes the shape of the frames, keeping its width and its lower edge
    private void OnAspectChanged(double aspect)
    {
        if (Mode != StreamPlacement.PictureInPicture || WindowState != WindowState.Normal || aspect <= 0)
            return;

        var height = Math.Max(MinHeight, ClientSize.Width / aspect);
        var grown = (int)Math.Round((height - ClientSize.Height) * RenderScaling);

        Height = height;
        Position = new PixelPoint(Position.X, Position.Y - grown);
    }

    private void OnKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.F11 && Mode == StreamPlacement.Window)
        {
            ToggleFullScreen();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape && WindowState == WindowState.FullScreen)
        {
            WindowState = _stateBeforeFullScreen;
            e.Handled = true;
        }
    }

    private void OnFullScreenClick(object? sender, RoutedEventArgs e) => ToggleFullScreen();

    private void ToggleFullScreen()
    {
        if (WindowState == WindowState.FullScreen)
        {
            WindowState = _stateBeforeFullScreen;
            return;
        }

        _stateBeforeFullScreen = WindowState;
        WindowState = WindowState.FullScreen;
    }

    private void OnPictureDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (Mode == StreamPlacement.Window)
            ToggleFullScreen();

        e.Handled = true;
    }

    // Picture in picture has no title bar: it is moved by the picture itself
    private void OnPicturePointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (Mode != StreamPlacement.PictureInPicture || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
            return;

        BeginMoveDrag(e);
        e.Handled = true;
    }

    private void OnResizeGripPressed(object? sender, PointerPressedEventArgs e)
    {
        if (e.Source is not Control { Tag: WindowEdge edge } || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
            return;

        BeginResizeDrag(edge, e);
        e.Handled = true;
    }

    private readonly record struct SavedBounds(PixelPoint Position, Size Size);
}
