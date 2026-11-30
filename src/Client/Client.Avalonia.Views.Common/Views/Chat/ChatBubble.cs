using Avalonia;
using Avalonia.Controls;
using Avalonia.Data.Converters;

namespace Client.Views.Shared.Chat;

/// <summary>
/// Sizes of a message drawn as a bubble that the views compute from the message, and the switch between
/// bubbles and the list.
/// </summary>
public static class ChatBubble
{
    // The left and right padding of Border.msg-bubble together (ChatMessageViewStyle)
    private const double HorizontalPadding = 20;

    // The roots that the bubble styles start from: a message, and a date between the messages
    private const string MessageRoot = "msg-root";
    private const string DateRoot = "msg-date";
    private const string BubbleClass = "bubble";

    /// <summary>
    /// Set on what holds messages drawn as bubbles, such as the list of a chat; every message and date under
    /// it inherits it. Their roots (Border.msg-root, Panel.msg-date) then carry the class "bubble", which the
    /// bubble styles start from. A class of an untyped ancestor instead (".bubbles Border.msg-bubble") makes
    /// every control of the type, anywhere in the application, follow the classes of all its ancestors, and
    /// each change of :pointerover above it re-evaluate its styles.
    /// </summary>
    public static readonly AttachedProperty<bool> IsLayoutProperty =
        AvaloniaProperty.RegisterAttached<Control, bool>("IsLayout", typeof(ChatBubble), inherits: true);

    /// <summary>The width of a bubble whose album, of the given width, meets its edges.</summary>
    public static readonly IValueConverter WidthOfAlbum =
        new FuncValueConverter<double, double>(albumWidth => albumWidth + HorizontalPadding);

    static ChatBubble()
    {
        IsLayoutProperty.Changed.AddClassHandler<Control>((control, change) =>
        {
            if (control.Classes.Contains(MessageRoot) || control.Classes.Contains(DateRoot))
                control.Classes.Set(BubbleClass, change.GetNewValue<bool>());
        });
    }

    public static bool GetIsLayout(Control control) => control.GetValue(IsLayoutProperty);
    public static void SetIsLayout(Control control, bool value) => control.SetValue(IsLayoutProperty, value);
}
