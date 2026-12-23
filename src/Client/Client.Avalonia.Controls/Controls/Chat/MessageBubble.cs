using Avalonia.Controls;

namespace Client.Avalonia.Controls.Chat;

/// <summary>
/// The bubble of a message row: a plain border with a type of its own, so its theme (ChatThemes) is found by its
/// type. It has no look of its own in the list; in bubbles the classes it follows from its
/// <see cref="MessageRoot"/> (bubble, mine, seq-start and the others) draw it.
/// </summary>
public sealed class MessageBubble : Border;
