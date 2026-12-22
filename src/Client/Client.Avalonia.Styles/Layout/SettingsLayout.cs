using Avalonia;
using Avalonia.Controls;

namespace Client.Avalonia.Styles.Layout;

/// <summary>
/// Whether a settings row is too narrow for its editor on the right and has it under its title instead.
/// The platform's layout sets it on the row; it is inherited, so the editor's own theme can stretch it.
/// </summary>
public static class SettingsLayout
{
    public static readonly AttachedProperty<bool> IsStackedProperty =
        AvaloniaProperty.RegisterAttached<Control, bool>("IsStacked", typeof(SettingsLayout), inherits: true);

    public static bool GetIsStacked(Control control) => control.GetValue(IsStackedProperty);
    public static void SetIsStacked(Control control, bool value) => control.SetValue(IsStackedProperty, value);
}
