using System.Windows.Input;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reactive.Linq;
using Client.Analyzers.Streams;
using Client.Application.Coordinator.Users;
using Client.Core.Media;
using Client.Core.Sessions.Hybrid;
using Client.Core.Users;
using Client.Avalonia.Controls.Media;
using Client.Services;
using ReactiveUI;
using Shared.Enums.WebRTC;
using Shared.Models.Media;

using RxVoid = ReactiveUI.Primitives.RxVoid;

namespace Client.ViewModels.Sessions.Hybrid;

/// <summary>
/// The screen one user shows: a card that offers to watch it, or its picture once it is watched.
/// </summary>
public sealed class ScreenStreamVM : ReactiveObject, IVolumeControl
{
    // The views that draw the picture where it can be seen; a view that takes over may tell before the one it
    // takes over from stops
    private readonly HashSet<object> _shownBy = [];
    private readonly IPeerPlaybackService _playbackService;

    // Started with the first reading after watching starts
    private StreamHealthAnalyzer? _analyzer;

    // The first reading of the transport covers the time before watching started, and is left out
    private bool _isTransportRead;

    // Set while the settings come from the service, so they are not sent back to it
    private bool _isApplyingPlayback;
    private volatile VideoDecoding? _decoding;
    private volatile IVideoSurface? _surface;

    /// <summary>Told when <see cref="IsPictureShown"/> changes.</summary>
    public Action<ScreenStreamVM>? PictureShownChanged { get; init; }

    public int UserId { get; }
    public MediaSourceType SourceType { get; init; } = MediaSourceType.Screen;

    /// <summary>Whether the statistics over the picture of this stream are expanded.</summary>
    public StreamPerfOverlay.PerfExpansion PerfExpansion { get; } = new();
    public bool IsCamera => SourceType == MediaSourceType.Camera;

    /// <summary>Drawing on the screen; null for a camera.</summary>
    public StreamDrawingVM? Drawing { get; init; }

    /// <summary>The pencil has its place in the bar: there is a picture to draw on, or it is ours to decide who draws.</summary>
    public bool HasPencil => Drawing != null && (IsSelf || IsWatched);
    public bool HasSoundControls => !IsSelf && !IsCamera;

    /// <summary>What is shown, a screen or a camera, as the key of its icon.</summary>
    public string KindIconKey => IsCamera ? "VideoCameraIcon" : "ScreenShareIcon";
    public string SharingLabel => Client.Avalonia.Localization.Strings.Get(IsCamera ? "camera.sharing" : "hybrid.screen.sharing");

    /// <summary>The codec the screen or the camera is sent in.</summary>
    public WebRTCVideoCodecs Codec
    {
        get;
        set
        {
            if (field == value)
                return;

            field = value;
            this.RaisePropertyChanged(nameof(KindHint));
            this.RaisePropertyChanged(nameof(WatchBlockText));
        }
    }

    /// <summary>The name of <see cref="Codec"/>, such as "H.264".</summary>
    public string CodecName => Codec.ToVideoCodec().DisplayName();

    /// <summary>What is shown and with which codec, told over the icon of its kind.</summary>
    public string KindHint => $"{SharingLabel} · {CodecName}" +
                              (AudienceNote == null ? "" : $"\n{AudienceNote}");

    public string OwnLabel => Client.Avalonia.Localization.Strings.Get(IsCamera ? "camera.own" : "hybrid.screen.own");

    /// <summary>
    /// Our own screen, watched as a local preview.
    /// </summary>
    public bool IsSelf { get; }

    /// <summary>Remote viewers, shared by the avatar group and the complete audience list.</summary>
    public IReadOnlyList<ScreenViewerItem> Viewers
    {
        get;
        private set => this.RaiseAndSetIfChanged(ref field, value);
    } = [];

    public string DisplayedName
    {
        get;
        set => this.RaiseAndSetIfChanged(ref field, value);
    }

    /// <summary>
    /// The avatar of the user who shows the screen.
    /// </summary>
    public string? AvatarUrl
    {
        get;
        set => this.RaiseAndSetIfChanged(ref field, value);
    }

    /// <summary>Why the picture cannot be watched here; None when it can.</summary>
    public VideoWatchBlock WatchBlock
    {
        get;
        set
        {
            this.RaiseAndSetIfChanged(ref field, value);
            this.RaisePropertyChanged(nameof(IsWatchBlocked));
            this.RaisePropertyChanged(nameof(WatchBlockText));
        }
    }

    public bool IsWatchBlocked => WatchBlock != VideoWatchBlock.None;

    /// <summary>Why the picture cannot be watched, for the tile; null when it can.</summary>
    public string? WatchBlockText => MediaBlockMessages.Get(WatchBlock, Codec.ToVideoCodec());

    /// <summary>How many of the participants cannot play our own picture in its codec; null when all can.</summary>
    public string? AudienceNote
    {
        get;
        set
        {
            this.RaiseAndSetIfChanged(ref field, value);
            this.RaisePropertyChanged(nameof(KindHint));
        }
    }

    /// <summary>
    /// The screen is received and drawn.
    /// </summary>
    public bool IsWatched
    {
        get;
        set
        {
            if (field == value)
                return;

            this.RaiseAndSetIfChanged(ref field, value);
            this.RaisePropertyChanged(nameof(HasPencil));

            if (!value)
                Drawing?.PutPencilAway();

            // What was wrong with the stream before tells nothing about it once watched again
            ForgetIssues();
        }
    }

    /// <summary>
    /// The picture is drawn somewhere that can be seen now: not hidden, minimized or covered by another
    /// screen. Told by the views that draw the stream (<see cref="SetShownBy"/>); a stream nobody sees is paused.
    /// </summary>
    public bool IsPictureShown
    {
        get;
        private set
        {
            if (field == value)
                return;

            this.RaiseAndSetIfChanged(ref field, value);

            // A paused stream gets no frames, which tells nothing about how it fares
            ForgetIssues();
            PictureShownChanged?.Invoke(this);
        }
    }

    /// <summary>Where the picture is drawn: on its tile, in a window of its own, or in picture in picture.</summary>
    public StreamPlacement Placement
    {
        get;
        set
        {
            if (field == value)
                return;

            this.RaiseAndSetIfChanged(ref field, value);
            this.RaisePropertyChanged(nameof(IsInTile));
            this.RaisePropertyChanged(nameof(IsInWindow));
            this.RaisePropertyChanged(nameof(IsInPictureInPicture));
            this.RaisePropertyChanged(nameof(PlacementLabel));
        }
    }

    public bool IsInTile => Placement == StreamPlacement.Tile;
    public bool IsInWindow => Placement == StreamPlacement.Window;
    public bool IsInPictureInPicture => Placement == StreamPlacement.PictureInPicture;

    /// <summary>What the tile says while the picture is drawn elsewhere.</summary>
    public string PlacementLabel => Client.Avalonia.Localization.Strings.Get(IsInPictureInPicture
        ? "hybrid.screen.inPictureInPicture"
        : "hybrid.screen.inWindow");

    /// <summary>The picture can go into a window of its own: only on the desktop.</summary>
    public bool CanPopOut { get; init; }

    /// <summary>Moves the picture to another place; the session decides what else changes with it.</summary>
    public Action<ScreenStreamVM, StreamPlacement>? RequestPlacement { get; init; }

    /// <summary>
    /// What is wrong with the stream, watched or our own: for the badges over the picture and its statistics.
    /// </summary>
    public IReadOnlyList<StreamIssue> Issues
    {
        get;
        internal set => this.RaiseAndSetIfChanged(ref field, value);
    } = [];

    /// <summary>
    /// Reads the counters of the frames the picture got, or null while nothing draws it. Set by the
    /// view that draws the stream, which alone knows how many of them it dropped.
    /// </summary>
    public Func<FrameStats?>? ReadFrameStats { get; set; }

    /// <summary>
    /// Told the height the picture is drawn at, in pixels, by the view that draws the stream. Set for
    /// our own screen, whose preview is then made no larger than it is seen.
    /// </summary>
    public Action<int>? PictureHeightChanged { get; set; }

    /// <summary>
    /// The server was asked to start or stop the stream and has not answered yet.
    /// </summary>
    public bool IsBusy
    {
        get;
        set => this.RaiseAndSetIfChanged(ref field, value);
    }

    /// <summary>
    /// The picture takes the whole surface and the other screens are hidden behind it.
    /// </summary>
    public bool IsExpanded
    {
        get;
        set => this.RaiseAndSetIfChanged(ref field, value);
    }

    /// <summary>
    /// There is another screen to expand this one over. The only screen has the whole surface as it is.
    /// </summary>
    public bool CanExpand
    {
        get;
        set => this.RaiseAndSetIfChanged(ref field, value);
    }

    /// <summary>
    /// Another screen is expanded.
    /// </summary>
    public bool IsHidden
    {
        get;
        set => this.RaiseAndSetIfChanged(ref field, value);
    }

    /// <summary>
    /// The stream ended and its tile is playing its leave animation; it is removed from the list
    /// right after it.
    /// </summary>
    public bool IsLeaving
    {
        get;
        set => this.RaiseAndSetIfChanged(ref field, value);
    }

    // Playback of the sound of the screen, applied locally only; the voice of the user is set apart
    public double Volume
    {
        get;
        set
        {
            this.RaiseAndSetIfChanged(ref field, value);
            this.RaisePropertyChanged(nameof(VolumePercentText));
            this.RaisePropertyChanged(nameof(IsAmplified));
            PublishPlayback();
        }
    } = PeerPlayback.Default.Volume;

    // Linear gain shown as percent: 1.0 is 100%, the slider goes up to 200%
    public string VolumePercentText => $"{Math.Round(Volume * 100)}%";

    // Above 100% the sound is amplified past the original
    public bool IsAmplified => Math.Round(Volume * 100) > 100;

    public bool IsMuted
    {
        get;
        set
        {
            this.RaiseAndSetIfChanged(ref field, value);
            PublishPlayback();
        }
    }

    /// <summary>The screen is watched with its sound.</summary>
    public bool IsWatchedWithSound { get; set; }

    /// <summary>The sound of the screen is heard: it has one, not silenced here. Any thread.</summary>
    public bool IsSoundHeard => IsWatchedWithSound && !IsMuted && Volume > 0;
    public double MaxVolume => PeerPlayback.MaxVolume;
    public string StopSharingLabel => Client.Avalonia.Localization.Strings.Get(IsCamera ? "camera.stop" : "hybrid.screen.stop");

    /// <summary>How the screen is decoded, as last reported; null before its first frame.</summary>
    public VideoDecoding? Decoding => _decoding;

    /// <summary>
    /// The picture of the stream where the platform decodes and draws it itself instead of raising
    /// <see cref="FrameReady"/>, as the browser does; null otherwise.
    /// </summary>
    public IVideoSurface? Surface => _surface;

    /// <summary>The latest window of the statistics of the screen, for a tile that shows it later.</summary>
    public (StreamPerf? Stream, NetworkPerf? Network) Perf { get; private set; }

    public ReactiveCommand<RxVoid, RxVoid> WatchCommand { get; }
    public ReactiveCommand<RxVoid, RxVoid> StopWatchingCommand { get; }
    public ReactiveCommand<RxVoid, RxVoid> ToggleExpandCommand { get; }
    public ReactiveCommand<RxVoid, RxVoid> PopOutCommand { get; }
    public ReactiveCommand<RxVoid, RxVoid> PictureInPictureCommand { get; }
    public ReactiveCommand<RxVoid, RxVoid> ReturnToTileCommand { get; }

    /// <summary>Picks another source for our own stream: another screen or window. Only on our own screen</summary>
    public ICommand? ChangeSourceCommand { get; init; }

    /// <summary>Stops sending our own stream, a screen or a camera. Only on our own tile</summary>
    public ICommand? StopSharingCommand { get; init; }

    /// <summary>Asked to bring the window the picture is drawn in to the front; the window listens.</summary>
    public event Action<ScreenStreamVM>? WindowActivationRequested;

    /// <summary>
    /// Raised for every frame while the screen is watched, on a thread of its track. The pixels are
    /// only valid during the call.
    /// </summary>
    public event Action<RawVideoFrame>? FrameReady;

    /// <summary>
    /// Raised when the decoder of the screen reports how it decodes, on a thread of its track.
    /// </summary>
    public event Action<VideoDecoding>? DecodingChanged;

    /// <summary>
    /// Raised when the picture the platform draws itself comes or goes, on any thread; see <see cref="Surface"/>.
    /// </summary>
    public event Action<IVideoSurface?>? SurfaceChanged;

    /// <summary>
    /// The stream ended or is no longer watched, so its last frame must not stay on the tile.
    /// </summary>
    public event Action? Cleared;

    /// <summary>
    /// Raised with every window of the statistics of the media that this device measured of the
    /// screen, on the UI thread; null parts while the transport reports none of it.
    /// </summary>
    public event Action<StreamPerf?, NetworkPerf?>? PerfChanged;

    /// <param name="setWatched">Starts or stops watching this screen.</param>
    /// <param name="toggleExpand">Expands this screen over the others, or brings them back.</param>
    public ScreenStreamVM(int userId, bool isSelf, string displayedName, IPeerPlaybackService playbackService,
        Action<ScreenStreamVM, bool> setWatched, Action<ScreenStreamVM> toggleExpand)
    {
        UserId = userId;
        IsSelf = isSelf;
        DisplayedName = displayedName;
        _playbackService = playbackService;

        ApplyPlayback(playbackService.Get(userId, PeerAudioChannel.Screen));

        var isIdle = this.WatchProperty(nameof(IsBusy), stream => !stream.IsBusy);

        var canWatch = this.WatchProperties(nameof(IsBusy), nameof(WatchBlock))
            .Select(stream => !stream.IsBusy && stream.WatchBlock == VideoWatchBlock.None);

        WatchCommand = ReactiveCommand.Create(() => setWatched(this, true), canWatch);
        StopWatchingCommand = ReactiveCommand.Create(() => setWatched(this, false), isIdle);
        ToggleExpandCommand = ReactiveCommand.Create(() => toggleExpand(this),
            this.WatchProperty(nameof(CanExpand), stream => stream.CanExpand));
        PopOutCommand = ReactiveCommand.Create(() => RequestPlacement?.Invoke(this, StreamPlacement.Window));
        PictureInPictureCommand = ReactiveCommand.Create(() =>
            RequestPlacement?.Invoke(this, StreamPlacement.PictureInPicture));
        ReturnToTileCommand = ReactiveCommand.Create(() => RequestPlacement?.Invoke(this, StreamPlacement.Tile));
    }

    public void UpdateTexts()
    {
        this.RaisePropertyChanged(nameof(SharingLabel));
        this.RaisePropertyChanged(nameof(KindHint));
        this.RaisePropertyChanged(nameof(OwnLabel));
        this.RaisePropertyChanged(nameof(PlacementLabel));
        this.RaisePropertyChanged(nameof(WatchBlockText));
    }

    public void SetViewers(IEnumerable<ScreenViewerItem> viewers)
    {
        var updated = viewers.ToArray();
        if (!Viewers.SequenceEqual(updated))
            Viewers = updated;
    }

    /// <summary>Tells whether the picture a view draws can be seen now. UI thread.</summary>
    public void SetShownBy(object view, bool isShown)
    {
        if (isShown ? _shownBy.Add(view) : _shownBy.Remove(view))
            IsPictureShown = _shownBy.Count > 0;
    }

    public void RequestWindowActivation()
    {
        if (!IsInTile)
            WindowActivationRequested?.Invoke(this);
    }

    /// <summary>
    /// Shows settings of the sound of the screen loaded from the storage.
    /// </summary>
    public void ApplyPlayback(PeerPlayback playback)
    {
        _isApplyingPlayback = true;

        try
        {
            Volume = playback.Volume;
            IsMuted = playback.IsMuted;
        }
        finally
        {
            _isApplyingPlayback = false;
        }
    }

    public void ToggleMute() => IsMuted = !IsMuted;

    public void PushFrame(RawVideoFrame frame) => FrameReady?.Invoke(frame);

    public void PushSurface(IVideoSurface? surface)
    {
        _surface = surface;
        SurfaceChanged?.Invoke(surface);
    }

    public void PushDecoding(VideoDecoding decoding)
    {
        _decoding = decoding;
        DecodingChanged?.Invoke(decoding);
    }

    /// <summary>
    /// Takes a reading of the transport statistics into what is wrong with the stream.
    /// </summary>
    /// <param name="isAudioExpected">The screen is watched with its sound.</param>
    /// <param name="now">The time of the reading, on a clock that only goes forward.</param>
    public void Analyze(TransportStatsSample sample, bool isAudioExpected, TimeSpan now)
    {
        if (!IsWatched || !IsPictureShown)
            return;

        var analyzer = GetAnalyzer(now);

        if (!_isTransportRead)
        {
            _isTransportRead = true;
            return;
        }

        if (analyzer.Update(sample, ReadFrameStats?.Invoke(), isAudioExpected, now))
            Issues = analyzer.Issues;
    }

    /// <summary>Takes the part of a window of the statistics of the media that is about this screen.</summary>
    /// <param name="now">The time of the reading, on the clock of <see cref="Analyze"/>.</param>
    public void PushPerf(MediaPerfReport report, TimeSpan now)
    {
        var stream = IsSelf
            ? report.Streams.FirstOrDefault(perf => perf.IsOwn && perf.SourceType == SourceType)
            : report.Streams.FirstOrDefault(perf =>
                !perf.IsOwn && perf.UserId == UserId && perf.SourceType == SourceType);

        if (IsWatched && IsPictureShown)
        {
            var analyzer = GetAnalyzer(now);

            if (analyzer.UpdatePerf(stream, report.Network, now))
                Issues = analyzer.Issues;
        }

        Perf = (stream, report.Network);
        PerfChanged?.Invoke(stream, report.Network);
    }

    public void Clear() => Cleared?.Invoke();

    private void PublishPlayback()
    {
        if (_isApplyingPlayback || IsSelf || IsCamera)
            return;

        _playbackService.Set(UserId, PeerAudioChannel.Screen, new PeerPlayback(Volume, IsMuted));
    }

    private StreamHealthAnalyzer GetAnalyzer(TimeSpan now) =>
        _analyzer ??= new StreamHealthAnalyzer(UserId, now, SourceType, IsSelf);

    private void ForgetIssues()
    {
        _analyzer = null;
        _isTransportRead = false;
        Issues = [];
    }
}

/// <summary>Where the picture of a stream is drawn. It is never drawn in two places at once.</summary>
public enum StreamPlacement
{
    Tile,
    Window,
    PictureInPicture
}
