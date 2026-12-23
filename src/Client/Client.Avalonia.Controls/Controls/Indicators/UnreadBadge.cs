using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Client.Core.Chat;

namespace Client.Avalonia.Controls.Indicators;

/// <summary>
/// The counter of unread messages beside a chat or a collapsed category. Mentions take the place
/// of the plain counter, in their own color and with an "@". The owner decides when each shows:
/// a muted chat, for one, shows only mentions.
/// </summary>
public sealed class UnreadBadge : Border
{
    public static readonly StyledProperty<int> UnreadCountProperty =
        AvaloniaProperty.Register<UnreadBadge, int>(nameof(UnreadCount));
    public static readonly StyledProperty<int> MentionCountProperty =
        AvaloniaProperty.Register<UnreadBadge, int>(nameof(MentionCount));
    public static readonly StyledProperty<bool> ShowsUnreadProperty =
        AvaloniaProperty.Register<UnreadBadge, bool>(nameof(ShowsUnread));
    public static readonly StyledProperty<bool> ShowsMentionsProperty =
        AvaloniaProperty.Register<UnreadBadge, bool>(nameof(ShowsMentions));

    private readonly TextBlock _text;

    public int UnreadCount { get => GetValue(UnreadCountProperty); set => SetValue(UnreadCountProperty, value); }

    public int MentionCount { get => GetValue(MentionCountProperty); set => SetValue(MentionCountProperty, value); }

    public bool ShowsUnread { get => GetValue(ShowsUnreadProperty); set => SetValue(ShowsUnreadProperty, value); }

    public bool ShowsMentions { get => GetValue(ShowsMentionsProperty); set => SetValue(ShowsMentionsProperty, value); }

    public UnreadBadge()
    {
        CornerRadius = new CornerRadius(9);
        MinWidth = 18;
        Height = 18;
        Padding = new Thickness(5, 0);
        VerticalAlignment = VerticalAlignment.Center;
        IsHitTestVisible = false;
        this.Bind(CornerRadiusProperty, this.GetResourceObservable("PillCornerRadius"));

        // The counter changes and goes away at once, without the fade of the text around it
        _text = new TextBlock
        {
            FontWeight = FontWeight.SemiBold,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Transitions = null
        };
        _text.Bind(TextBlock.FontSizeProperty, this.GetResourceObservable("MicroFontSize"));
        Child = _text;

        Update();
    }

    /// <summary>The server stops counting at the limit, so reaching it means "more than shown".</summary>
    public static string CountText(int count) =>
        count >= ChatReadState.MaxCount ? $"{ChatReadState.MaxCount - 1}+" : count.ToString();

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);

        if (change.Property == UnreadCountProperty || change.Property == MentionCountProperty
            || change.Property == ShowsUnreadProperty || change.Property == ShowsMentionsProperty)
            Update();
    }

    private void Update()
    {
        var mention = ShowsMentions && MentionCount > 0;
        IsVisible = mention || (ShowsUnread && UnreadCount > 0);
        _text.Text = mention ? "@" + CountText(MentionCount) : CountText(UnreadCount);

        this.Bind(BackgroundProperty, this.GetResourceObservable(mention ? "MentionBadgeBrush" : "UnreadBadgeBrush"));
        _text.Bind(TextBlock.ForegroundProperty,
            this.GetResourceObservable(mention ? "MentionBadgeTextBrush" : "UnreadBadgeTextBrush"));
    }
}

/// <summary>
/// The dot of something unread where there is no room for a counter: on the switch to the other list
/// of chats, on the menu with notifications. Red for mentions.
/// </summary>
public sealed class UnreadDot : global::Avalonia.Controls.Shapes.Ellipse
{
    public static readonly StyledProperty<bool> IsMentionProperty =
        AvaloniaProperty.Register<UnreadDot, bool>(nameof(IsMention));

    public bool IsMention { get => GetValue(IsMentionProperty); set => SetValue(IsMentionProperty, value); }

    public UnreadDot()
    {
        Width = 8;
        Height = 8;
        HorizontalAlignment = HorizontalAlignment.Right;
        VerticalAlignment = VerticalAlignment.Top;
        IsHitTestVisible = false;
        Update();
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);

        if (change.Property == IsMentionProperty)
            Update();
    }

    private void Update() =>
        this.Bind(FillProperty, this.GetResourceObservable(IsMention ? "MentionBadgeBrush" : "UnreadBadgeBrush"));
}
