using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Client.Avalonia.Controls.Settings;
using Client.Avalonia.Styles.Layout;

namespace Client.Views.Settings;

/// <summary>Stacks wide editors under their labels in narrow Desktop settings pages.</summary>
public sealed class SettingsRowLayout : AvaloniaObject
{
    // Narrower than this, an editor on the right leaves the title too little room
    private const double StackedWidth = 560;

    public static readonly AttachedProperty<bool> IsAdaptiveProperty =
        AvaloniaProperty.RegisterAttached<SettingsRowLayout, SettingsRow, bool>("IsAdaptive");

    static SettingsRowLayout()
    {
        IsAdaptiveProperty.Changed.AddClassHandler<SettingsRow>((row, change) =>
        {
            // Only the width matters: rows that are moved by a fold above them change their place
            // on every frame, not their size
            if (change.GetNewValue<bool>())
                row.SizeChanged += OnRowSizeChanged;
            else
                row.SizeChanged -= OnRowSizeChanged;
            Update(row);
        });

        ContentControl.ContentProperty.Changed.AddClassHandler<SettingsRow>((row, _) => Update(row));
        SettingsRow.ContentPlacementProperty.Changed.AddClassHandler<SettingsRow>((row, _) => Update(row));
    }

    public static bool GetIsAdaptive(SettingsRow row) => row.GetValue(IsAdaptiveProperty);
    public static void SetIsAdaptive(SettingsRow row, bool value) => row.SetValue(IsAdaptiveProperty, value);

    private static void OnRowSizeChanged(object? sender, SizeChangedEventArgs e)
    {
        if (e.WidthChanged && sender is SettingsRow row)
            Update(row);
    }

    // Always set on the row itself, so a row never takes the value of a stacked row around it
    private static void Update(SettingsRow row) => SettingsLayout.SetIsStacked(row,
        GetIsAdaptive(row) && row.ContentPlacement == SettingsRowContentPlacement.Right &&
        row.Content is Control and not (ToggleSwitch or ToggleButton) &&
        row.Bounds.Width is > 0 and < StackedWidth);
}
