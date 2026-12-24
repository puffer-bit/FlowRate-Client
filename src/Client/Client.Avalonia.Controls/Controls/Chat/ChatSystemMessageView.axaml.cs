using System.Windows.Input;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Styling;
using Avalonia.Controls.Documents;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Client.Core.Chat;
using Shared.Models.DataTransferObjects.ChatSession.Messages;

namespace Client.Avalonia.Controls.Chat;

/// <summary>The same compact event row on desktop and mobile.</summary>
public sealed partial class ChatSystemMessageView : UserControl
{
    /// <summary>The line height of the text and of the user names in it; the desktop keeps rows at 20.</summary>
    public static readonly StyledProperty<double> EventLineHeightProperty =
        AvaloniaProperty.Register<ChatSystemMessageView, double>(nameof(EventLineHeight), double.NaN);
    public static readonly StyledProperty<string> TextProperty =
        AvaloniaProperty.Register<ChatSystemMessageView, string>(nameof(Text), string.Empty);
    public static readonly StyledProperty<DateTimeOffset> TimeProperty =
        AvaloniaProperty.Register<ChatSystemMessageView, DateTimeOffset>(nameof(Time));
    public static readonly StyledProperty<ChatSystemEventKind> KindProperty =
        AvaloniaProperty.Register<ChatSystemMessageView, ChatSystemEventKind>(nameof(Kind));

    public static readonly StyledProperty<IReadOnlyList<ChatSystemMessagePart>?> PartsProperty =
        AvaloniaProperty.Register<ChatSystemMessageView, IReadOnlyList<ChatSystemMessagePart>?>(nameof(Parts));
    public static readonly StyledProperty<ICommand?> OpenUserCommandProperty =
        AvaloniaProperty.Register<ChatSystemMessageView, ICommand?>(nameof(OpenUserCommand));

    public IReadOnlyList<ChatSystemMessagePart>? Parts { get => GetValue(PartsProperty); set => SetValue(PartsProperty, value); }
    public ICommand? OpenUserCommand { get => GetValue(OpenUserCommandProperty); set => SetValue(OpenUserCommandProperty, value); }
    public string Text { get => GetValue(TextProperty); set => SetValue(TextProperty, value); }
    public DateTimeOffset Time { get => GetValue(TimeProperty); set => SetValue(TimeProperty, value); }
    public ChatSystemEventKind Kind { get => GetValue(KindProperty); set => SetValue(KindProperty, value); }
    public double EventLineHeight { get => GetValue(EventLineHeightProperty); set => SetValue(EventLineHeightProperty, value); }

    private bool _centerInlineUsers;
    public bool CenterInlineUsers
    {
        get => _centerInlineUsers;
        set { _centerInlineUsers = value; RenderParts(); }
    }

    public ChatSystemMessageView()
    {
        InitializeComponent();
        EventText.SizeChanged += (_, _) => LimitNameWidths();
        RenderParts();
        UpdateIcon();
    }

    // Each kind of event has its icon; anything else gets the tip
    private void UpdateIcon()
    {
        if (ActionIcon == null) return;
        var key = Kind switch
        {
            ChatSystemEventKind.MemberAdded => "ChatMemberAddedIcon",
            ChatSystemEventKind.MemberRemoved => "ChatMemberRemovedIcon",
            ChatSystemEventKind.MemberLeft => "ChatMemberLeftIcon",
            ChatSystemEventKind.CallStarted => "ChatCallStartedIcon",
            ChatSystemEventKind.CallEnded => "ChatCallEndedIcon",
            _ => "TipIcon"
        };
        ActionIcon.Bind(Image.SourceProperty, this.GetResourceObservable(key));
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == PartsProperty || change.Property == TextProperty || change.Property == OpenUserCommandProperty
            || change.Property == EventLineHeightProperty)
            RenderParts();
        else if (change.Property == KindProperty)
            UpdateIcon();
    }

    private void RenderParts()
    {
        if (EventText == null) return;
        EventText.Inlines!.Clear();
        EventText.LineHeight = EventLineHeight;
        foreach (var part in Parts ?? [new ChatSystemMessagePart(Text)])
        {
            if (part.UserId is { } id)
            {
                var button = new Button
                {
                    Content = part.Text,
                    Command = OpenUserCommand, CommandParameter = id,
                    Theme = (ControlTheme)Resources["EventUserButton"]!
                };
                EventText.Inlines.Add(new InlineUIContainer(button) { BaselineAlignment = CenterInlineUsers ? global::Avalonia.Media.BaselineAlignment.Center : global::Avalonia.Media.BaselineAlignment.TextBottom });
            }
            else if (CenterInlineUsers)
                EventText.Inlines.Add(new InlineUIContainer(new TextBlock
                {
                    Text = part.Text, LineHeight = 20,
                    [!TextBlock.FontSizeProperty] = new DynamicResourceExtension("CaptionFontSize"),
                    TextWrapping = global::Avalonia.Media.TextWrapping.Wrap
                }) { BaselineAlignment = global::Avalonia.Media.BaselineAlignment.Center });
            else EventText.Inlines.Add(new Run(part.Text));
        }
        LimitNameWidths();
    }

    private void LimitNameWidths()
    {
        if (EventText.Bounds.Width <= 0) return;
        foreach (var inline in EventText.Inlines!.OfType<InlineUIContainer>())
            if (inline.Child is Control control) control.MaxWidth = EventText.Bounds.Width;
    }
}
