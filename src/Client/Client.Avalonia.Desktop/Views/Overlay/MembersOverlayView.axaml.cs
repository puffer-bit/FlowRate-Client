using System.Collections.Generic;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Client.Core.Settings;
using Client.ViewModels.Sessions.List;

namespace Client.Views.Overlay;

/// <summary>The members of a session as they are shown over a game.</summary>
internal sealed partial class MembersOverlayView : UserControl
{
    public static readonly StyledProperty<IEnumerable<PeerVM>?> MembersProperty =
        AvaloniaProperty.Register<MembersOverlayView, IEnumerable<PeerVM>?>(nameof(Members));

    public static readonly StyledProperty<HorizontalAlignment> SideProperty =
        AvaloniaProperty.Register<MembersOverlayView, HorizontalAlignment>(nameof(Side), HorizontalAlignment.Left);

    public static readonly StyledProperty<Dock> AvatarDockProperty =
        AvaloniaProperty.Register<MembersOverlayView, Dock>(nameof(AvatarDock), Dock.Left);

    public MembersOverlayView()
    {
        InitializeComponent();
    }

    public IEnumerable<PeerVM>? Members
    {
        get => GetValue(MembersProperty);
        set => SetValue(MembersProperty, value);
    }

    public HorizontalAlignment Side => GetValue(SideProperty);

    public Dock AvatarDock => GetValue(AvatarDockProperty);

    /// <summary>In which corner the list is: the rows are mirrored at the right, and the list grows up at the bottom.</summary>
    public OverlayCorner Corner
    {
        get;
        set
        {
            field = value;
            SetValue(SideProperty, value.IsRight() ? HorizontalAlignment.Right : HorizontalAlignment.Left);
            SetValue(AvatarDockProperty, value.IsRight() ? Dock.Right : Dock.Left);
            VerticalAlignment = value.IsBottom() ? VerticalAlignment.Bottom : VerticalAlignment.Top;
        }
    }
}
