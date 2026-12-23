using Avalonia.Controls;

namespace Client.Avalonia.Controls.Settings;

/// <summary>
/// A rounded panel that groups the settings of one section. Its children are usually
/// <see cref="SettingsRow"/>s, which draw the separators between themselves; any other control
/// can be placed in it as well.
/// </summary>
public sealed class SettingsCard : ItemsControl
{
}
