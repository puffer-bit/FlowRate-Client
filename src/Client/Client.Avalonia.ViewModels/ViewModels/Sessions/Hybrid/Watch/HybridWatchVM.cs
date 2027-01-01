using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Linq;
using System.Reactive.Linq;
using System.Threading.Tasks;
using Avalonia.Threading;
using Client.Application.Coordinator.Users;
using Client.Application.Ports;
using Client.Application.Sessions.Hybrid;
using Client.Application.Sounds;
using Client.Avalonia.Controls.Media;
using Client.Avalonia.Localization;
using Client.Avalonia.Styles.Animation;
using Client.Core.Coordinator;
using Client.Core.Media;
using Client.Services;
using ReactiveUI;
using Shared.Models.Media;

using RxVoid = ReactiveUI.Primitives.RxVoid;

namespace Client.ViewModels.Sessions.Hybrid;

/// <summary>
/// Every picture on the surface of the session: the screens and cameras of the others and the tiles of our own.
/// Watching them, keeping them through a restart of the share, expanding one, popping one out into a window,
/// and who is watching our screen.
/// </summary>
public sealed partial class HybridWatchVM : ReactiveObject, IDisposable
{
    // How long a screen may take to come back on its new track before we stop waiting for it
    private static readonly TimeSpan ScreenRestartTimeout = TimeSpan.FromSeconds(30);

    private readonly HybridSessionContext _context;
    private readonly IHybridSession _session;
    private readonly HybridSessionConnection _connection;
    private readonly ReactiveCommand<RxVoid, RxVoid> _toggleScreen;
    private readonly ReactiveCommand<RxVoid, RxVoid> _changeScreen;
    private readonly ReactiveCommand<RxVoid, RxVoid> _toggleCamera;
    private readonly HybridPeersVM _peers;
    private readonly HybridDrawingVM _drawing;
    private readonly HybridPopUpsVM _popUps;
    private readonly ISoundService _sounds;
    private readonly IPeerPlaybackService _playback;
    private readonly IScreenWatchService _screenWatch;
    private readonly IMediaCapabilities _mediaCapabilities;
    private readonly ScreenShareAudience _audience;
    private readonly EventSubscriptions _subscriptions = new();

    // The same tiles as in Streams, by user. The video tracks read these from their own threads
    private readonly ConcurrentDictionary<int, ScreenStreamVM> _screensByUser = new();
    private readonly ConcurrentDictionary<int, ScreenStreamVM> _camerasByUser = new();

    // The last decoder report and surface of each user. A decoder reports once, on its first frame, and can
    // outlive a tile that gets removed and added again, or report before its tile exists
    private readonly ConcurrentDictionary<int, VideoDecoding> _screenDecodings = new();
    private readonly ConcurrentDictionary<int, IVideoSurface> _screenSurfaces = new();
    private readonly ConcurrentDictionary<int, VideoDecoding> _cameraDecodings = new();
    private readonly ConcurrentDictionary<int, IVideoSurface> _cameraSurfaces = new();

    // Whose screens the user asked to watch, kept across a reconnect. UI thread only
    private readonly HashSet<int> _wantedScreens = [];

    // Screens moving to a new track (new media settings): their tiles and last frames stay until it arrives
    private readonly HashSet<int> _restartingScreens = [];
    private readonly HashSet<int> _stoppedRestartingScreens = [];

    private int _screenRestartVersion;

    // The stream that went into picture in picture by itself when the page was left, and comes back with it
    private ScreenStreamVM? _autoPictureInPicture;

    /// <summary>
    /// The picture that takes the whole surface now, if any: the bar then offers to stop watching it
    /// in place of leaving the session.
    /// </summary>
    public ScreenStreamVM? ExpandedStream
    {
        get;
        private set => this.RaiseAndSetIfChanged(ref field, value);
    }

    /// <summary>The screens and cameras shown in the session, one tile each. None is watched until asked for.</summary>
    public ObservableCollection<ScreenStreamVM> Streams { get; } = new();

    /// <summary>
    /// The watched stream goes into picture in picture when the user switches to another page,
    /// and back onto its tile when they come back.
    /// </summary>
    public bool IsAutoPictureInPictureEnabled { get; set; }
    private int CurrentUserId => _context.CurrentUserId;

    /// <summary>Collapses the expanded picture right away and stops watching it.</summary>
    public ReactiveCommand<RxVoid, RxVoid> StopWatchingExpandedCommand { get; }

    public HybridWatchVM(HybridSessionContext context, IHybridSession session, HybridSessionConnection connection,
        HybridMyScreenVM myScreen, HybridMyCameraVM myCamera, HybridPeersVM peers, HybridPopUpsVM popUps, ISoundService sounds,
        IPeerPlaybackService playback, IScreenWatchService screenWatch, IMediaCapabilities mediaCapabilities,
        HybridDrawingVM drawing)
    {
        _context = context;
        _session = session;
        _connection = connection;
        _toggleScreen = myScreen.ToggleCommand;
        _changeScreen = myScreen.ChangeCommand;
        _toggleCamera = myCamera.ToggleCommand;
        StopWatchingExpandedCommand = ReactiveCommand.Create(StopWatchingExpanded);
        _peers = peers;
        _drawing = drawing;
        _popUps = popUps;
        _sounds = sounds;
        _playback = playback;
        _screenWatch = screenWatch;
        _mediaCapabilities = mediaCapabilities;
        _audience = new ScreenShareAudience(context.Model.Id);

        Streams.CollectionChanged += OnStreamsChanged;

        // Frames are only valid during the call, and surfaces and decoder state are read on the track threads,
        // so these skip the bus and the UI thread
        _subscriptions
            .Add(() => session.VideoFrameReady += OnVideoFrame, () => session.VideoFrameReady -= OnVideoFrame)
            .Add(() => session.VideoSurfaceChanged += OnVideoSurface, () => session.VideoSurfaceChanged -= OnVideoSurface)
            .Add(() => session.VideoDecodingChanged += OnVideoDecoding, () => session.VideoDecodingChanged -= OnVideoDecoding);
    }

    /// <summary>How long a screen or camera nobody sees is still decoded; null to keep decoding while it's hidden.</summary>
    public void SetHiddenStreamDecodeStop(TimeSpan? delay) => _session.SetHiddenVideoDecodeStop(delay);

    /// <summary>The session page is shown in the main window, or another page is. UI thread.</summary>
    public void SetPageShown(bool isShown)
    {
        if (_context.IsClosed)
            return;

        if (isShown)
        {
            // Unless the user moved it meanwhile
            if (_autoPictureInPicture is { IsInPictureInPicture: true } returning && Streams.Contains(returning))
                SetPlacement(returning, StreamPlacement.Tile);

            _autoPictureInPicture = null;
            return;
        }

        if (!IsAutoPictureInPictureEnabled || !Core.ApplicationRuntime.SupportsStreamWindows)
            return;

        var candidates = Streams.Where(stream => stream is { IsWatched: true, IsLeaving: false }).ToList();

        // A stream in its own window is visible anyway
        if (candidates.Count == 0 || candidates.Any(stream => !stream.IsInTile))
            return;

        // The expanded one is what the user is looking at; otherwise someone else's screen first, then anything
        var target = candidates.FirstOrDefault(stream => stream.IsExpanded)
                     ?? candidates.FirstOrDefault(stream => stream is { IsSelf: false, IsCamera: false })
                     ?? candidates.FirstOrDefault(stream => !stream.IsSelf)
                     ?? candidates[0];

        SetPlacement(target, StreamPlacement.PictureInPicture);
        _autoPictureInPicture = target;
    }

    public void Dispose()
    {
        _subscriptions.Dispose();
        foreach (var stream in Streams)
            ForgetWatchBlock(stream.UserId, stream.SourceType);
    }

    private void UpdateStreamNames(int userId)
    {
        UpdateScreenViewers();

        foreach (var stream in new[] { _screensByUser.GetValueOrDefault(userId), _camerasByUser.GetValueOrDefault(userId) })
        {
            if (stream == null)
                continue;

            stream.DisplayedName = _peers.ResolveDisplayedName(userId);
            stream.AvatarUrl = _peers.ResolveAvatarUrl(userId);
        }
    }

    private void ApplyScreenShareChanged(int userId, bool isSharing)
    {
        if (_context.IsClosed)
            return;

        var isRestarting = _restartingScreens.Contains(userId);

        if (isRestarting && !isSharing)
        {
            _stoppedRestartingScreens.Add(userId);
            return;
        }

        _peers.List.UpdateScreenShare(userId, isSharing);
        _stoppedRestartingScreens.Remove(userId);

        // Our own share plays its sound where it's started and stopped; a repeated report changes nothing
        if (!isRestarting && userId != CurrentUserId && !_peers.IsBlocked(userId) && _screensByUser.ContainsKey(userId) != isSharing)
            _sounds.Play(isSharing ? SoundEvent.ScreenShareStart : SoundEvent.ScreenShareStop);

        if (!isSharing)
        {
            RemoveScreenStream(userId);
            return;
        }

        AddScreenStream(userId);

        // A share started again may come in another codec or profile
        if (_screensByUser.TryGetValue(userId, out var shown))
        {
            UpdateStreamInfo(shown);
            UpdateAudienceNotes();
        }

        if (isRestarting && _restartingScreens.Remove(userId) && _wantedScreens.Contains(userId) && shown != null)
            WatchAgain(shown);
    }

    // Watches a share that came back, or says why we can't: it may be in another codec now
    private void WatchAgain(ScreenStreamVM stream)
    {
        if (stream is { IsWatchBlocked: true, WatchBlockText: { } reason })
        {
            // Its last picture doesn't stay, and the connection doesn't ask for the new one
            _ = SetScreenWatchedAsync(stream.UserId, false);
            ApplyScreenWatchChanged(stream.UserId, false);
            _popUps.ShowBroadcastError($"{stream.DisplayedName}: {reason}");
        }
        else
            _ = SetScreenWatchedAsync(stream.UserId, true);
    }

    // Keeps the screens, expanded ones included, until their new tracks arrive
    private void RememberRestartingScreens(params int[] screens)
    {
        var version = ++_screenRestartVersion;

        foreach (var userId in screens)
            _restartingScreens.Add(userId);

        // A sharer whose client doesn't restart its screen keeps it, and we stop waiting
        DispatcherTimer.RunOnce(() =>
        {
            if (_context.IsClosed || version != _screenRestartVersion)
                return;

            foreach (var userId in _restartingScreens.ToArray())
            {
                _restartingScreens.Remove(userId);

                if (_stoppedRestartingScreens.Remove(userId))
                {
                    _peers.List.UpdateScreenShare(userId, false);
                    RemoveScreenStream(userId);
                }
            }
        }, ScreenRestartTimeout);
    }

    private void ForgetScreenRestart(int userId)
    {
        _restartingScreens.Remove(userId);
        _stoppedRestartingScreens.Remove(userId);
    }

    private void AddScreenStream(int userId)
    {
        _sharedScreens.Add(userId);
        if (_peers.IsBlocked(userId))
            return;

        if (_screensByUser.ContainsKey(userId))
            return;

        var stream = CreateStream(userId, MediaSourceType.Screen, _session.IsWatchingScreen(userId),
            (target, isWatched) => _ = SetScreenWatchedAsync(target.UserId, isWatched));

        if (stream.IsSelf)
            stream.PictureHeightChanged = height => _session.SetScreenPreviewHeight(height);

        _screensByUser[userId] = stream;

        // Nobody sees it until a view draws it
        _session.SetVideoShown(userId, MediaSourceType.Screen, stream.IsPictureShown);

        // After the stream is in the map, so a report arriving right now isn't missed by both
        if (_screenDecodings.TryGetValue(userId, out var decoding))
            stream.PushDecoding(decoding);
        if (_screenSurfaces.TryGetValue(userId, out var surface))
            stream.PushSurface(surface);

        Streams.Add(stream);
        UpdateScreenViewers();
        UpdateCanExpand();
    }

    private void RemoveScreenStream(int userId)
    {
        _sharedScreens.Remove(userId);
        _wantedScreens.Remove(userId);
        _connection.ForgetScreenWatch(userId);

        if (!_screensByUser.TryRemove(userId, out var stream))
            return;

        ForgetWatchBlock(userId, MediaSourceType.Screen);
        RemoveStreamTile(stream);
    }

    /// <summary>Starts or stops watching someone's screen, from its tile or from a list of peers.</summary>
    private async Task SetScreenWatchedAsync(int userId, bool isWatched)
    {
        if (_context.IsClosed || !_screensByUser.TryGetValue(userId, out var stream) || stream.IsBusy)
            return;

        // A picture this device can't decode isn't asked for
        if (isWatched && stream.IsWatchBlocked)
            return;

        if (isWatched)
            _wantedScreens.Add(userId);
        else
        {
            _wantedScreens.Remove(userId);

            // Stopped by the user, so its window goes too. One lost with the transport keeps its window
            // and shows up there again once it's watched again
            SetPlacement(stream, StreamPlacement.Tile);
        }

        stream.IsBusy = true;

        RequestResult result;

        try
        {
            // The connection remembers it and watches again after a reconnect
            result = await _connection.SetScreenWatchAsync(userId, isWatched);
        }
        finally
        {
            stream.IsBusy = false;
        }

        if (_context.IsClosed || result.IsSuccess)
            return;

        if (isWatched)
            _wantedScreens.Remove(userId);

        ApplyScreenWatchChanged(userId, false);

        // Rejections are reported by the main window
        if (isWatched && !result.IsRejected)
            _popUps.ShowBroadcastError(Strings.Format("hybrid.screen.watchFailed", ("reason", result)));
    }

    private void ApplyScreenWatchChanged(int userId, bool isWatched)
    {
        if (_context.IsClosed || !_screensByUser.TryGetValue(userId, out var stream))
            return;

        // A track being replaced is a short pause, not a reason to close the screen
        if (!isWatched && _restartingScreens.Contains(userId) && _wantedScreens.Contains(userId))
            return;

        stream.IsWatchedWithSound = isWatched && _session.HasWatchedScreenAudio(userId);
        stream.IsWatched = isWatched;

        if (isWatched)
            return;

        if (stream.IsExpanded)
            ToggleExpanded(stream);

        stream.Clear();
    }

    private void UpdateScreenViewers()
    {
        foreach (var stream in Streams.Where(stream => !stream.IsCamera))
            stream.SetViewers(_audience.GetViewers(stream.UserId)
                .Select(userId => new ScreenViewerItem(userId, _peers.ResolveDisplayedName(userId), _peers.ResolveAvatarUrl(userId)))
                .OrderBy(viewer => viewer.Username, StringComparer.CurrentCultureIgnoreCase)
                .ThenBy(viewer => viewer.UserId));
    }

    private void ApplyCameraChanged(int userId, bool isActive)
    {
        if (_context.IsClosed)
            return;

        if (!isActive)
        {
            RemoveCameraStream(userId);
            return;
        }

        _activeCameras.Add(userId);
        if (_camerasByUser.ContainsKey(userId) || _peers.IsBlocked(userId))
            return;

        var stream = CreateStream(userId, MediaSourceType.Camera, _session.IsWatchingCamera(userId), SetCameraWatched);
        _camerasByUser[userId] = stream;
        _session.SetVideoShown(userId, MediaSourceType.Camera, stream.IsPictureShown);

        if (_cameraDecodings.TryGetValue(userId, out var decoding))
            stream.PushDecoding(decoding);
        if (_cameraSurfaces.TryGetValue(userId, out var surface))
            stream.PushSurface(surface);

        Streams.Add(stream);
        UpdateCanExpand();
        UpdateAudienceNotes();
    }

    // From the tile or from a list of peers
    private void SetCameraWatched(ScreenStreamVM stream, bool isWatched)
    {
        // We don't take its track, so there would be nothing to show
        if (isWatched && stream.IsWatchBlocked)
            return;

        _connection.SetCameraWatch(stream.UserId, isWatched);
        stream.IsWatched = isWatched;

        if (isWatched)
            return;

        SetPlacement(stream, StreamPlacement.Tile);
        if (stream.IsExpanded)
            ToggleExpanded(stream);
        stream.Clear();
    }

    private void RemoveCameraStream(int userId)
    {
        _activeCameras.Remove(userId);
        _cameraDecodings.TryRemove(userId, out _);

        if (!_camerasByUser.TryRemove(userId, out var stream))
            return;

        ForgetWatchBlock(userId, MediaSourceType.Camera);
        RemoveStreamTile(stream);
    }

    private ScreenStreamVM CreateStream(int userId, MediaSourceType source, bool isWatched,
        Action<ScreenStreamVM, bool> setWatched)
    {
        var isSelf = userId == CurrentUserId;
        var stream = new ScreenStreamVM(userId, isSelf, _peers.ResolveDisplayedName(userId), _playback, setWatched,
            ToggleExpanded)
        {
            SourceType = source,
            Drawing = source == MediaSourceType.Screen ? _drawing.For(userId) : null,
            AvatarUrl = _peers.ResolveAvatarUrl(userId),
            PictureShownChanged = OnPictureShownChanged,
            CanPopOut = Core.ApplicationRuntime.SupportsStreamWindows,
            RequestPlacement = OnPlacementRequested,
            // Some other picture is expanded over the surface right now
            IsHidden = Streams.Any(other => other.IsExpanded),
            IsWatched = isWatched,
            IsWatchedWithSound = isWatched && source == MediaSourceType.Screen && _session.HasWatchedScreenAudio(userId),
            // Our own tile changes or stops what we send with the same commands as the status bar
            ChangeSourceCommand = isSelf && source == MediaSourceType.Screen ? _changeScreen : null,
            StopSharingCommand = !isSelf ? null
                : source == MediaSourceType.Screen ? _toggleScreen : _toggleCamera
        };

        UpdateStreamInfo(stream);
        return stream;
    }

    // How the picture is said to be sent, and whether that and our video settings let us watch it:
    // shown on its tile and in the lists of peers
    private void UpdateStreamInfo(ScreenStreamVM stream)
    {
        var info = _session.GetVideoStream(stream.UserId, stream.SourceType);
        var codec = info.Codec.ToVideoCodec();

        stream.Codec = info.Codec;
        stream.WatchBlock = stream.IsSelf
            ? VideoWatchBlock.None
            : _mediaCapabilities.GetWatchBlock(codec, info.Profile, HybridBroadcastGate.SettingsOf(stream.SourceType));
        _screenWatch.SetBlock(_context.Model.Id, stream.UserId, stream.SourceType, stream.WatchBlock, codec);
    }

    private void ForgetWatchBlock(int userId, MediaSourceType source) =>
        _screenWatch.SetBlock(_context.Model.Id, userId, source, VideoWatchBlock.None, default);

    /// <summary>Shows on our own tiles who can't watch them. Runs when the peers or our codecs change.</summary>
    private void UpdateAudienceNotes()
    {
        foreach (var stream in Streams.Where(stream => stream.IsSelf))
        {
            var codec = stream.Codec.ToVideoCodec();
            stream.AudienceNote = MediaBlockMessages.CannotDecode(_peers.CountCannotDecode(codec), codec);
        }
    }

    // Only the stream in the map speaks for its user, not one that is still fading out after the share stopped
    private void OnPictureShownChanged(ScreenStreamVM stream)
    {
        var streams = stream.IsCamera ? _camerasByUser : _screensByUser;

        if (!_context.IsClosed && streams.TryGetValue(stream.UserId, out var current) && ReferenceEquals(current, stream))
            _session.SetVideoShown(stream.UserId, stream.SourceType, stream.IsPictureShown);
    }

    private void RemoveStreamTile(ScreenStreamVM stream)
    {
        // Its window closes right away; the tile fades out with the last frame
        SetPlacement(stream, StreamPlacement.Tile);

        // Nothing to fade while another screen covers this one. It goes before the last screen is
        // un-expanded, which would otherwise show it again just for the fade
        if (stream.IsHidden)
        {
            stream.Clear();
            Streams.Remove(stream);
            UpdateCanExpand();
            return;
        }

        if (stream.IsExpanded)
            ToggleExpanded(stream);

        UpdateCanExpand();

        // The tile fades out with its last frame still on it, and is only removed after that
        stream.IsLeaving = true;
        DispatcherTimer.RunOnce(() =>
        {
            stream.Clear();
            Streams.Remove(stream);
        }, Presence.LeaveTime);
    }

    // Lets one picture take the whole surface, or brings the others back
    private void ToggleExpanded(ScreenStreamVM stream)
    {
        // A double click on the picture gets here past the command
        if (stream is { IsExpanded: false, CanExpand: false })
            return;

        var isExpanded = !stream.IsExpanded;

        foreach (var other in Streams)
        {
            other.IsExpanded = isExpanded && other == stream;
            other.IsHidden = isExpanded && other != stream;
        }
    }

    private void StopWatchingExpanded()
    {
        if (ExpandedStream is not { } stream)
            return;

        if (stream.IsExpanded)
            ToggleExpanded(stream);
        stream.StopWatchingCommand.Execute().Subscribe();
    }

    // The picture that fills the surface: the expanded one, or the only tile there is, as long as it's watched
    private void UpdateExpandedStream()
    {
        // Only a watched picture: a card has nothing to stop
        var tiles = Streams.Where(stream => stream is { IsInTile: true, IsLeaving: false }).ToList();
        var shown = tiles.FirstOrDefault(stream => stream.IsExpanded) ?? (tiles is [var only] ? only : null);
        ExpandedStream = shown is { IsWatched: true } ? shown : null;
    }

    private void OnStreamsChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        foreach (var stream in e.OldItems?.OfType<ScreenStreamVM>() ?? [])
            stream.PropertyChanged -= OnStreamPropertyChanged;
        foreach (var stream in e.NewItems?.OfType<ScreenStreamVM>() ?? [])
            stream.PropertyChanged += OnStreamPropertyChanged;
        UpdateExpandedStream();
    }

    private void OnStreamPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(ScreenStreamVM.IsExpanded) or nameof(ScreenStreamVM.IsWatched)
            or nameof(ScreenStreamVM.Placement) or nameof(ScreenStreamVM.IsInTile) or nameof(ScreenStreamVM.IsLeaving))
            UpdateExpandedStream();
    }

    // A picture can be expanded while there's another one to hide behind it. The last one left
    // gets un-expanded: it has the whole surface anyway
    private void UpdateCanExpand()
    {
        var streams = _screensByUser.Values.Concat(_camerasByUser.Values).ToList();

        // A picture in its own window takes no room on the surface
        var canExpand = streams.Count(stream => stream.IsInTile) > 1;

        foreach (var stream in streams)
        {
            if (stream.IsExpanded && (!canExpand || !stream.IsInTile))
                ToggleExpanded(stream);

            stream.CanExpand = canExpand && stream.IsInTile;
        }
    }

    // From the buttons of a tile or a window
    private void OnPlacementRequested(ScreenStreamVM stream, StreamPlacement placement)
    {
        if (_context.IsClosed || !Streams.Contains(stream) || stream.IsLeaving)
            return;

        // Once moved by hand, it no longer comes back with the page
        if (ReferenceEquals(_autoPictureInPicture, stream))
            _autoPictureInPicture = null;

        SetPlacement(stream, placement);
    }

    private void SetPlacement(ScreenStreamVM stream, StreamPlacement placement)
    {
        if (stream.Placement == placement)
            return;

        if (placement != StreamPlacement.Tile && !stream.CanPopOut)
            return;

        // An expanded picture leaving its tile gives the surface back to the others
        if (placement != StreamPlacement.Tile && stream.IsExpanded)
            ToggleExpanded(stream);

        stream.Placement = placement;

        // Back on the surface, behind whatever is expanded there
        if (placement == StreamPlacement.Tile)
            stream.IsHidden = Streams.Any(other => other != stream && other.IsExpanded);

        UpdateCanExpand();
    }

    // Raised on a track thread, and the pixels are only valid during the call
    private void OnVideoFrame(int userId, MediaSourceType source, RawVideoFrame frame)
    {
        var streams = source == MediaSourceType.Camera ? _camerasByUser : _screensByUser;
        if (streams.TryGetValue(userId, out var stream))
            stream.PushFrame(frame);
    }

    // Raised on any thread
    private void OnVideoSurface(int userId, MediaSourceType source, IVideoSurface? surface)
    {
        if (source is not (MediaSourceType.Screen or MediaSourceType.Camera))
            return;

        var surfaces = source == MediaSourceType.Camera ? _cameraSurfaces : _screenSurfaces;
        var streams = source == MediaSourceType.Camera ? _camerasByUser : _screensByUser;

        if (surface == null)
            surfaces.TryRemove(userId, out _);
        else
            surfaces[userId] = surface;

        if (streams.TryGetValue(userId, out var stream))
            stream.PushSurface(surface);
    }

    // Raised on a track thread
    private void OnVideoDecoding(int userId, MediaSourceType source, VideoDecoding decoding)
    {
        if (source is not (MediaSourceType.Screen or MediaSourceType.Camera))
            return;

        if (decoding.IsStopped)
            NotifyDecodingStopped(userId, source, decoding);

        var decodings = source == MediaSourceType.Camera ? _cameraDecodings : _screenDecodings;
        var streams = source == MediaSourceType.Camera ? _camerasByUser : _screensByUser;

        decodings[userId] = decoding;
        if (streams.TryGetValue(userId, out var stream))
            stream.PushDecoding(decoding);
    }

    // The decoder stopped for good: we say so once, and nothing takes its place
    private void NotifyDecodingStopped(int userId, MediaSourceType source, VideoDecoding decoding) =>
        Dispatcher.UIThread.Post(() =>
        {
            if (_context.IsClosed)
                return;

            var streams = source == MediaSourceType.Camera ? _camerasByUser : _screensByUser;
            var user = streams.TryGetValue(userId, out var stream) ? stream.DisplayedName : userId.ToString();

            _popUps.ShowBroadcastError(Strings.Format("hybrid.screen.decoderStopped", ("user", user),
                ("name", VideoElementNames.Of(decoding.Decoder)),
                ("reason", decoding.FailureReason ?? Strings.Get("hybrid.screen.stats.noReason"))));
        });
}
