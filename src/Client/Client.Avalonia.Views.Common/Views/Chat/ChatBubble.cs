using Avalonia;
using Avalonia.Controls;
using Avalonia.Data.Converters;
using Client.Avalonia.Controls.Chat;

namespace Client.Views.Shared.Chat;

/// <summary>
/// Sizes of a message drawn as a bubble that the views compute from the message, and the switch between
/// bubbles and the list.
/// </summary>
public static class ChatBubble
{
    // The left and right padding of MessageBubble together (ChatThemes)
    private const double HorizontalPadding = 20;

    private const string BubbleClass = "bubble";

    /// <summary>
    /// Set on what holds messages drawn as bubbles, such as the list of a chat; every message and date under
    /// it inherits it. A message root (MessageRoot) then carries the class "bubble" and passes it on to the parts
    /// of its row; a control outside a row that looks different among bubbles, such as the pill of a date, sets
    /// <see cref="FollowsLayoutProperty"/> and carries it too.
    /// </summary>
    public static readonly AttachedProperty<bool> IsLayoutProperty =
        AvaloniaProperty.RegisterAttached<Control, bool>("IsLayout", typeof(ChatBubble), inherits: true);

    /// <summary>
    /// Set on a control outside a message row, usually by its theme, so it carries the class "bubble" while
    /// <see cref="IsLayoutProperty"/> is on.
    /// </summary>
    public static readonly AttachedProperty<bool> FollowsLayoutProperty =
        AvaloniaProperty.RegisterAttached<Control, bool>("FollowsLayout", typeof(ChatBubble));

    /// <summary>The width of a bubble whose album, of the given width, meets its edges.</summary>
    public static readonly IValueConverter WidthOfAlbum =
        new FuncValueConverter<double, double>(albumWidth => albumWidth + HorizontalPadding);

    static ChatBubble()
    {
        IsLayoutProperty.Changed.AddClassHandler<Control>((control, change) =>
        {
            if (control is MessageRoot || GetFollowsLayout(control))
                control.Classes.Set(BubbleClass, change.GetNewValue<bool>());
        });

        // A theme can set it after the layout reached the control
        FollowsLayoutProperty.Changed.AddClassHandler<Control>((control, change) =>
            control.Classes.Set(BubbleClass, change.GetNewValue<bool>() && GetIsLayout(control)));
    }

    public static bool GetIsLayout(Control control) => control.GetValue(IsLayoutProperty);
    public static void SetIsLayout(Control control, bool value) => control.SetValue(IsLayoutProperty, value);

    public static bool GetFollowsLayout(Control control) => control.GetValue(FollowsLayoutProperty);
    public static void SetFollowsLayout(Control control, bool value) => control.SetValue(FollowsLayoutProperty, value);
}
