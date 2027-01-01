namespace Client.Core.Chat;

/// <summary>How the messages of a chat are drawn; stored by its number.</summary>
public enum ChatMessageLayout
{
    /// <summary>One under another with the author's avatar and name.</summary>
    List = 0,

    /// <summary>In bubbles, the user's own on the right, with the time inside.</summary>
    Bubbles = 1
}
