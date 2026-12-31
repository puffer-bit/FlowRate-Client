using System.Collections.ObjectModel;
using System.Collections.Specialized;
using Avalonia;
using Avalonia.Platform;
using Client.Services.Overlay;

namespace Client.Views.Overlay;

/// <summary>The notifications in a corner of a monitor. On the screen only while there is one.</summary>
internal sealed class ToastsOverlayWindow : OverlayWindow
{
    private const double EdgeMargin = 12;
    private const double NoticeWidth = 320;

    private readonly ObservableCollection<OverlayNotice> _notices;
    private readonly ScaledContent _content;
    private readonly NoticesView _view;
    private readonly Screen _screen;

    /// <param name="keys">Open the clickable overlay, for the notifications that wait for an answer.</param>
    public ToastsOverlayWindow(Screen screen, ObservableCollection<OverlayNotice> notices, OverlayCorner corner, string keys,
        IOverlayPlatform platform)
        : this(new NoticesView { Notices = notices, Corner = corner, Keys = keys }, new ScaledContent(), screen, notices, platform)
    {
    }

    private ToastsOverlayWindow(NoticesView view, ScaledContent content, Screen screen,
        ObservableCollection<OverlayNotice> notices, IOverlayPlatform platform)
        : base(OverlayRole.Toasts, content, platform)
    {
        _view = view;
        _content = content;
        _content.Child = view;
        _content.Margin = new Thickness(EdgeMargin);
        _screen = screen;
        _notices = notices;

        Height = screen.Bounds.Height / screen.Scaling;
        Place();

        notices.CollectionChanged += OnNotificationsChanged;
        Closed += (_, _) => notices.CollectionChanged -= OnNotificationsChanged;
        Update();
    }

    public OverlayCorner Corner
    {
        get => _view.Corner;
        set
        {
            _view.Corner = value;
            Place();
        }
    }

    /// <summary>See <see cref="NoticesView.Keys"/>.</summary>
    public string? Keys
    {
        get => _view.Keys;
        set => _view.Keys = value;
    }

    /// <summary>1 is the usual size.</summary>
    public double Scale
    {
        get => _content.Scale;
        set
        {
            _content.Scale = value;
            Place();
        }
    }

    private void Place()
    {
        var area = _screen.Bounds;
        Width = NoticeWidth * Scale + EdgeMargin * 2;
        _content.PlaceIn(Corner);
        Position = new PixelPoint(Corner.IsRight() ? area.Right - (int)(Width * _screen.Scaling) : area.X, area.Y);
    }

    private void OnNotificationsChanged(object? sender, NotifyCollectionChangedEventArgs e) => Update();

    private void Update()
    {
        var isNeeded = _notices.Count > 0;

        if (isNeeded && !IsVisible)
            _ = ShowUnseenAsync();
        else if (!isNeeded && IsVisible)
            Hide();
    }
}
