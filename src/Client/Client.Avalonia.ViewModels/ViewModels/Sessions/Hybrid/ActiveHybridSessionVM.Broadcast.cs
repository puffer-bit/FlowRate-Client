using System;
using System.Linq;
using System.Reactive.Linq;
using System.Reactive.Subjects;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Threading;
using Client.Application.Ports;
using Client.Avalonia.Localization;
using Client.Core.Media;
using Client.Core.Settings;
using Client.Services;
using Client.ViewModels.Notifications;
using Shared.Models.Media;
using ReactiveUI;

namespace Client.ViewModels.Sessions.Hybrid;

/// <summary>
/// What a screen and a camera have in common, ours and those of the others: whether ours can be started and why
/// not, one change at a time, the tiles and what keeps them from being watched.
/// </summary>
public partial class ActiveHybridSessionVM
{
    private readonly SemaphoreSlim _broadcastChange = new(1, 1);

    // Whether the button of each does something now: a picture that is sent can always be stopped
    private readonly BehaviorSubject<bool> _canToggleScreen = new(true);
    private readonly BehaviorSubject<bool> _canToggleCamera = new(true);
    private readonly BehaviorSubject<bool> _canToggleBroadcast = new(true);

    private int _broadcastBlocksVersion;

    private void UpdateBroadcastCommands()
    {
        var bar = StatusBar;
        _canToggleScreen.OnNext(!bar.IsBroadcastBusy && (bar.IsScreenShareOn || bar.ScreenBlockText == null));
        _canToggleCamera.OnNext(!bar.IsBroadcastBusy && (bar.IsCameraOn || bar.CameraBlockText == null));
        _canToggleBroadcast.OnNext(bar.LastWasCamera ? _canToggleCamera.Value : _canToggleScreen.Value);
    }

    /// <summary>Starts, stops or switches a screen or a camera, unless another such change is on its way.</summary>
    private async Task RunBroadcastChangeAsync(Func<Task> change)
    {
        if (!await _broadcastChange.WaitAsync(0))
            return;

        StatusBar.IsBroadcastBusy = true;

        try
        {
            await change();
        }
        finally
        {
            StatusBar.IsBroadcastBusy = false;
            _broadcastChange.Release();
        }
    }

    private static VideoSettings SettingsOf(MediaSourceType source) =>
        source == MediaSourceType.Camera ? VideoSettings.Current.ForCamera() : VideoSettings.Current;

    /// <summary>Finds out again whether a screen and a camera can be sent; any thread, the encoders are listed off it.</summary>
    private void UpdateBroadcastBlocks()
    {
        var version = Interlocked.Increment(ref _broadcastBlocksVersion);

        _ = Task.Run(() =>
        {
            var screen = BroadcastBlockText(MediaSourceType.Screen);
            var camera = BroadcastBlockText(MediaSourceType.Camera);

            Dispatcher.UIThread.Post(() =>
            {
                if (IsClosed || version != Volatile.Read(ref _broadcastBlocksVersion))
                    return;

                StatusBar.ScreenBlockText = screen;
                StatusBar.CameraBlockText = camera;
            });
        });
    }

    /// <summary>
    /// Why a screen or a camera cannot be started here at all, for its button; null when it can. With a choice of
    /// codecs one of them is enough: the dialog tells of the others.
    /// </summary>
    private string? BroadcastBlockText(MediaSourceType source)
    {
        if (source == MediaSourceType.Camera ? _cameras == null : _screenCastClient == null && _screenSourceProvider == null)
            return Strings.Get(source == MediaSourceType.Camera ? "media.block.noCamera" : "media.block.noScreenCapture");

        var settings = SettingsOf(source);

        if (_hybridSession.CanChooseStreamSettings && VideoSending.Codecs(source)
                .Any(codec => _mediaCapabilities.GetSendBlock(codec, settings) == VideoSendBlock.None))
            return null;

        var automatic = AutomaticCodec(source);
        return MediaBlockMessages.Get(_mediaCapabilities.GetSendBlock(automatic, settings), automatic);
    }

    /// <summary>The codec a screen or a camera goes out in until the user picks one.</summary>
    private VideoCodec AutomaticCodec(MediaSourceType source) =>
        _hybridSession.GetSendCodec(source, new ScreenShareSettings());

    /// <summary>Every failure to start, switch or watch a picture is told here.</summary>
    private void NotifyBroadcastError(string text) =>
        ShowPopUp(NotificationPopUpVM.PopUpType.Error, text, "BroadcastFailed");

    /// <summary>How many of the others have a device that does not play the codec, of those that told.</summary>
    private int CountCannotDecode(VideoCodec codec) => ParticipantsListVM.Participants
        .Count(participant => !participant.IsCurrentUser && participant.PeerData.CannotDecode(codec.ToProtocol()));

    /// <summary>Tells on our own tiles who cannot watch them: on changes of the participants and of our codecs.</summary>
    private void UpdateAudienceNotes()
    {
        foreach (var stream in ScreenStreams.Where(stream => stream.IsSelf))
        {
            var codec = stream.Codec.ToVideoCodec();
            stream.AudienceNote = MediaBlockMessages.CannotDecode(CountCannotDecode(codec), codec);
        }
    }

    /// <summary>The tile of a screen or a camera, with how it is sent and whether it can be watched here.</summary>
    private ScreenStreamVM CreateStream(int userId, MediaSourceType source, bool isWatched,
        Action<ScreenStreamVM, bool> setWatched)
    {
        var isSelf = userId == _coordinatorSession.GetCurrentUser().Id;
        var stream = new ScreenStreamVM(userId, isSelf,
            ResolveDisplayedName(userId), _playbackService, setWatched, ToggleExpanded)
        {
            SourceType = source,
            AvatarUrl = ResolveAvatarUrl(userId),
            PictureShownChanged = OnPictureShownChanged,
            CanPopOut = Client.Core.ApplicationRuntime.SupportsStreamWindows,
            RequestPlacement = OnPlacementRequested,
            // Another picture is expanded over the surface right now
            IsHidden = ScreenStreams.Any(other => other.IsExpanded),
            IsWatched = isWatched,
            IsWatchedWithSound = isWatched && source == MediaSourceType.Screen &&
                                 _hybridSession.HasWatchedScreenAudio(userId),
            // Our own tile changes or stops what it sends, as the bar of the session does
            ChangeSourceCommand = isSelf && source == MediaSourceType.Screen
                ? ReactiveCommand.Create(() => { StatusBar.ChangeScreenShareCommand.Execute().Subscribe(); })
                : null,
            StopSharingCommand = !isSelf ? null
                : source == MediaSourceType.Screen
                    ? ReactiveCommand.Create(() => { StatusBar.ToggleScreenShareCommand.Execute().Subscribe(); })
                    : ReactiveCommand.Create(() => { StatusBar.ToggleCameraCommand.Execute().Subscribe(); })
        };

        UpdateStreamInfo(stream);
        return stream;
    }

    /// <summary>
    /// Shows how the picture is announced to be sent, and whether that and the video settings let it be watched here:
    /// on its tile and in the lists of peers.
    /// </summary>
    private void UpdateStreamInfo(ScreenStreamVM stream)
    {
        var info = _hybridSession.GetVideoStream(stream.UserId, stream.SourceType);
        var codec = info.Codec.ToVideoCodec();

        stream.Codec = info.Codec;
        stream.WatchBlock = stream.IsSelf
            ? VideoWatchBlock.None
            : _mediaCapabilities.GetWatchBlock(codec, info.Profile, SettingsOf(stream.SourceType));
        _screenWatch.SetBlock(Model.Id, stream.UserId, stream.SourceType, stream.WatchBlock, codec);
    }

    private void ForgetWatchBlock(int userId, MediaSourceType source) =>
        _screenWatch.SetBlock(Model.Id, userId, source, VideoWatchBlock.None, default);

    /// <summary>The video settings changed: an encoder, a decoder or H.264 High may be turned on or off.</summary>
    private void OnVideoSettingsChanged()
    {
        UpdateBroadcastBlocks();
        Dispatcher.UIThread.Post(() =>
        {
            if (IsClosed)
                return;

            foreach (var stream in _screenStreamsByUser.Values.Concat(_cameraStreamsByUser.Values))
                UpdateStreamInfo(stream);
        });
    }
}
