using System.Collections.Generic;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Platform;
using Client.Core.Settings;
using Client.Services.Overlay;
using Client.ViewModels.Sessions.List;

namespace Client.Views.Overlay;

/// <summary>Who is in the session, in a corner of a monitor.</summary>
internal sealed class MembersOverlayWindow : OverlayWindow
{
    private const double ListWidth = 240;
    private const double EdgeMargin = 12;

    private readonly MembersOverlayView _view;
    private readonly ScaledContent _content;
    private readonly Screen _screen;

    public MembersOverlayWindow(Screen screen, IEnumerable<PeerVM> members, OverlayCorner corner, IOverlayPlatform platform)
        : this(new MembersOverlayView { Members = members, Corner = corner }, new ScaledContent(), screen, platform)
    {
    }

    private MembersOverlayWindow(MembersOverlayView view, ScaledContent content, Screen screen, IOverlayPlatform platform)
        : base(OverlayRole.Members, content, platform)
    {
        _view = view;
        _content = content;
        _content.Child = view;
        _screen = screen;

        // As high as the monitor: the list grows and shrinks inside, and the window never has to move
        Height = screen.Bounds.Height / screen.Scaling - EdgeMargin * 2;
        Place();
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

    public Task ShowAsync() => ShowUnseenAsync();

    private void Place()
    {
        var area = _screen.Bounds;
        var margin = (int)(EdgeMargin * _screen.Scaling);
        var width = (int)(ListWidth * Scale * _screen.Scaling);

        Width = ListWidth * Scale;
        _content.VerticalAlignment = _view.VerticalAlignment;
        Position = new PixelPoint(Corner.IsRight() ? area.Right - width - margin : area.X + margin, area.Y + margin);
    }
}
