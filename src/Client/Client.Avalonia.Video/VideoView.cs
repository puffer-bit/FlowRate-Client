using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;
using Client.Avalonia.Localization;
using Client.Core.Media;

namespace Client.Avalonia.Video;

/// <summary>
/// Shows the frames of one stream with the fastest presenter this system has, falling back to a
/// bitmap for frames that presenter cannot draw. Tells the statistics of the screen how its frames are
/// drawn.
/// </summary>
public class VideoView : Panel
{
    private readonly IVideoPresenter? _fast;
    private readonly BitmapVideoPresenter _bitmap = new() { IsVisible = false };

    // Which presenter got the last frame; set on the thread of the stream
    private volatile IVideoPresenter? _active;

    // The picture the platform draws itself in place of the presenters, and where it was put last; UI thread
    private IVideoSurface? _videoSurface;
    private VideoSurfacePlacement? _placement;

    // Clears the place of the surface in the window, so that the picture under the window shows through
    private readonly SurfaceHoleView _hole = new();

    // The form of the last frame and how its decoder decodes, for the statistics
    private volatile VideoSurfaceKinds _surface;
    private volatile VideoDecoding? _decoding;

    public static readonly StyledProperty<StretchMode> StretchProperty =
        AvaloniaProperty.Register<VideoView, StretchMode>(nameof(Stretch), StretchMode.Uniform);

    public StretchMode Stretch
    {
        get => GetValue(StretchProperty);
        set => SetValue(StretchProperty, value);
    }

    public VideoView()
    {
        _fast = VideoSurfaceProbe.UsesGl ? new GlVideoPresenter { IsVisible = false } : null;

        if (_fast is Control fast)
            Children.Add(fast);

        Children.Add(_bitmap);
        Children.Add(_hole);

        ApplyStretch();
        // Any layout pass, of this view or of another, may move it or hide it with an ancestor: the place is
        // compared before it is told, so most passes cost nothing
        LayoutUpdated += (_, _) => PlaceSurface();
    }

    /// <summary>
    /// Shows a picture the platform draws itself, under the window in the place of this view, in place of the frames of
    /// <see cref="PushFrame"/>; null takes it away. Called on the UI thread.
    /// </summary>
    public void SetSurface(IVideoSurface? surface)
    {
        if (ReferenceEquals(_videoSurface, surface))
            return;

        if (_videoSurface is { } previous)
        {
            previous.FrameSizeChanged -= OnSurfaceSizeChanged;
            previous.Place(null);
        }

        _videoSurface = surface;
        _placement = null;

        if (surface != null)
            surface.FrameSizeChanged += OnSurfaceSizeChanged;

        PlaceSurface();
    }

    // Raised on any thread
    private void OnSurfaceSizeChanged() => Dispatcher.UIThread.Post(PlaceSurface);

    /// <summary>
    /// Puts the picture of the surface where this view shows it, fitted as the frames of the presenters are; hides
    /// it while the view cannot be seen. Told only when the place changed.
    /// </summary>
    private void PlaceSurface()
    {
        if (_videoSurface is not { } surface)
        {
            _hole.Area = null;
            return;
        }

        VideoSurfacePlacement? placement = null;

        // Nothing is shown before the first frame: an empty canvas would only cover the view
        if (surface.FrameSize != null && IsEffectivelyVisible && TopLevel.GetTopLevel(this) is { } top && this.TranslatePoint(default, top) is { } origin &&
            Bounds.Width > 0 && Bounds.Height > 0)
        {
            var size = surface.FrameSize.Value;
            var fitted = VideoLayout.Fit(new Rect(origin, Bounds.Size), size.Width, size.Height, Stretch);

            placement = new VideoSurfacePlacement(fitted.X, fitted.Y, fitted.Width, fitted.Height);
        }

        if (placement == _placement)
            return;

        _placement = placement;
        surface.Place(placement);
        _hole.Area = placement is null ? null : VideoLayout.Fit(new Rect(Bounds.Size), surface.FrameSize!.Value.Width, surface.FrameSize.Value.Height, Stretch);
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);

        // Left where it was, the picture would stay over whatever comes in place of the view
        _placement = null;
        _videoSurface?.Place(null);
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        PlaceSurface();
    }

    /// <summary>Takes a frame on the thread of its stream; it is only valid during the call.</summary>
    public void PushFrame(RawVideoFrame frame)
    {
        IVideoPresenter? presenter = null;

        _surface = frame.Gpu switch
        {
            DmaBufVideoFrame => VideoSurfaceKinds.DmaBuf,
            GlCopyVideoFrame => VideoSurfaceKinds.CudaGl,
            D3D11SharedVideoFrame => VideoSurfaceKinds.D3D11Shared,
            MemoryYuvVideoFrame => VideoSurfaceKinds.YuvMemory,
            _ => VideoSurfaceKinds.None
        };

        if (_fast != null && _fast.PushFrame(frame))
            presenter = _fast;
        else if (_bitmap.PushFrame(frame))
            presenter = _bitmap;

        if (presenter == null || ReferenceEquals(presenter, _active))
            return;

        _active = presenter;
        Dispatcher.UIThread.Post(ShowActive);
    }

    /// <summary>
    /// The counters of the frames since the picture started, or null while nothing draws it.
    /// </summary>
    public FrameStats? Stats => _videoSurface is { } surface ? surface.Stats : _active?.Stats;

    /// <summary>
    /// Tells whether the sound of the stream is heard along with the picture, which then waits for it; any thread.
    /// </summary>
    public void SetHasSound(bool hasSound)
    {
        if (_fast != null)
            _fast.HasSound = hasSound;

        _bitmap.HasSound = hasSound;
    }

    /// <summary>Tells the statistics how the stream is decoded; any thread.</summary>
    public void SetDecoding(VideoDecoding? decoding) => _decoding = decoding;

    /// <summary>Stops showing the last frame, once the stream it came from is over.</summary>
    public void Clear()
    {
        _fast?.Clear();
        _bitmap.Clear();
    }

    private void ShowActive()
    {
        var active = _active;

        if (_fast is Control fast)
            fast.IsVisible = ReferenceEquals(active, _fast);

        _bitmap.IsVisible = ReferenceEquals(active, _bitmap);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);

        if (change.Property == StretchProperty)
        {
            ApplyStretch();
            PlaceSurface();
        }

    }

    private void ApplyStretch()
    {
        if (_fast != null)
            _fast.Stretch = Stretch;

        _bitmap.Stretch = Stretch;
    }

    /// <summary>
    /// Who decodes and the way of the frames to the screen: the form of the frames that really arrive,
    /// and whether the bitmap has to copy them; or why the decoder stopped. Null for the preview
    /// of one's own screen, which has no decoder and whose way says nothing of how watched screens are
    /// shown, and while nothing draws.
    /// </summary>
    public string? Route
    {
        get
        {
            var decoding = _decoding;

            if (decoding == null || (_active == null && _videoSurface == null))
                return null;

            if (decoding.IsStopped)
                return Strings.Format("hybrid.screen.stats.stopped",
                    ("name", VideoElementNames.Of(decoding.Decoder)),
                    ("reason", decoding.FailureReason ?? Strings.Get("hybrid.screen.stats.noReason")));

            if (_videoSurface != null)
                return Strings.Format(decoding.IsHardware ? "hybrid.screen.stats.gpu" : "hybrid.screen.stats.cpu",
                    ("name", VideoElementNames.Of(decoding.Decoder)), ("route", Strings.Get("hybrid.screen.stats.surface")));

            var active = _active!;

            var surface = _surface;
            var isZeroCopy = surface is VideoSurfaceKinds.DmaBuf or VideoSurfaceKinds.CudaGl or VideoSurfaceKinds.D3D11Shared;
            var route = isZeroCopy
                ? Strings.Format("hybrid.screen.stats.zeroCopy", ("way", string.Join(", ", VideoElementNames.Of(surface))))
                : Strings.Get(ReferenceEquals(active, _bitmap) ? "hybrid.screen.stats.memoryBitmap" : "hybrid.screen.stats.memory");
            return Strings.Format(decoding.IsHardware ? "hybrid.screen.stats.gpu" : "hybrid.screen.stats.cpu",
                ("name", VideoElementNames.Of(decoding.Decoder)), ("route", route));
        }
    }
}
