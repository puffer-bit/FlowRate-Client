using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Threading;
using Client.Application.Ports;
using Client.Avalonia.Video;
using Client.Core.Media;
using Client.Core.Settings;
using Client.Services.HotKeys;
using Client.Services.Overlay;
using Client.Services.Overlay.Linux;
using Client.Services.Overlay.Mac;
using Client.Services.Overlay.Windows;
using Client.Views.Overlay;
using Client.ViewModels.Sessions.Hybrid;
using Client.Views.Sessions.Hybrid;
using Client.Views.Shared.Dialogs;
using Microsoft.Extensions.Logging;

namespace Client.Avalonia.Overlay.Preview;

/// <summary>Shows marks on a chosen monitor through the overlay of the desktop app, next to what the capture sees.</summary>
public sealed partial class MainWindow : Window
{
    private static readonly Color[] Colors =
        [Color.Parse("#4FC3F7"), Color.Parse("#FFB74D"), Color.Parse("#81C784"), Color.Parse("#F06292")];

    private const int PatternFramerate = 30;
    private const int CallEvery = 3;

    // The game gets the keys too, unless Shift is pressed last. The single ones are for a game without a use for them. No
    // Shift+Tab: Steam has it, and both would open in a game started from there
    private static readonly HotKeyGesture[] InteractiveGestures =
    [
        new(KeyModifiers.Shift, PhysicalKey.Backquote),
        new(KeyModifiers.None, PhysicalKey.Insert),
        new(KeyModifiers.None, PhysicalKey.F10),
        new(KeyModifiers.None, PhysicalKey.Pause),
        new(KeyModifiers.None, PhysicalKey.ControlRight)
    ];

    private readonly ConsoleLogger _logger = new();
    private readonly SampleShare _share = new();
    private readonly SampleDrawing _drawing = new();
    private readonly SampleMembers _members;
    private readonly SampleNotifications _notifications = new();
    private readonly SampleCall _call;
    private readonly DispatcherTimer _notify = new() { Interval = TimeSpan.FromSeconds(10) };
    private readonly DispatcherTimer _speech = new() { Interval = TimeSpan.FromSeconds(1.5) };
    private readonly SampleStreamWindows _windows;
    private readonly PipeWireSession _capture;
    private readonly DispatcherTimer _repeat = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly IDisposable _addPictures;
    // Seen in the capture: to look at the overlay in a picture of the screen
    private readonly IOverlayPlatform? _visiblePlatform;
    private IReadOnlyList<Screen> _screens = [];
    private SessionOverlay? _overlay;
    private IOverlayPlatform? _platform;
    private PatternFeed? _pattern;
    private HotKey? _hotKey;
    private string _source = "";
    private bool _isClosed;
    private int _marks;
    private int _notified;
    private int _targetClicks;

    public MainWindow()
    {
        InitializeComponent();

        _visiblePlatform = OperatingSystem.IsLinux() ? new LinuxOverlayPlatform(null)
            : OperatingSystem.IsWindows() ? new WindowsOverlayPlatform(hides: false, _logger)
            : OperatingSystem.IsMacOS() ? new MacOverlayPlatform(hides: false)
            : null;
        _capture = new PipeWireSession(_share.PushFrame, _logger);
        _capture.RatesChanged += rates => CaptureText.Text = $"{_source}\n{rates.Delivered:0} FPS";
        var screen = new SampleScreenShare(_capture, _drawing);
        screen.Started += ShowShare;
        screen.Stopped += ShowPattern;
        screen.SelectSources.RegisterHandler(async interaction => interaction.SetOutput(
            await DialogPresenter.Current!.ShowAsync<ScreenShareRequest?>(new HybridSourceSelectView(interaction.Input), this, null)));
        _windows = new SampleStreamWindows(this);
        _windows.Track(_share.Streams);

        _members = new SampleMembers(_drawing);
        _drawing.Delay = TimeSpan.FromMilliseconds(DelaySlider.Value);
        _drawing.AllowedChanged += ShowAllowed;
        _drawing.Forbidden += viewerId => _overlay?.RemoveDrawingsOf(viewerId);
        _drawing.StrokeArrived += part => ShowFromViewers(drawings => drawings.ShowStroke(part));
        _drawing.MarkArrived += (point, artist) => ShowFromViewers(drawings => drawings.ShowMark(point, artist.Color, artist.Name, artist.Id));
        // The tile and every window of the stream, as they come
        _addPictures = LoadedEvent.AddClassHandler<StreamPictureView>((picture, _) => PictureDrawingLayer.AddTo(picture, _drawing));

        _speech.Tick += (_, _) => _members.ChangeSpeakers();
        _speech.Start();
        _call = new SampleCall(_members, screen, _drawing);
        _call.ShowMessageBox.RegisterMessageBoxHandler(this);
        _repeat.Tick += (_, _) => ShowRandom();
        _notify.Tick += (_, _) => NotifyNext();
        KeysBox.ItemsSource = InteractiveGestures.Select(NameOf).ToList();
        KeysBox.SelectedIndex = 0;
        Screens.Changed += (_, _) => ListScreens();
        ListScreens();
        ShowStatus();
        Opened += async (_, _) => await StartAsync();
    }

    protected override void OnClosed(EventArgs e)
    {
        _isClosed = true;
        _repeat.Stop();
        _speech.Stop();
        _notify.Stop();
        _drawing.Dispose();
        _addPictures.Dispose();
        _hotKey?.Dispose();
        _windows.Dispose();
        _capture.Dispose();
        _pattern?.Dispose();
        CloseOverlay();
        // Off the UI thread, which is on its way out: KWin keeps the script until it is told otherwise
        if (_platform is { } platform)
            Task.Run(async () => await platform.DisposeAsync()).Wait(TimeSpan.FromSeconds(2));
        base.OnClosed(e);
    }

    private async Task StartAsync()
    {
        try
        {
            // The surface of the tile picks its presenter from the probe, so it is created after it
            await VideoSurfaceProbe.RunAsync(this, _logger);
            var platform = await OverlayPlatform.StartAsync(_logger);

            if (_isClosed)
            {
                if (platform != null)
                    await platform.DisposeAsync();
                return;
            }

            _platform = platform;
            // The overlay of the first marks may be there already, seen in the capture
            ReopenOverlay();
            Tiles.ItemsSource = _share.Streams;
            ShowPattern(CaptureText.Text);
            CaptureButton.IsEnabled = OperatingSystem.IsLinux();
            var canHide = _platform is { CanHideFromCapture: true };
            HideBox.IsEnabled = canHide;
            if (!canHide)
                HideBox.IsChecked = false;
            StatusText.Text = canHide ? "The system keeps the overlay out of the capture."
                : "This desktop cannot keep the overlay out of the capture.";
        }
        catch (Exception exception)
        {
            _logger.LogError(exception, "The overlay lab failed to start");
            StatusText.Text = exception.Message;
        }
    }

    private void ListScreens()
    {
        // The overlay belongs to a monitor that may be gone or moved
        CloseOverlay();
        _screens = Screens.All;
        ScreenBox.ItemsSource = _screens
            .Select(screen => $"{screen.DisplayName} {screen.Bounds.Width}×{screen.Bounds.Height} " +
                              $"at {screen.Bounds.X},{screen.Bounds.Y}, {screen.Scaling:P0}")
            .ToList();
        ScreenBox.SelectedIndex = Math.Max(0, _screens.ToList().FindIndex(screen => screen.IsPrimary));
    }

    private void CloseOverlay()
    {
        _overlay?.Dispose();
        _overlay = null;
    }

    // On another monitor, or seen in the capture or not: always new windows
    private void ReopenOverlay()
    {
        CloseOverlay();

        if (_isClosed || SelectedScreen is not { } screen)
            return;

        if (((HideBox.IsChecked == true ? _platform : null) ?? _visiblePlatform) is not { } platform)
        {
            StatusText.Text = "There is no overlay for this system yet.";
            return;
        }

        var session = new OverlaySession(_members.Peers, _call.Bar, _notifications.Notices, [_call.ShowMessageBox],
            _call.Screen.SelectSources);
        _overlay = new SessionOverlay(screen, session, CreateLook(), platform, _logger);
        _overlay.Failed += message => StatusText.Text = message;
        _overlay.ScaleChanged += scale => ScaleSlider.Value = scale;
        ShowMembers();
        _overlay.ShowNotices();
    }

    private OverlayLook CreateLook() => new((OverlayCorner)CornerBox.SelectedIndex,
        (OverlayCorner)ToastsCornerBox.SelectedIndex, ScaleSlider.Value, NameOf(SelectedGesture));

    private void ApplyLook()
    {
        // Some controls change once while the window is being created as well
        if (_overlay != null)
            _overlay.Look = CreateLook();
    }

    private void ShowMembers()
    {
        if (MembersBox.IsChecked == true)
            _ = _overlay?.ShowMembersAsync();
        else
            _overlay?.HideMembers();
    }

    private HotKeyGesture SelectedGesture => InteractiveGestures[Math.Max(0, KeysBox.SelectedIndex)];

    private string KeysHint => _hotKey is { Backend: not GlobalHotKeysBackend.None }
        ? $"{NameOf(SelectedGesture)} opens and closes it in any application." : "No way to hear keys in other applications.";

    private static string NameOf(HotKeyGesture gesture) => string.Join("+", gesture.ToKeycaps().Select(key => key.Label));

    private void OnKeysSelected(object? sender, SelectionChangedEventArgs e)
    {
        _hotKey?.Dispose();
        _hotKey = new HotKey(SelectedGesture, ToggleInteractive);
        InteractiveText.Text = KeysHint;
        ApplyLook();
    }

    private async void ToggleInteractive()
    {
        if (_overlay is { } overlay)
            InteractiveText.Text = await overlay.ToggleInteractiveAsync() ?? KeysHint;
    }

    // Now and then a call, which waits for an answer
    private void NotifyNext()
    {
        if (++_notified % CallEvery == 0)
            _notifications.ShowCall();
        else
            _notifications.ShowMessage();
    }

    private Screen? SelectedScreen => _screens.ElementAtOrDefault(ScreenBox.SelectedIndex);

    private void ShowMark(Point point, string? label = null)
    {
        _overlay?.Draw(drawings => drawings.ShowMark(point, Colors[_marks++ % Colors.Length], label ?? $"Mark {_marks}"));
        ShowStatus();
    }

    // What came from the viewers, unless they were stopped while it was on the way
    private void ShowFromViewers(Action<ViewerDrawings> show)
    {
        if (!_isClosed && _drawing.IsAllowed)
            _overlay?.Draw(show);
    }

    private void ShowRandom() => ShowMark(new Point(Random.Shared.NextDouble(), Random.Shared.NextDouble()));

    private void ShowStatus() => StatusText.Text = $"Marks: {_marks}. Clicks on the button: {_targetClicks}.";

    private void OnScreenSelected(object? sender, SelectionChangedEventArgs e) => ReopenOverlay();

    // The window seen in the capture must be a new one: KWin remembers it for as long as the window is shown
    private void OnHideChanged(object? sender, RoutedEventArgs e) => ReopenOverlay();

    private void OnMembersChanged(object? sender, RoutedEventArgs e) => ShowMembers();

    private void OnLookChanged(object? sender, SelectionChangedEventArgs e) => ApplyLook();

    private void OnInteractiveClick(object? sender, RoutedEventArgs e) => ToggleInteractive();

    private void OnMessageClick(object? sender, RoutedEventArgs e) => _notifications.ShowMessage();

    private void OnCallClick(object? sender, RoutedEventArgs e) => _notifications.ShowCall();

    private void OnNotifyChanged(object? sender, RoutedEventArgs e) => _notify.IsEnabled = NotifyBox.IsChecked == true;

    private void OnScaleChanged(object? sender, RangeBaseValueChangedEventArgs e) => ApplyLook();

    private async void OnLeaveCallClick(object? sender, RoutedEventArgs e) => await _call.LeaveAsync();

    private void OnJoinClick(object? sender, RoutedEventArgs e) => _members.Join();

    private void OnLeaveClick(object? sender, RoutedEventArgs e) => _members.Leave();

    private async void OnCaptureClick(object? sender, RoutedEventArgs e) => await _call.Screen.ToggleAsync();

    private void ShowShare(PipeWireVideoInput input)
    {
        if (_isClosed)
            return;

        _pattern?.Dispose();
        _pattern = null;
        CaptureButton.Content = "Stop sharing";
        ShowSource(input);
    }

    // The overlay goes to the monitor that is captured, as it will in the client
    private void ShowSource(PipeWireVideoInput input)
    {
        var index = PortalMonitor.Find(input, _screens.Select(screen => screen.Bounds).ToList());
        var position = input.Position is { } at ? $"{at.X},{at.Y}" : "unknown";

        _source = $"Portal: {input.Kind}, {input.Width}×{input.Height}, position {position}\n" +
                  (index is { } found ? $"Monitor found: {_screens[found].DisplayName}"
                      : input.Kind == PipeWireSourceKind.Window ? "A window: no overlay in the client yet"
                      : "Monitor not found");
        CaptureText.Text = _source;

        if (index != null)
            ScreenBox.SelectedIndex = index.Value;
    }

    /// <param name="message">Why there is no capture, when it was not the user who stopped it.</param>
    private void ShowPattern(string? message)
    {
        if (_isClosed)
            return;

        _pattern ??= new PatternFeed(_share.PushFrame, PatternFramerate);
        CaptureButton.Content = "Share the screen";
        CaptureText.Text = message;
    }

    private void OnRandomClick(object? sender, RoutedEventArgs e) => ShowRandom();

    private void OnCornersClick(object? sender, RoutedEventArgs e)
    {
        ShowMark(new Point(0, 0), "0, 0");
        ShowMark(new Point(1, 0), "1, 0");
        ShowMark(new Point(0, 1), "0, 1");
        ShowMark(new Point(1, 1), "1, 1");
        ShowMark(new Point(0.5, 0.5), "Center");
    }

    private void OnRepeatChanged(object? sender, RoutedEventArgs e) => _repeat.IsEnabled = RepeatBox.IsChecked == true;

    private void OnClearClick(object? sender, RoutedEventArgs e) => ClearDrawing();

    private void ClearDrawing()
    {
        _overlay?.ClearDrawings();
        _drawing.Picture.Clear();
    }

    private void OnAllowChanged(object? sender, RoutedEventArgs e) => _drawing.IsAllowed = AllowBox.IsChecked == true;

    // Switched here, in the overlay or in the dialog of the share
    private void ShowAllowed()
    {
        AllowBox.IsChecked = _drawing.IsAllowed;
        if (!_drawing.IsAllowed)
            _overlay?.ClearDrawings();
    }

    private void OnOtherChanged(object? sender, RoutedEventArgs e) => _drawing.IsOtherDrawing = OtherBox.IsChecked == true;

    private void OnDelayChanged(object? sender, RangeBaseValueChangedEventArgs e) =>
        _drawing.Delay = TimeSpan.FromMilliseconds(e.NewValue);

    // The next click has to land on the button through the mark drawn over it
    private void OnTargetClick(object? sender, RoutedEventArgs e)
    {
        _targetClicks++;
        ShowStatus();

        if (SelectedScreen is not { } screen)
            return;

        var center = TargetButton.PointToScreen(new Point(TargetButton.Bounds.Width / 2, TargetButton.Bounds.Height / 2));
        var point = new Point((center.X - screen.Bounds.X) / (double)screen.Bounds.Width,
            (center.Y - screen.Bounds.Y) / (double)screen.Bounds.Height);

        if (point is { X: >= 0 and <= 1, Y: >= 0 and <= 1 })
            ShowMark(point);
        else
            StatusText.Text = "Pick the monitor this window is on.";
    }
}
