namespace Client.ViewModels.Sessions.Chat;

/// <summary>
/// A picture of a message that is loaded only while a control shows it.
/// </summary>
public interface IShownImage
{
    void Show();
    void Hide();
}
