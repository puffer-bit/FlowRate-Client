using System.Collections.Generic;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Linq;
using Client.Avalonia.Localization;
using Client.Core.Settings;
using Client.Services;
using Client.ViewModels.Sessions.Hybrid;
using ReactiveUI;

namespace Client.ViewModels.Main;

/// <summary>
/// The special notices at the left of the status bar: the dev or release build, the modes of the launch, a winter build and the
/// streams of our session drawn in windows of their own. They go by priority, see <see cref="StatusNoticePriority"/>.
/// </summary>
public sealed partial class MainWindowVM
{
    private readonly HashSet<ScreenStreamVM> _trackedStreams = [];
    private ActiveHybridSessionVM? _noticeSession;

    public StatusNoticeVM DevBuildNotice { get; private set; } = null!;
    public StatusNoticeVM ReleaseBuildNotice { get; private set; } = null!;
    public StatusNoticeVM BrowserModeNotice { get; private set; } = null!;
    public StatusNoticeVM SafeModeNotice { get; private set; } = null!;
    public StatusNoticeVM MediaDisabledNotice { get; private set; } = null!;
    public StatusNoticeVM SoftwareRenderingNotice { get; private set; } = null!;
    public StatusNoticeVM DetachedStreamsNotice { get; private set; } = null!;
    public StatusNoticeVM WinterNotice { get; private set; } = null!;

    /// <summary>
    /// Whether this is a winter build: one made with the winter kit of the application icons, which says so by its
    /// IsWinterKit resource (Client.Avalonia.Assets/AppIcons/Headphones/Kit.axaml).
    /// </summary>
    public static bool IsWinterBuild =>
        global::Avalonia.Application.Current?.TryGetResource("IsWinterKit", null, out var isWinterKit) == true
        && isWinterKit is true;

    /// <summary>Whether the notices show their titles next to their icons, as the appearance settings say.</summary>
    public bool ShowStatusNoticeLabels
    {
        get;
        private set => this.RaiseAndSetIfChanged(ref field, value);
    } = StatusBarAppearance.NoticeStyle == StatusNoticeStyle.IconAndLabel;

    // After the commands they use are made
    private void CreateStatusNotices()
    {
        DevBuildNotice = new StatusNoticeVM(StatusNoticeLevel.Special, StatusNoticePriority.Special, "DevBuildIcon",
            () => Strings.Get("main.devBuild"), () => Strings.Get("main.devBuild.tip"), OpenAboutCommand, IsDevBuild)
        {
            Detail = BuildVersion
        };
        ReleaseBuildNotice = new StatusNoticeVM(StatusNoticeLevel.Release, StatusNoticePriority.Special, "DevBuildIcon",
            () => Strings.Get("main.releaseBuild"), () => Strings.Get("main.releaseBuild.tip"), OpenAboutCommand,
            !IsDevBuild)
        {
            Detail = BuildVersion
        };
        SafeModeNotice = new StatusNoticeVM(StatusNoticeLevel.Warning, StatusNoticePriority.Warning,
            "SafeModeNoticeIcon", () => Strings.Get("settings.mode.safe.title"), () => SafeModeText,
            ExplainSafeModeCommand, IsSafeMode);
        MediaDisabledNotice = new StatusNoticeVM(StatusNoticeLevel.Warning, StatusNoticePriority.Warning,
            "MediaDisabledNoticeIcon", () => Strings.Get("media.disabled.title"), () => MediaDisabledText,
            ExplainMediaDisabledCommand, IsMediaDisabled);
        SoftwareRenderingNotice = new StatusNoticeVM(StatusNoticeLevel.Warning, StatusNoticePriority.Warning,
            "SoftwareRenderingNoticeIcon", () => Strings.Get("settings.mode.software.title"),
            () => SoftwareRenderingText, ExplainSoftwareRenderingCommand, IsSoftwareRendering);
        BrowserModeNotice = new StatusNoticeVM(StatusNoticeLevel.Info, StatusNoticePriority.Info, "BrowserIcon",
            () => Strings.Get("settings.mode.browser.title"), () => BrowserModeText, null, IsBrowserMode)
        {
            OffersFullApp = true
        };
        // Only says so: no hover and nothing to click
        WinterNotice = new StatusNoticeVM(StatusNoticeLevel.Info, StatusNoticePriority.Info, "WinterNoticeIcon",
            () => Strings.Get("main.winterBuild"), () => "", null, IsWinterBuild);
        DetachedStreamsNotice = new StatusNoticeVM(StatusNoticeLevel.Hint, StatusNoticePriority.Hint,
            "PictureInPictureIcon", DetachedStreamsTitle, DetachedStreamsText,
            ReactiveCommand.Create(ShowDetachedStreams));

        StatusNotices =
        [
            .. new[]
                {
                    DevBuildNotice, ReleaseBuildNotice, SafeModeNotice, MediaDisabledNotice, SoftwareRenderingNotice, BrowserModeNotice,
                    WinterNotice, DetachedStreamsNotice
                }
                // Stable: within one priority the order above stays
                .OrderBy(notice => notice.Priority)
        ];

        // Held as long as the window, as the notices are
        StatusBarAppearance.Changed += () =>
            ShowStatusNoticeLabels = StatusBarAppearance.NoticeStyle == StatusNoticeStyle.IconAndLabel;
    }

    /// <summary>All the notices, shown or not, in their order on the bar: by priority.</summary>
    public IReadOnlyList<StatusNoticeVM> StatusNotices { get; private set; } = [];

    private IEnumerable<ScreenStreamVM> DetachedStreams =>
        _noticeSession?.Watch.Streams.Where(stream => !stream.IsInTile) ?? [];

    private string DetachedStreamsTitle()
    {
        var count = DetachedStreams.Count();
        return count == 1
            ? Strings.Get("main.streamDetached.one")
            : Strings.Format("main.streamDetached.many", ("count", count));
    }

    private string DetachedStreamsText()
    {
        var lines = DetachedStreams.Select(stream => Strings.Format(stream.IsInPictureInPicture
                ? "main.streamDetached.pictureInPicture"
                : "main.streamDetached.window", ("name", stream.DisplayedName)))
            .Append(Strings.Get("main.streamDetached.hint"));
        return string.Join("\n", lines);
    }

    private void ShowDetachedStreams()
    {
        foreach (var stream in DetachedStreams.ToList())
            stream.RequestWindowActivation();
    }

    // When the session we are in changes
    private void TrackDetachedStreams(ActiveHybridSessionVM? session)
    {
        if (ReferenceEquals(_noticeSession, session))
            return;

        if (_noticeSession != null)
            _noticeSession.Watch.Streams.CollectionChanged -= OnNoticeStreamsChanged;

        foreach (var stream in _trackedStreams)
            stream.PropertyChanged -= OnNoticeStreamPropertyChanged;
        _trackedStreams.Clear();

        _noticeSession = session;
        if (session != null)
        {
            session.Watch.Streams.CollectionChanged += OnNoticeStreamsChanged;
            SyncTrackedStreams();
        }

        UpdateDetachedStreamsNotice();
    }

    private void OnNoticeStreamsChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        SyncTrackedStreams();
        UpdateDetachedStreamsNotice();
    }

    private void SyncTrackedStreams()
    {
        var current = _noticeSession?.Watch.Streams.ToHashSet() ?? [];

        foreach (var gone in _trackedStreams.Where(stream => !current.Contains(stream)).ToList())
        {
            gone.PropertyChanged -= OnNoticeStreamPropertyChanged;
            _trackedStreams.Remove(gone);
        }

        foreach (var added in current.Where(stream => _trackedStreams.Add(stream)))
            added.PropertyChanged += OnNoticeStreamPropertyChanged;
    }

    private void OnNoticeStreamPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(ScreenStreamVM.Placement) or nameof(ScreenStreamVM.DisplayedName))
            UpdateDetachedStreamsNotice();
    }

    private void UpdateDetachedStreamsNotice()
    {
        var any = DetachedStreams.Any();

        // With none left the notice folds away still saying what it said, not "detached: 0"
        if (any)
            DetachedStreamsNotice.Refresh();

        DetachedStreamsNotice.IsShown = any;
    }
}
