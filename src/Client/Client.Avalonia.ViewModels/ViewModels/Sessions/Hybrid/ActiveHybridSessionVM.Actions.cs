using System.ComponentModel;
using System.Collections.Specialized;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Reactive.Linq;
using System.Threading.Tasks;
using Avalonia.Threading;
using Client.Application.Ports;
using Client.Application.Sessions.Hybrid;
using Client.Application.Sounds;
using Client.Avalonia.Localization;
using Client.Avalonia.Styles.Animation;
using Client.Core.Coordinator;
using Client.Core.Media;
using Client.Core.Users;
using Client.ViewModels.Notifications;
using ReactiveUI;
using Shared.Models.Media;

namespace Client.ViewModels.Sessions.Hybrid;

public partial class ActiveHybridSessionVM
{
    // What we show, kept for as long as the share lasts, so that it can be started again after a reconnect
    private VideoInput? _screenInput;

    // How we show it, as it was set up in the dialog; kept together with the input
    private ScreenShareSettings? _screenSettings;

    // The sound sent along, or null for a silent share; kept together with the input
    private AudioInput? _screenAudioInput;

    // The dialog that starts a share, while it is open
    private VideoSourceSelectWindowVM? _sourceSelect;

    // The same screens as in ScreenStreams by user, read on the threads of the video tracks
    private readonly ConcurrentDictionary<int, ScreenStreamVM> _screenStreamsByUser = new();

    // How the screen of each user is decoded, as last reported. A decoder reports it once, on its
    // first frame, and outlives a tile that is taken out and added again, or comes before its tile
    private readonly ConcurrentDictionary<int, VideoDecoding> _screenDecodings = new();
    private readonly ConcurrentDictionary<int, IVideoSurface> _screenSurfaces = new();

    // Whose screens the user asked to watch, kept across a reconnect of the transport. UI thread only
    private readonly HashSet<int> _wantedScreens = [];

    // Keep the tiles and last frames while screens switch to tracks with new media settings.
    private readonly HashSet<int> _restartingScreens = [];
    private readonly HashSet<int> _stoppedRestartingScreens = [];
    private int _screenRestartVersion;

    // How long a screen may take to come back on its new track before it is no longer waited for
    private static readonly TimeSpan ScreenRestartTimeout = TimeSpan.FromSeconds(30);

    private Task ToggleScreenShare() => RunBroadcastChangeAsync(ToggleScreenShareCoreAsync);

    private async Task ToggleScreenShareCoreAsync()
    {
        if (_screenInput != null)
        {
            await StopScreenShareAsync();
            return;
        }

        var (request, _) = await SelectScreenShareAsync(null, await _screenShareSettings.GetAsync());

        if (request == null)
            return;

        _screenInput = request.Input;
        _screenAwake?.SetSharing(true);
        _screenSettings = request.Settings;
        _screenAudioInput = request.AudioInput;

        if (IsClosed)
        {
            ReleaseScreenInput();
            return;
        }

        await StartScreenShareAsync(request.Input, request.Settings, request.AudioInput);

        // Offered again by the next dialog
        await _screenShareSettings.SaveAsync(request.Settings);
    }

    /// <summary>
    /// Changes what the running share shows and how, in the same dialog that started it. The
    /// viewers keep watching it through the change.
    /// </summary>
    private async Task ChangeScreenShare()
    {
        if (_screenInput is not { } sharedInput || _screenSettings is not { } sharedSettings)
            return;

        var (request, isSharedInputLost) = await SelectScreenShareAsync(sharedInput, sharedSettings);

        // Stopped or changed meanwhile, by the system or by a reconnect that failed to bring it back
        if (_screenInput != sharedInput)
        {
            if (request != null && request.Input != sharedInput)
                ReleaseInput(request.Input, closeCast: _screenInput == null);

            return;
        }

        if (request == null)
        {
            // The system took the source away for a new pick that was given up
            if (isSharedInputLost)
                await StopScreenShareAsync();

            return;
        }

        if (IsClosed)
        {
            if (request.Input != sharedInput)
                ReleaseInput(request.Input, closeCast: false);

            return;
        }

        _screenInput = request.Input;
        _screenSettings = request.Settings;
        _screenAudioInput = request.AudioInput;

        var result = await _connection.ChangeScreenShareAsync(request.Input, request.Settings, request.AudioInput);

        // The track was rebuilt on the new source, so the old one can go; the system has closed it already
        if (request.Input != sharedInput)
            ReleaseInput(sharedInput, closeCast: false);

        if (IsClosed)
            return;

        if (result.IsSuccess)
            StatusBar.IsScreenShareOn = true;
        else
        {
            // The session has stopped the share already; the connection is not to bring it back
            await _connection.StopScreenShareAsync();
            _sounds.Play(SoundEvent.ScreenShareStop);
            StatusBar.IsScreenShareOn = false;
            ReleaseScreenInput();

            // A capture that did not start tells why, such as the error of its encoder
            var details = result.Error == Shared.Enums.ErrorCode.UnsupportedMedia ? _connection.LastCaptureFailure : null;
            if (!result.IsRejected)
                NotifyBroadcastError(Strings.Format("hybrid.screen.startFailed", ("reason", details ?? result.ToString())));
        }

        await _screenShareSettings.SaveAsync(request.Settings);
    }

    /// <summary>
    /// Asks what to show and how, in the dialog of the session.
    /// </summary>
    /// <param name="sharedInput">What the running share shows, when the dialog changes it.</param>
    /// <returns>
    /// Null when the user changed their mind or nothing can be captured, and whether the system
    /// closed the source of the running share on the way.
    /// </returns>
    private async Task<(ScreenShareRequest? Request, bool IsSharedInputLost)> SelectScreenShareAsync(
        VideoInput? sharedInput, ScreenShareSettings settings)
    {
        if (_screenCastClient == null && _screenSourceProvider == null)
            return (null, false);

        var encoderRuns = await GetEncoderRunsAsync();

        var dialog = new VideoSourceSelectWindowVM(_screenSourceProvider, _screenCastClient,
            _mediaCapabilities.CanCaptureScreenAudio ? _audioApps : null, _mediaCapabilities.CanCaptureScreenAudio,
            settings, _dismissedPrompts, sharedInput, _mediaCapabilities, AutomaticCodec(MediaSourceType.Screen),
            canChooseCodec: _hybridSession.CanChooseStreamSettings, countCannotDecode: CountCannotDecode,
            encoderRuns: encoderRuns);
        ScreenShareRequest? request = null;

        _sourceSelect = dialog;

        try
        {
            request = await SelectSources.Handle(dialog);
        }
        catch (UnhandledInteractionException<VideoSourceSelectWindowVM, ScreenShareRequest?>)
        {
            // No window to show the dialog in
        }
        finally
        {
            _sourceSelect = null;
        }

        if (request == null)
            dialog.Abandon();

        return (request, dialog.IsSharedInputLost);
    }

    /// <summary>
    /// Asks the connection for the screen, which keeps it over reconnects and changes of the media settings; a
    /// failure is told and given up through <see cref="OnScreenShareFailedAsync"/>.
    /// </summary>
    private async Task StartScreenShareAsync(VideoInput input, ScreenShareSettings settings, AudioInput? audioInput)
    {
        var result = await _connection.StartScreenShareAsync(input, settings, audioInput);

        if (IsClosed || !result.IsSuccess)
            return;

        StatusBar.IsScreenShareOn = true;
        await RememberBroadcastAsync(false);
        _sounds.Play(SoundEvent.ScreenShareStart);
    }

    /// <summary>The screen did not start, asked just now or brought back after a reconnect: it is given up.</summary>
    /// <param name="details">Why the capture did not start, such as the error of its encoder; null when not known.</param>
    private async Task OnScreenShareFailedAsync(RequestResult result, string? details = null)
    {
        // Stopped first: the source goes back to the system only once nothing tries to capture it
        await _connection.StopScreenShareAsync();

        if (IsClosed)
            return;

        StatusBar.IsScreenShareOn = false;
        var userId = _coordinatorSession.GetCurrentUser().Id;
        _restartingScreens.Remove(userId);
        _stoppedRestartingScreens.Remove(userId);
        OnScreenShareChanged(userId, false);
        ReleaseScreenInput();

        // A rejection is reported by the main window
        if (!result.IsRejected)
            NotifyBroadcastError(Strings.Format("hybrid.screen.startFailed", ("reason", details ?? result.ToString())));
    }

    private async Task StopScreenShareAsync()
    {
        var userId = _coordinatorSession.GetCurrentUser().Id;
        _restartingScreens.Remove(userId);
        _stoppedRestartingScreens.Remove(userId);

        if (StatusBar.IsScreenShareOn)
            _sounds.Play(SoundEvent.ScreenShareStop);

        StatusBar.IsScreenShareOn = false;

        // The track goes first: closing the source under a running capture makes it report an error
        await _connection.StopScreenShareAsync();

        ReleaseScreenInput();
    }

    /// <summary>
    /// Gives the source back to the system, which then stops showing that the screen is shared.
    /// </summary>
    private void ReleaseScreenInput()
    {
        var input = _screenInput;
        FinishEncoderRun();
        _screenInput = null;
        _screenAwake?.SetSharing(false);
        _screenSettings = null;
        _screenAudioInput = null;

        if (input != null)
            ReleaseInput(input, closeCast: true);
    }

    /// <param name="closeCast">Ends the capture of the system as well, which holds one source at a time.</param>
    private void ReleaseInput(VideoInput input, bool closeCast)
    {
        if (input is PipeWireVideoInput pipeWire)
            pipeWire.Remote.Dispose();

        if (closeCast && _screenCastClient != null)
            _ = _screenCastClient.CloseAsync();
    }

    // Raised on a thread of the portal connection
    private void OnScreenCastClosed() => Dispatcher.UIThread.Post(async () =>
    {
        // A source that was picked but not started yet is gone as well
        _sourceSelect?.DropSystemInput();

        if (!IsClosed && _screenInput != null)
            await StopScreenShareAsync();
    });

    // Raised on any thread, for the others and for ourselves
    private void OnScreenShareChanged(int userId, bool isSharing) => Dispatcher.UIThread.Post(() =>
    {
        if (IsClosed)
            return;

        var isRestarting = _restartingScreens.Contains(userId);

        if (isRestarting && !isSharing)
        {
            _stoppedRestartingScreens.Add(userId);
            return;
        }

        ParticipantsListVM.UpdateScreenShare(userId, isSharing);
        _stoppedRestartingScreens.Remove(userId);

        // Our own share sounds where it is started and stopped; a repeated report changes nothing
        if (!isRestarting && userId != _coordinatorSession.GetCurrentUser().Id
                          && _screenStreamsByUser.ContainsKey(userId) != isSharing)
            _sounds.Play(isSharing ? SoundEvent.ScreenShareStart : SoundEvent.ScreenShareStop);

        if (!isSharing)
        {
            RemoveScreenStream(userId);
            return;
        }

        AddScreenStream(userId);

        // A share started again may come in another codec or profile
        if (_screenStreamsByUser.TryGetValue(userId, out var shown))
        {
            UpdateStreamInfo(shown);
            UpdateAudienceNotes();
        }

        if (isRestarting && _restartingScreens.Remove(userId) && _wantedScreens.Contains(userId) && shown != null)
            WatchAgain(shown);
    });

    /// <summary>Watches on a share that came back, or tells why it cannot be: it may be in another codec now.</summary>
    private void WatchAgain(ScreenStreamVM stream)
    {
        if (stream is { IsWatchBlocked: true, WatchBlockText: { } reason })
        {
            // Its last picture does not stay, and the connection does not ask for the new one
            _ = SetScreenWatchedAsync(stream.UserId, false);
            OnScreenWatchChanged(stream.UserId, false);
            NotifyBroadcastError($"{stream.DisplayedName}: {reason}");
        }
        else
            _ = SetScreenWatchedAsync(stream.UserId, true);
    }

    // Raised before the share stops, on any thread: its tile or window stays where it is
    private void OnScreenShareRestarting(int userId) => Dispatcher.UIThread.Post(() =>
    {
        if (!IsClosed && _screenStreamsByUser.ContainsKey(userId))
            RememberRestartingScreens(userId);
    });

    /// <summary>
    /// Retains the screens, including expanded views, until their replacement tracks arrive.
    /// </summary>
    private void RememberRestartingScreens(params int[] screens)
    {
        var version = ++_screenRestartVersion;

        foreach (var userId in screens)
            _restartingScreens.Add(userId);

        // A sharer whose client does not restart its screen keeps it, and is not waited for
        DispatcherTimer.RunOnce(() =>
        {
            if (IsClosed || version != _screenRestartVersion)
                return;

            foreach (var userId in _restartingScreens.ToArray())
            {
                _restartingScreens.Remove(userId);

                if (_stoppedRestartingScreens.Remove(userId))
                {
                    ParticipantsListVM.UpdateScreenShare(userId, false);
                    RemoveScreenStream(userId);
                }
            }
        }, ScreenRestartTimeout);
    }

    private void AddScreenStream(int userId)
    {
        if (_screenStreamsByUser.ContainsKey(userId))
            return;

        var stream = CreateStream(userId, MediaSourceType.Screen, _hybridSession.IsWatchingScreen(userId),
            (target, isWatched) => _ = SetScreenWatchedAsync(target.UserId, isWatched));

        if (stream.IsSelf)
            stream.PictureHeightChanged = height => _hybridSession.SetScreenPreviewHeight(height);

        _screenStreamsByUser[userId] = stream;

        // Nobody sees it until a view draws it
        _hybridSession.SetVideoShown(userId, MediaSourceType.Screen, stream.IsPictureShown);

        // After the stream is in the map, so that a report arriving now is not missed by both
        if (_screenDecodings.TryGetValue(userId, out var decoding))
            stream.PushDecoding(decoding);
        if (_screenSurfaces.TryGetValue(userId, out var surface))
            stream.PushSurface(surface);

        ScreenStreams.Add(stream);
        UpdateScreenViewers();
        UpdateCanExpand();
    }

    // Only the stream of the map speaks for its user: one that fades out after the user stopped showing does not
    private void OnPictureShownChanged(ScreenStreamVM stream)
    {
        var streams = stream.IsCamera ? _cameraStreamsByUser : _screenStreamsByUser;

        if (!IsClosed && streams.TryGetValue(stream.UserId, out var current) && ReferenceEquals(current, stream))
            _hybridSession.SetVideoShown(stream.UserId, stream.SourceType, stream.IsPictureShown);
    }

    /// <summary>How long a screen or a camera nobody sees is still decoded; null for as long as it is hidden.</summary>
    public void SetHiddenStreamDecodeStop(TimeSpan? delay) => _hybridSession.SetHiddenVideoDecodeStop(delay);

    private void RemoveScreenStream(int userId)
    {
        _wantedScreens.Remove(userId);
        _connection.ForgetScreenWatch(userId);

        if (!_screenStreamsByUser.TryRemove(userId, out var stream))
            return;

        ForgetWatchBlock(userId, MediaSourceType.Screen);

        RemoveStreamTile(stream);
    }

    private void RemoveStreamTile(ScreenStreamVM stream)
    {
        // Its window closes at once, the tile fades out with the last frame
        SetPlacement(stream, StreamPlacement.Tile);

        // Nothing to fade while another screen covers this one. It is taken out before the last
        // screen is brought back from being expanded, which would show it again for its fade
        if (stream.IsHidden)
        {
            stream.Clear();
            ScreenStreams.Remove(stream);
            UpdateCanExpand();
            return;
        }

        if (stream.IsExpanded)
            ToggleExpanded(stream);

        UpdateCanExpand();

        // The tile fades away with its last frame still on it, and is only taken out after that
        stream.IsLeaving = true;
        DispatcherTimer.RunOnce(() =>
        {
            stream.Clear();
            ScreenStreams.Remove(stream);
        }, Presence.LeaveTime);
    }

    private string ResolveDisplayedName(int userId) =>
        ParticipantsListVM.Participants.FirstOrDefault(participant => participant.PeerData.UserId == userId)
            ?.DisplayedName ?? userId.ToString();

    private string? ResolveAvatarUrl(int userId) =>
        ParticipantsListVM.Participants.FirstOrDefault(participant => participant.PeerData.UserId == userId)
            ?.UserData?.AvatarUrl;

    private void UpdateScreenStreamName(int userId)
    {
        UpdateScreenViewers();
        if (_cameraStreamsByUser.TryGetValue(userId, out var camera))
        {
            camera.DisplayedName = ResolveDisplayedName(userId);
            camera.AvatarUrl = ResolveAvatarUrl(userId);
        }
        if (!_screenStreamsByUser.TryGetValue(userId, out var stream))
            return;

        stream.DisplayedName = ResolveDisplayedName(userId);
        stream.AvatarUrl = ResolveAvatarUrl(userId);
    }

    /// <summary>
    /// Starts or stops watching the screen of a user, from its tile or from a list of peers.
    /// </summary>
    private async Task SetScreenWatchedAsync(int userId, bool isWatched)
    {
        if (IsClosed || !_screenStreamsByUser.TryGetValue(userId, out var stream) || stream.IsBusy)
            return;

        // A picture this device does not decode is not asked for, from the tile or from a list of peers
        if (isWatched && stream.IsWatchBlocked)
            return;

        if (isWatched)
        {
            _wantedScreens.Add(userId);
        }
        else
        {
            _wantedScreens.Remove(userId);

            // Asked by the user: the window of the screen goes with it. One lost with the transport stays, and
            // shows it again once it is watched again
            SetPlacement(stream, StreamPlacement.Tile);
        }

        stream.IsBusy = true;

        RequestResult result;

        try
        {
            // Kept by the connection, which watches it again after a reconnect
            result = await _connection.SetScreenWatchAsync(userId, isWatched);
        }
        finally
        {
            stream.IsBusy = false;
        }

        if (IsClosed || result.IsSuccess)
            return;

        if (isWatched)
            _wantedScreens.Remove(userId);

        OnScreenWatchChanged(userId, false);

        // A rejection is reported by the main window
        if (isWatched && !result.IsRejected)
            NotifyBroadcastError(Strings.Format("hybrid.screen.watchFailed", ("reason", result)));
    }

    // Raised on any thread
    private void OnScreenWatchChanged(int userId, bool isWatched) => Dispatcher.UIThread.Post(() =>
    {
        if (IsClosed || !_screenStreamsByUser.TryGetValue(userId, out var stream))
            return;

        // A track replacement is a short pause, not an instruction to close the watched screen.
        if (!isWatched && _restartingScreens.Contains(userId) && _wantedScreens.Contains(userId))
            return;

        stream.IsWatchedWithSound = isWatched && _hybridSession.HasWatchedScreenAudio(userId);
        stream.IsWatched = isWatched;

        if (isWatched)
            return;

        if (stream.IsExpanded)
            ToggleExpanded(stream);

        stream.Clear();
    });

    // Raised on any thread, also by the slider of a tile of this very session
    // A tile of a screen controls the sound of that screen only, the voice is set in the lists of peers
    private void OnPlaybackChanged(int userId, PeerAudioChannel channel, PeerPlayback playback) =>
        Dispatcher.UIThread.Post(() =>
    {
        if (channel == PeerAudioChannel.Screen && !IsClosed && _screenStreamsByUser.TryGetValue(userId, out var stream))
            stream.ApplyPlayback(playback);
    });

    // Raised on the UI thread by a list of peers, for any session
    private void OnScreenWatchRequested(int sessionId, int userId, bool isWatched)
    {
        if (sessionId == Model.Id)
            Dispatcher.UIThread.Post(() => _ = SetScreenWatchedAsync(userId, isWatched));
    }

    /// <summary>
    /// Lets one screen take the whole surface, or brings the others back.
    /// </summary>
    private void ToggleExpanded(ScreenStreamVM stream)
    {
        // A double click on the picture gets here past the command
        if (!stream.IsExpanded && !stream.CanExpand)
            return;

        var isExpanded = !stream.IsExpanded;

        foreach (var other in ScreenStreams)
        {
            other.IsExpanded = isExpanded && other == stream;
            other.IsHidden = isExpanded && other != stream;
        }
    }

    /// <summary>The picture collapses at once and is no longer watched</summary>
    private void StopWatchingExpanded()
    {
        if (StatusBar.ExpandedStream is not { } stream)
            return;

        if (stream.IsExpanded)
            ToggleExpanded(stream);
        stream.StopWatchingCommand.Execute().Subscribe();
    }

    /// <summary>
    /// The picture that takes the whole surface: the expanded one or the only tile there is, while it is watched
    /// </summary>
    private void UpdateExpandedStream()
    {
        // Only a picture that is watched: a card has nothing to stop
        var tiles = ScreenStreams.Where(stream => stream is { IsInTile: true, IsLeaving: false }).ToList();
        var shown = tiles.FirstOrDefault(stream => stream.IsExpanded) ?? (tiles is [var only] ? only : null);
        StatusBar.ExpandedStream = shown is { IsWatched: true } ? shown : null;
    }

    private void OnScreenStreamsChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        foreach (var stream in e.OldItems?.OfType<ScreenStreamVM>() ?? [])
            stream.PropertyChanged -= OnScreenStreamPropertyChanged;
        foreach (var stream in e.NewItems?.OfType<ScreenStreamVM>() ?? [])
            stream.PropertyChanged += OnScreenStreamPropertyChanged;
        UpdateExpandedStream();
    }

    private void OnScreenStreamPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(ScreenStreamVM.IsExpanded) or nameof(ScreenStreamVM.IsWatched)
            or nameof(ScreenStreamVM.Placement) or nameof(ScreenStreamVM.IsInTile) or nameof(ScreenStreamVM.IsLeaving))
            UpdateExpandedStream();
    }

    /// <summary>
    /// A screen can be expanded while there is another one to hide behind it. The last screen
    /// left is brought back from being expanded: it has the whole surface anyway.
    /// </summary>
    private void UpdateCanExpand()
    {
        var streams = _screenStreamsByUser.Values.Concat(_cameraStreamsByUser.Values).ToList();

        // A picture in a window of its own takes no place on the surface
        var canExpand = streams.Count(stream => stream.IsInTile) > 1;

        foreach (var stream in streams)
        {
            if (stream.IsExpanded && (!canExpand || !stream.IsInTile))
                ToggleExpanded(stream);

            stream.CanExpand = canExpand && stream.IsInTile;
        }
    }

    // Raised on a thread of the track, and the pixels are only valid during the call
    private void OnVideoFrame(int userId, MediaSourceType source, RawVideoFrame frame)
    {
        var streams = source == MediaSourceType.Camera ? _cameraStreamsByUser : _screenStreamsByUser;
        if (streams.TryGetValue(userId, out var stream))
            stream.PushFrame(frame);
    }

    // Raised on any thread
    private void OnVideoSurface(int userId, MediaSourceType source, IVideoSurface? surface)
    {
        if (source is not (MediaSourceType.Screen or MediaSourceType.Camera))
            return;

        var surfaces = source == MediaSourceType.Camera ? _cameraSurfaces : _screenSurfaces;
        var streams = source == MediaSourceType.Camera ? _cameraStreamsByUser : _screenStreamsByUser;

        if (surface == null)
            surfaces.TryRemove(userId, out _);
        else
            surfaces[userId] = surface;

        if (streams.TryGetValue(userId, out var stream))
            stream.PushSurface(surface);
    }

    // Raised on a thread of the track
    private void OnVideoDecoding(int userId, MediaSourceType source, VideoDecoding decoding)
    {
        if (decoding.IsStopped && source is MediaSourceType.Screen or MediaSourceType.Camera)
            NotifyDecodingStopped(userId, source, decoding);

        if (source == MediaSourceType.Camera)
        {
            _cameraDecodings[userId] = decoding;
            if (_cameraStreamsByUser.TryGetValue(userId, out var camera))
                camera.PushDecoding(decoding);
            return;
        }
        if (source != MediaSourceType.Screen)
            return;

        _screenDecodings[userId] = decoding;

        if (_screenStreamsByUser.TryGetValue(userId, out var stream))
            stream.PushDecoding(decoding);
    }

    // The decoder stopped for good: told once, nothing takes its place
    private void NotifyDecodingStopped(int userId, MediaSourceType source, VideoDecoding decoding) =>
        Dispatcher.UIThread.Post(() =>
        {
            if (IsClosed)
                return;

            var streams = source == MediaSourceType.Camera ? _cameraStreamsByUser : _screenStreamsByUser;
            var user = streams.TryGetValue(userId, out var stream) ? stream.DisplayedName : userId.ToString();

            NotifyBroadcastError(Strings.Format("hybrid.screen.decoderStopped", ("user", user),
                ("name", VideoElementNames.Of(decoding.Decoder)),
                ("reason", decoding.FailureReason ?? Strings.Get("hybrid.screen.stats.noReason"))));
        });
}
