using System;
using System.Threading;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;
using Client.Avalonia.Controls.Media;
using Client.Avalonia.Styles.Animation;
using Client.Core.Media;
using Client.ViewModels.Sessions.Hybrid;

namespace Client.Views.Sessions.Hybrid;

/// <summary>
/// Draws the picture of one stream, with its statistics and what is wrong with it: on its tile, or in a window
/// of its own. It draws while it is active and in a window, and tells the stream whether it can be seen, so
/// that a stream nobody sees is paused. A stream is drawn by one view at a time.
/// </summary>
public sealed partial class StreamPictureView : UserControl
{
    public static readonly StyledProperty<ScreenStreamVM?> StreamProperty =
        AvaloniaProperty.Register<StreamPictureView, ScreenStreamVM?>(nameof(Stream));

    public static readonly StyledProperty<bool> IsActiveProperty =
        AvaloniaProperty.Register<StreamPictureView, bool>(nameof(IsActive), true);

    public static readonly StyledProperty<bool> IsLargeProperty =
        AvaloniaProperty.Register<StreamPictureView, bool>(nameof(IsLarge));

    private const int PictureHeightStep = 180;

    // The stream whose frames are drawn here
    private ScreenStreamVM? _stream;
    private IDisposable? _shownWatch;
    private bool _isShown;

    // What this view gave the stream to read its frames, taken back only if no other view replaced it
    private readonly Func<FrameStats?> _readFrameStats;

    // What the stream was last told, in pixels
    private int _reportedHeight;

    // The size of the last frame, packed as width and height; written on the thread of the track
    private long _frameSize;

    public StreamPictureView()
    {
        InitializeComponent();

        _readFrameStats = () => Picture.Stats;
        SizeChanged += (_, _) => ArrangeOverlays();
        IssueBadges.SizeChanged += (_, _) => ArrangeOverlays();
        Perf.ReadFrames = () => Picture.Stats;
        Perf.ReadRoute = () => Picture.Route;
        Perf.ReadIssues = () => _stream?.Issues ?? [];
        Perf.ReadCodec = () => _stream?.CodecName;
        Perf.ReadPictureSize = () => FrameSize;

        Picture.PropertyChanged += (_, change) =>
        {
            if (change.Property == BoundsProperty)
                ReportPictureHeight();
        };
    }

    /// <summary>
    /// Raised with the width of the frames over their height when it changes, on the UI thread: a window of the
    /// picture alone takes its shape.
    /// </summary>
    public event Action<double>? AspectChanged;

    /// <summary>The width of the frames over their height, null before the first one.</summary>
    public double? Aspect => FrameSize is { } size ? (double)size.Width / size.Height : null;

    private (int Width, int Height)? FrameSize => Interlocked.Read(ref _frameSize) is var size and not 0
        ? ((int)(size >> 32), (int)size)
        : null;

    /// <summary>The stream to draw.</summary>
    public ScreenStreamVM? Stream
    {
        get => GetValue(StreamProperty);
        set => SetValue(StreamProperty, value);
    }

    /// <summary>Whether the stream is drawn here; a tile whose stream is in a window of its own is not.</summary>
    public bool IsActive
    {
        get => GetValue(IsActiveProperty);
        set => SetValue(IsActiveProperty, value);
    }

    /// <summary>The picture has a lot of room, as an expanded tile or a window: the statistics show it.</summary>
    public bool IsLarge
    {
        get => GetValue(IsLargeProperty);
        set => SetValue(IsLargeProperty, value);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);

        if (change.Property == StreamProperty || change.Property == IsActiveProperty)
            UpdateAttachment();
        else if (change.Property == IsLargeProperty)
            Perf.IsExpandedTile = IsLarge;
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);

        _shownWatch ??= ShownState.Watch(this, OnShownChanged);
        UpdateAttachment();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);

        // The stream outlives the view, and would keep it and its bitmap otherwise
        _shownWatch?.Dispose();
        _shownWatch = null;
        _isShown = false;
        Attach(null);
    }

    /// <summary>A picture narrower than this has no room for the statistics and the badges in a row.</summary>
    private const double SmallWidth = 460;

    // The statistics keep clear of the bar at the top edge, and of the badges where both do not fit in a row
    private void ArrangeOverlays()
    {
        var isSmall = Bounds.Width < SmallWidth;
        Perf.IsSmall = isSmall;

        var badges = isSmall && IssueBadges.Bounds.Height > 0 ? IssueBadges.Bounds.Height + 6 : 0;
        PerfScroller.Margin = new Thickness(8, 48, 8, 8 + badges);
        PerfScroller.MaxHeight = Math.Max(0, Bounds.Height - 56 - badges);
        PerfScroller.MaxWidth = isSmall
            ? double.PositiveInfinity
            : Math.Max(0, Bounds.Width - 24 - IssueBadges.Bounds.Width);
    }

    private void OnShownChanged(bool isShown)
    {
        _isShown = isShown;
        _stream?.SetShownBy(this, isShown);
    }

    private void UpdateAttachment() =>
        Attach(IsActive && TopLevel.GetTopLevel(this) != null ? Stream : null);

    private void Attach(ScreenStreamVM? stream)
    {
        if (ReferenceEquals(_stream, stream))
            return;

        if (_stream is { } previous)
        {
            previous.FrameReady -= OnFrame;
            previous.Cleared -= Picture.Clear;
            previous.DecodingChanged -= Picture.SetDecoding;
            previous.SurfaceChanged -= OnSurface;
            previous.PerfChanged -= Perf.SetPerf;

            if (previous.ReadFrameStats == _readFrameStats)
                previous.ReadFrameStats = null;

            previous.SetShownBy(this, false);
        }

        _stream = stream;
        _reportedHeight = 0;
        Interlocked.Exchange(ref _frameSize, 0);
        DrawingLayer.Aspect = null;
        DrawingLayer.Drawing = stream?.Drawing;
        Picture.Clear();
        Picture.SetDecoding(null);
        SetSurface(null);
        Perf.Expansion = stream?.PerfExpansion ?? new StreamPerfOverlay.PerfExpansion();
        Perf.Reset();

        if (stream == null)
            return;

        stream.FrameReady += OnFrame;
        stream.Cleared += Picture.Clear;
        stream.DecodingChanged += Picture.SetDecoding;
        Picture.SetDecoding(stream.Decoding);
        stream.SurfaceChanged += OnSurface;
        SetSurface(stream.Surface);
        stream.ReadFrameStats = _readFrameStats;
        stream.PerfChanged += Perf.SetPerf;
        Perf.SetPerf(stream.Perf.Stream, stream.Perf.Network);
        stream.SetShownBy(this, _isShown);
        ReportPictureHeight();
    }

    // The preview of our own screen is made as high as it is drawn. Rounded up to a step, so that a
    // window that is being resized does not have the preview made anew at every pixel
    private void ReportPictureHeight()
    {
        if (_stream?.PictureHeightChanged is not { } report || Picture.Bounds.Height <= 0)
            return;

        var scaling = TopLevel.GetTopLevel(this)?.RenderScaling ?? 1;
        var height = (int)Math.Ceiling(Picture.Bounds.Height * scaling / PictureHeightStep) * PictureHeightStep;

        if (height == _reportedHeight)
            return;

        _reportedHeight = height;
        report(height);
    }

    // The picture the platform draws itself
    private IVideoSurface? _surface;

    // Raised on any thread
    private void OnSurface(IVideoSurface? surface) => Dispatcher.UIThread.Post(() =>
    {
        // A stream that was let go meanwhile has nothing to show here
        if (_stream?.Surface == surface)
            SetSurface(surface);
    });

    // On the UI thread
    private void SetSurface(IVideoSurface? surface)
    {
        if (ReferenceEquals(_surface, surface))
            return;

        if (_surface != null)
            _surface.FrameSizeChanged -= OnSurfaceSizeChanged;

        _surface = surface;
        Picture.SetSurface(surface);

        if (surface == null)
            return;

        surface.FrameSizeChanged += OnSurfaceSizeChanged;
        OnSurfaceSizeChanged();
    }

    // The frames of a surface never come here: its size stands for theirs. Raised on any thread
    private void OnSurfaceSizeChanged()
    {
        if (_surface?.FrameSize is { } size)
            UpdateFrameSize(size.Width, size.Height);
    }

    // Raised on a thread of the track, and the pixels are only valid during the call
    private void OnFrame(RawVideoFrame frame)
    {
        // Told with every frame: the sound may be muted or come back at any time
        Picture.SetHasSound(_stream?.IsSoundHeard == true);
        Picture.PushFrame(frame);

        UpdateFrameSize(frame.Width, frame.Height);
    }

    // Any thread
    private void UpdateFrameSize(int width, int height)
    {
        if (width <= 0 || height <= 0)
            return;

        var size = ((long)width << 32) | (uint)height;

        if (Interlocked.Exchange(ref _frameSize, size) != size)
            Dispatcher.UIThread.Post(() =>
            {
                if (Aspect is not { } aspect)
                    return;

                DrawingLayer.Aspect = aspect;
                AspectChanged?.Invoke(aspect);
            });
    }
}
