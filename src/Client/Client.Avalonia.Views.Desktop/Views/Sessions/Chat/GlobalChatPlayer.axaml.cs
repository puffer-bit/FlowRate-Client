using System;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Client.Avalonia.Localization;
using Client.Avalonia.Styles.Animation;
using Client.Services;
using Client.ViewModels.Sessions.Chat;
using Client.Views.Shared;
using Client.Views.Shared.Chat;
using Client.Views.Shared.Common;

namespace Client.Views.Sessions.Chat;

public sealed partial class GlobalChatPlayer : UserControl
{
    private readonly ChatMediaPlayback? _global;
    private IChatMediaSession? _session => _global?.Current;
    private readonly ChatPlayerControls _controls;
    private bool _ready;
    private ChatFileVM? _file;
    private CancellationTokenSource? _hideCancellation;

    public GlobalChatPlayer() : this(ViewServices.Get<ChatMediaPlayback>()) { }

    internal GlobalChatPlayer(ChatMediaPlayback? global)
    {
        _global = global;
        InitializeComponent();
        _controls = new ChatPlayerControls(SeekSlider, VolumeSlider, VolumeText, TimeText, VolumeButton,
            canSeek: () => _session != null && _global?.File != null,
            seek: position => { if (_global?.File is ChatFileVM file) _session?.Seek(file, position); },
            setVolume: volume => _session?.SetVolumeAsync(volume) ?? Task.CompletedTask);
        AddHandler(PointerPressedEvent, (_, args) => args.Handled = true, RoutingStrategies.Bubble, handledEventsToo: true);
        _ready = true;
        Refresh();
    }

    private void OnPlay(object? sender, RoutedEventArgs e)
    {
        if (_session != null && _global?.File is ChatFileVM file)
            UiTask.Run(() => _session.ToggleAsync(file));
    }

    private void Refresh()
    {
        if (!_ready)
            return;
        var current = _session != null;
        if (!current)
        {
            ResetInteraction();
            if (IsVisible && _hideCancellation == null)
                _ = HideAsync();
            return;
        }
        var wasLeaving = _hideCancellation != null;
        _hideCancellation?.Cancel();
        _hideCancellation = null;
        Presence.SetIsLeaving(this, false);
        IsVisible = true;
        if (wasLeaving)
            Presence.Play(this, Presence.GetAppear(this));
        if (!ReferenceEquals(_file, _global?.File))
        {
            ResetInteraction();
            _file = _global?.File;
        }
        FileNameText.Text = _global?.File?.FileName ?? string.Empty;
        ToolTip.SetTip(FileNameText, _session?.HasError == true ? Strings.Get("chat.media.failed") : FileNameText.Text);
        _controls.Show(_session!.Duration, _session.Position, _session.Volume);
        var playing = current && _session!.IsPlaying;
        var loading = current && _session!.IsLoading;
        CancelImage.IsVisible = loading;
        PlayImage.IsVisible = !playing && !loading;
        PauseImage.IsVisible = playing;
        ToolTip.SetTip(PlayButton, Strings.Get(current && _session!.HasError ? "chat.media.failed" : loading ? "chat.file.cancel"
            : playing ? "chat.audio.pause" : "chat.audio.play"));
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        if (_global != null)
            _global.Changed += Refresh;
        Motion.Changed += OnMotionChanged;
        Refresh();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        if (_global != null)
            _global.Changed -= Refresh;
        Motion.Changed -= OnMotionChanged;
        HideImmediately();
        ResetInteraction();
        base.OnDetachedFromVisualTree(e);
    }

    private async Task HideAsync()
    {
        using var cancellation = new CancellationTokenSource();
        _hideCancellation = cancellation;
        Presence.SetIsLeaving(this, true);
        try
        {
            // Keep the last title and position visible until the shared leave effect finishes.
            await Task.Delay(Presence.GetLeaveTime(this), cancellation.Token);
            if (ReferenceEquals(_hideCancellation, cancellation))
                HideImmediately();
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { /* Cancelled on purpose: nothing is left to do */ }
        finally
        {
            if (ReferenceEquals(_hideCancellation, cancellation))
                _hideCancellation = null;
        }
    }

    private void HideImmediately()
    {
        _hideCancellation?.Cancel();
        _hideCancellation = null;
        IsVisible = false;
        Presence.SetIsLeaving(this, false);
        _file = null;
    }

    private void OnMotionChanged()
    {
        if (!Motion.IsEnabled && _hideCancellation != null)
            HideImmediately();
    }

    private void ResetInteraction()
    {
        if (_ready)
            _controls.Reset();
    }

    private void OnStop(object? sender, RoutedEventArgs e)
    {
        ResetInteraction();
        if (_global != null)
            UiTask.Run(_global.ResetAsync);
    }

    private void OnClose(object? sender, RoutedEventArgs e)
    {
        ResetInteraction();
        _global?.Stop();
    }
}
