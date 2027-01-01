using System.Collections.Generic;
using Avalonia;
using Avalonia.Controls;
using Client.Core.Settings;
using Client.ViewModels.Notifications;

namespace Client.Views.Overlay;

/// <summary>The notifications as they are shown over a game, in a corner of what they are put in.</summary>
internal sealed partial class NoticesView : UserControl
{
    public static readonly StyledProperty<IEnumerable<ToastVM>?> NoticesProperty =
        AvaloniaProperty.Register<NoticesView, IEnumerable<ToastVM>?>(nameof(Notices));

    public static readonly StyledProperty<bool> IsClickableProperty =
        AvaloniaProperty.Register<NoticesView, bool>(nameof(IsClickable));

    public static readonly StyledProperty<string?> KeysProperty =
        AvaloniaProperty.Register<NoticesView, string?>(nameof(Keys));

    public static readonly StyledProperty<bool> IsAtRightProperty =
        AvaloniaProperty.Register<NoticesView, bool>(nameof(IsAtRight));

    public NoticesView()
    {
        InitializeComponent();
    }

    public IEnumerable<ToastVM>? Notices
    {
        get => GetValue(NoticesProperty);
        set => SetValue(NoticesProperty, value);
    }

    /// <summary>See <see cref="OverlayNoticeCard.IsClickable"/>.</summary>
    public bool IsClickable
    {
        get => GetValue(IsClickableProperty);
        set => SetValue(IsClickableProperty, value);
    }

    /// <summary>The keys that open the clickable overlay.</summary>
    public string? Keys
    {
        get => GetValue(KeysProperty);
        set => SetValue(KeysProperty, value);
    }

    public bool IsAtRight => GetValue(IsAtRightProperty);

    /// <summary>In which corner the notifications are; the cards are mirrored at the right.</summary>
    public OverlayCorner Corner
    {
        get;
        set
        {
            field = value;
            SetValue(IsAtRightProperty, value.IsRight());
            this.PlaceIn(value);
        }
    }
}
