using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Data.Converters;

namespace Client.Avalonia.Styles.Layout;

/// <summary>
/// Whether a side navigation is folded down to its icons. Set on the frame around it and inherited,
/// so every row, icon and label sees it as its own value and its theme can react with a property selector.
/// </summary>
public static class Navigation
{
    public static readonly AttachedProperty<bool> IsCollapsedProperty =
        AvaloniaProperty.RegisterAttached<Control, bool>("IsCollapsed", typeof(Navigation), inherits: true);

    public static bool GetIsCollapsed(Control control) => control.GetValue(IsCollapsedProperty);
    public static void SetIsCollapsed(Control control, bool value) => control.SetValue(IsCollapsedProperty, value);

    // A folded list has no room for a scroll bar; it still scrolls with the wheel
    public static readonly IValueConverter ScrollBarWhenCollapsed =
        new FuncValueConverter<bool, ScrollBarVisibility>(collapsed => collapsed ? ScrollBarVisibility.Hidden : ScrollBarVisibility.Auto);
}
