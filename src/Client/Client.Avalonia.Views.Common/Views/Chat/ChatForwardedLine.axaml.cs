using Avalonia.Controls;

namespace Client.Views.Shared.Chat;

/// <summary>The line above a forwarded message that names its first author and opens their profile.</summary>
public sealed partial class ChatForwardedLine : UserControl
{
    public ChatForwardedLine() => InitializeComponent();
}
