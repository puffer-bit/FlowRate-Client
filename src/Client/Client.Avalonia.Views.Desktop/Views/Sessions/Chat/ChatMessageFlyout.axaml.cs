using Avalonia.Controls;
using Avalonia.Input;
using Client.Views.Shared.Chat;

namespace Client.Views.Sessions.Chat;

public sealed partial class ChatMessageFlyout : UserControl
{
    public ChatMessageFlyout()
    {
        InitializeComponent();
    }

    private void OnReaderPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (sender is Control row)
            ChatUserMenu.OpenForReader(row, e);
    }
}
