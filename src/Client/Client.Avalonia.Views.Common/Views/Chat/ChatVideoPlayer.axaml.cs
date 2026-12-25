using System;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Client.Avalonia.Localization;
using Client.Core.Media;
using Client.Services;
using Client.ViewModels.Sessions.Chat;
using Client.Views.Shared.Common;

namespace Client.Views.Shared.Chat;

/// <summary>
/// A video of a message. What draws its frames is given by the platform, which derives from this player.
/// </summary>
public partial class ChatVideoPlayer : UserControl
{
    /// <summary>
    /// The player can be opened in a window of its own. Not a binding: in that window the button is out of this view.
    /// </summary>
    public bool HasFullscreen
    {
        get => FullscreenButton.IsVisible;
        set => FullscreenButton.IsVisible = value;
    }

    /// <summary>The width the card keeps to whatever the video is; without it the card is as wide as its video.</summary>
    public double? FixedMaxWidth
    {
        get;
        set
        {
            field = value;
            ApplyInlineWidth();
        }
    }

    // Both are called under the lock, the first one on a thread of the decoder
    private readonly Action<RawVideoFrame>? _pushFrame;
    private readonly Action? _clearSurface;
    private readonly IChatVideoSession? _session;
    private readonly object _surfaceLock = new();
    private volatile bool _attached;
    private volatile ChatFileVM? _file;
    private readonly ChatPlayerControls _controls;
    private bool _ready;
    private Window? _fullscreen;
    // The video being played has shown a frame of its own, which hides the frame it was sent with
    private volatile bool _framed;

    public ChatVideoPlayer() : this(null, null, null, null) { }

    protected ChatVideoPlayer(IChatVideoSession? session, Control? surface, Action<RawVideoFrame>? pushFrame, Action? clearSurface)
    {
        _session = session;
        _pushFrame = pushFrame;
        _clearSurface = clearSurface;
        InitializeComponent();
        SurfaceHost.Child = surface;
        ApplyInlineWidth();
        _controls = new ChatPlayerControls(SeekSlider, VolumeSlider, VolumeText, TimeText, VolumeButton,
            canSeek: () => _session?.IsCurrent(DataContext as ChatFileVM) == true,
            seek: position => { if (DataContext is ChatFileVM file) _session?.Seek(file, position); },
            setVolume: volume => _session?.SetVolumeAsync(volume) ?? Task.CompletedTask);
        _ready = true;
        Refresh();
    }

    private void OnFullscreen(object? sender, RoutedEventArgs e)
    {
        if (_fullscreen != null)
        {
            _fullscreen.Close();
            return;
        }
        if (TopLevel.GetTopLevel(this) is not Window owner)
            return;
        ResetInteraction();
        var window = new Window
        {
            DataContext = DataContext,
            Title = (DataContext as ChatFileVM)?.FileName ?? string.Empty,
            Background = global::Avalonia.Media.Brushes.Black
        };
        _fullscreen = window;
        var inlineWidth = Width;
        var inlineHeight = Height;
        // Keep the virtualized card in place while its content belongs to the window.
        Width = Bounds.Width;
        Height = Bounds.Height;
        // Move the complete player so all controls keep the same playback session.
        Content = null;
        PlayerBorder.MaxWidth = double.PositiveInfinity;
        PlayerBorder.HorizontalAlignment = global::Avalonia.Layout.HorizontalAlignment.Stretch;
        VideoFrame.IsExpanded = true;
        PlayerLayout.RowDefinitions = new RowDefinitions("*,Auto");
        window.Content = PlayerBorder;
        window.AddHandler(KeyDownEvent, (_, args) =>
        {
            if (args.Key != Key.Escape)
                return;
            args.Handled = true;
            window.Close();
        }, RoutingStrategies.Tunnel);
        window.Closed += (_, _) =>
        {
            window.Content = null;
            _fullscreen = null;
            Width = inlineWidth;
            Height = inlineHeight;
            ApplyInlineWidth();
            VideoFrame.IsExpanded = false;
            PlayerLayout.RowDefinitions = InlineRows();
            Content = PlayerBorder;
            _session?.RedisplayFrame();
        };
        FullscreenWindow.Show(window, owner);
        _session?.RedisplayFrame();
    }

    private RowDefinitions InlineRows() => new("Auto,Auto");

    private void ApplyInlineWidth()
    {
        PlayerBorder.MaxWidth = FixedMaxWidth ?? (DataContext as ChatFileVM)?.PlayerCardWidth ?? 400;
        PlayerBorder.HorizontalAlignment = FixedMaxWidth == null
            ? global::Avalonia.Layout.HorizontalAlignment.Left
            : global::Avalonia.Layout.HorizontalAlignment.Stretch;
    }

    private void OnVideoTapped(object? sender, TappedEventArgs e)
    {
        e.Handled = true;
        OnPlay(sender, e);
    }

    private void OnPlay(object? sender, RoutedEventArgs e)
    {
        if (_session != null && _attached && DataContext is ChatFileVM file)
            UiTask.Run(() => _session.ToggleAsync(file));
    }

    private void Refresh()
    {
        if (!_ready)
            return;
        var current = _session?.IsCurrent(DataContext as ChatFileVM) == true;
        var duration = current ? _session!.Duration : 0;
        // Known from the server before the video is opened
        var shownDuration = duration > 0 ? duration : (DataContext as ChatFileVM)?.KnownDuration ?? 0;
        _controls.Show(duration, current ? _session!.Position : 0, _session?.Volume ?? 1, shownDuration);
        var playing = current && _session!.IsPlaying;
        var loading = current && _session!.IsLoading;
        if (!current)
            _framed = false;
        PosterImage.IsVisible = !_framed;
        CancelImage.IsVisible = loading;
        PlayImage.IsVisible = !playing && !loading;
        PauseImage.IsVisible = playing;
        PlaybackError.IsVisible = current && _session!.HasError;
        // A video that plays as it downloads: how much is there, and moving while it waits for more
        var streamed = current ? _session!.StreamProgress : null;
        StreamBar.IsVisible = streamed is < 1;
        StreamBar.IsIndeterminate = current && _session!.IsBuffering;
        if (streamed is { } share)
            StreamBar.Value = share;
        ToolTip.SetTip(PlayButton, Strings.Get(loading ? "chat.file.cancel"
            : playing ? "chat.video.pause" : "chat.video.play"));
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _attached = true;
        if (_session != null)
        {
            _session.Changed += Refresh;
            _session.FrameReady += OnFrame;
            _ = _session.InitializeAsync();
        }
        Refresh();
        RedisplayCurrent();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        _attached = false;
        if (_session != null)
        {
            _session.Changed -= Refresh;
            _session.FrameReady -= OnFrame;
        }
        _fullscreen?.Close();
        lock (_surfaceLock)
            _clearSurface?.Invoke();
        ResetInteraction();
        base.OnDetachedFromVisualTree(e);
    }

    private void ResetInteraction()
    {
        if (_ready)
            _controls.Reset();
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        _fullscreen?.Close();
        _file = DataContext as ChatFileVM;
        _framed = false;
        if (_ready)
        {
            lock (_surfaceLock)
                _clearSurface?.Invoke();
            if (_fullscreen == null)
            {
                ApplyInlineWidth();
                PlayerLayout.RowDefinitions = InlineRows();
            }
        }
        ResetInteraction();
        base.OnDataContextChanged(e);
        Refresh();
        RedisplayCurrent();
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == IsVisibleProperty)
            RedisplayCurrent();
    }

    private void OnFrame(RawVideoFrame frame)
    {
        lock (_surfaceLock)
        {
            if (_attached && _session?.IsCurrent(_file) == true)
            {
                _pushFrame?.Invoke(frame);
                if (!_framed)
                {
                    _framed = true;
                    Dispatcher.UIThread.Post(Refresh);
                }
            }
        }
    }

    // Only the video being played has frames: its file is downloaded and decoded on Play, not on display.
    private void RedisplayCurrent()
    {
        if (!_ready || !_attached || DataContext is not ChatFileVM { IsVideo: true } file)
            return;
        _file = file;
        if (_session?.IsCurrent(file) == true)
            _session.RedisplayFrame();
    }
}
