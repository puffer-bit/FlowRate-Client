using Avalonia;
using Avalonia.Controls;

namespace Client.Views.Shared.Chat;

/// <summary>
/// The button over the corner of the message list that goes back to the newest message, with the
/// number of messages that came in below. <see cref="IsTouch"/> gives it the size and look of a phone.
/// </summary>
public sealed partial class ChatScrollDownButton : UserControl
{
    public static readonly StyledProperty<bool> IsTouchProperty =
        AvaloniaProperty.Register<ChatScrollDownButton, bool>(nameof(IsTouch));

    /// <summary>Whether the button is on a phone</summary>
    public bool IsTouch
    {
        get => GetValue(IsTouchProperty);
        set => SetValue(IsTouchProperty, value);
    }

    public ChatScrollDownButton()
    {
        InitializeComponent();
    }
}
