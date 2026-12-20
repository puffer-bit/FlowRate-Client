using Avalonia.Controls;

namespace Client.Views.Shared.Chat;

/// <summary>
/// The button over the corner of the message list that goes back to the newest message, with the
/// number of messages that came in below. The class "touch" gives it the size and look of a phone.
/// </summary>
public sealed partial class ChatScrollDownButton : UserControl
{
    public ChatScrollDownButton()
    {
        InitializeComponent();
    }
}
