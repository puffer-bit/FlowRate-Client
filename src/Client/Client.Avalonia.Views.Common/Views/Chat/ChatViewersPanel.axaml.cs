using Avalonia;
using Avalonia.Controls;
using Client.ViewModels.Sessions.Chat;

namespace Client.Views.Shared.Chat;

/// <summary>The users of a chat: beside it on a desktop, a page over it on a phone (<see cref="IsTouch"/>).</summary>
public sealed partial class ChatViewersPanel : UserControl
{
    public static readonly StyledProperty<bool> IsTouchProperty =
        AvaloniaProperty.Register<ChatViewersPanel, bool>(nameof(IsTouch));

    /// <summary>Whether the panel is a page of a phone</summary>
    public bool IsTouch
    {
        get => GetValue(IsTouchProperty);
        set => SetValue(IsTouchProperty, value);
    }

    public ChatViewersPanel()
    {
        InitializeComponent();
        SidePanel.BackRequested += () => (DataContext as ChatViewersVM)?.Close();
    }
}
