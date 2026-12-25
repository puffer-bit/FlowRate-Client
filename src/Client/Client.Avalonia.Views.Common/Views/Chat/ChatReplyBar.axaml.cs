using Avalonia;
using Avalonia.Controls;

namespace Client.Views.Shared.Chat;

/// <summary>
/// The bar over the input with the message being answered or edited: a click goes to it, the cross
/// drops it. <see cref="IsTouch"/> gives it the sizes of a phone and keeps its buttons from taking the
/// focus, so the keyboard stays up.
/// </summary>
public sealed partial class ChatReplyBar : UserControl
{
    public static readonly StyledProperty<bool> IsTouchProperty =
        AvaloniaProperty.Register<ChatReplyBar, bool>(nameof(IsTouch));

    /// <summary>Whether the bar is on a phone</summary>
    public bool IsTouch
    {
        get => GetValue(IsTouchProperty);
        set => SetValue(IsTouchProperty, value);
    }

    public ChatReplyBar() => InitializeComponent();
}
