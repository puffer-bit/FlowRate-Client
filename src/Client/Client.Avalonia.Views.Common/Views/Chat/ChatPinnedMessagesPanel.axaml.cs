using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Client.ViewModels.Sessions.Chat;

namespace Client.Views.Shared.Chat;

/// <summary>
/// The pinned messages of a chat: beside it on a desktop, a page over it on a phone (<see cref="IsTouch"/>). The
/// message itself is a view of the platform, given as <see cref="MessageTemplate"/>.
/// </summary>
public sealed partial class ChatPinnedMessagesPanel : UserControl
{
    public static readonly StyledProperty<bool> IsTouchProperty =
        AvaloniaProperty.Register<ChatPinnedMessagesPanel, bool>(nameof(IsTouch));

    public static readonly StyledProperty<IDataTemplate?> MessageTemplateProperty =
        AvaloniaProperty.Register<ChatPinnedMessagesPanel, IDataTemplate?>(nameof(MessageTemplate));

    /// <summary>Whether the panel is a page of a phone</summary>
    public bool IsTouch
    {
        get => GetValue(IsTouchProperty);
        set => SetValue(IsTouchProperty, value);
    }

    /// <summary>Draws a <see cref="ChatPinnedMessageVM"/>.</summary>
    public IDataTemplate? MessageTemplate
    {
        get => GetValue(MessageTemplateProperty);
        set => SetValue(MessageTemplateProperty, value);
    }

    public ChatPinnedMessagesPanel()
    {
        InitializeComponent();
        SidePanel.BackRequested += () =>
        {
            if (DataContext is ActiveChatSessionVM chat)
                chat.StatusBar.IsPinsOpen = false;
        };
    }
}
