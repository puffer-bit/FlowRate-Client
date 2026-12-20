using Avalonia.Controls;

namespace Client.Views.Shared.Chat;

/// <summary>
/// The bar over the input with the message being answered or edited: a click goes to it, the cross
/// drops it. The class "touch" gives it the sizes of a phone and keeps its buttons from taking the
/// focus, so the keyboard stays up.
/// </summary>
public sealed partial class ChatReplyBar : UserControl
{
    public ChatReplyBar() => InitializeComponent();
}
