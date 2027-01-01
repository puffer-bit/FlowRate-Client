using Avalonia;
using Avalonia.Controls.Primitives;
using Client.ViewModels.Notifications;

namespace Client.Views.Overlay;

/// <summary>One notification over a game. The look is the theme in OverlayNoticeCard.axaml.</summary>
internal sealed class OverlayNoticeCard : TemplatedControl
{
    public static readonly StyledProperty<ToastVM?> NoticeProperty =
        AvaloniaProperty.Register<OverlayNoticeCard, ToastVM?>(nameof(Notice));

    public static readonly StyledProperty<bool> IsClickableProperty =
        AvaloniaProperty.Register<OverlayNoticeCard, bool>(nameof(IsClickable));

    public static readonly StyledProperty<bool> IsAtRightProperty =
        AvaloniaProperty.Register<OverlayNoticeCard, bool>(nameof(IsAtRight));

    public static readonly StyledProperty<string?> KeysProperty =
        AvaloniaProperty.Register<OverlayNoticeCard, string?>(nameof(Keys));

    public ToastVM? Notice
    {
        get => GetValue(NoticeProperty);
        set => SetValue(NoticeProperty, value);
    }

    /// <summary>The buttons can be reached; otherwise <see cref="Keys"/> are shown in their place.</summary>
    public bool IsClickable
    {
        get => GetValue(IsClickableProperty);
        set => SetValue(IsClickableProperty, value);
    }

    /// <summary>Mirrored: the avatar is always at the edge of the screen.</summary>
    public bool IsAtRight
    {
        get => GetValue(IsAtRightProperty);
        set => SetValue(IsAtRightProperty, value);
    }

    /// <summary>The keys that open the clickable overlay.</summary>
    public string? Keys
    {
        get => GetValue(KeysProperty);
        set => SetValue(KeysProperty, value);
    }
}
