using Avalonia;
using Avalonia.Controls;

namespace Client.Views.Shared.Chat;

/// <summary>
/// The line that folds the messages of blocked users in the list of a chat; a click shows or hides them.
/// </summary>
public sealed partial class ChatBlockedRunView : UserControl
{
    public static readonly StyledProperty<bool> IsTouchProperty =
        AvaloniaProperty.Register<ChatBlockedRunView, bool>(nameof(IsTouch));

    /// <summary>Whether the line is on a phone</summary>
    public bool IsTouch
    {
        get => GetValue(IsTouchProperty);
        set => SetValue(IsTouchProperty, value);
    }

    public ChatBlockedRunView() => InitializeComponent();
}
