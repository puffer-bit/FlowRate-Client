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
using Client.Views.Shared;
using Client.Views.Shared.Chat;
using Client.Views.Shared.Common;

namespace Client.Mobile.Views.Sessions.Chat;

public sealed partial class ChatVideoPlayer : UserControl
{
    private readonly IChatVideoSession? _session;
    private readonly ChatPlayerControls _controls;
    private bool _ready;
    private readonly object _surfaceLock = new();
    private bool _attached;
    private ChatFileVM? _file;
    // The video being played has shown a frame of its own, which hides the frame it was sent with
    private volatile bool _framed;

    // The inline player of the desktop is 400 wide, this one at most 320

    private void OnFrame(RawVideoFrame frame)
    {
        lock (_surfaceLock)
        {
            if (_attached && _session?.IsCurrent(_file) == true)
            {
                VideoSurface.PushFrame(frame);
                if (!_framed)
                {
                    _framed = true;
                    Dispatcher.UIThread.Post(Refresh);
                }
            }
        }
    }

    public ChatVideoPlayer() : this(ViewServices.Get<IChatVideoSession>()) { }

    internal ChatVideoPlayer(IChatVideoSession? session)
    {
        _session = session;
        InitializeComponent();
        _controls = new ChatPlayerControls(SeekSlider, VolumeSlider, VolumeText, TimeText, VolumeButton,
            canSeek: () => _session?.IsCurrent(DataContext as ChatFileVM) == true,
            seek: position => { if (DataContext is ChatFileVM file) _session?.Seek(file, position); },
            setVolume: volume => _session?.SetVolumeAsync(volume) ?? Task.CompletedTask);
        _ready = true;
        Refresh();
    }

    private void OnVideoTapped(object? sender, TappedEventArgs e)
    {
        e.Handled = true;
        OnPlay(sender, e);
    }

    private void OnPlay(object? sender, RoutedEventArgs e)
    {
        if (_session != null && DataContext is ChatFileVM file)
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
        lock (_surfaceLock)
        {
            _attached = true;
            _file = DataContext as ChatFileVM;
        }
        if (_session != null)
        {
            _session.Changed += Refresh;
            _session.FrameReady += OnFrame;
            _session.RedisplayFrame();
            _ = _session.InitializeAsync();
        }
        Refresh();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        lock (_surfaceLock)
            _attached = false;
        if (_session != null)
        {
            _session.Changed -= Refresh;
            _session.FrameReady -= OnFrame;
        }
        VideoSurface.Clear();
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
        lock (_surfaceLock)
        {
            _file = DataContext as ChatFileVM;
            _framed = false;
            if (_ready) VideoSurface.Clear();
        }
        ResetInteraction();
        base.OnDataContextChanged(e);
        Refresh();
        if (_attached) _session?.RedisplayFrame();
    }
}
