using Avalonia.Controls;

namespace Client.Mobile.Views.Dialogs;

/// <summary>
/// Asks for the account password or a one-time code that finishes a login, over whatever is on the screen.
/// </summary>
public sealed partial class LoginPromptView : UserControl
{
    public LoginPromptView()
    {
        InitializeComponent();
    }
}
