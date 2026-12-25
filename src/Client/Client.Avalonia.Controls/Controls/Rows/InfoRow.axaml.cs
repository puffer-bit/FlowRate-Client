using Avalonia;
using Avalonia.Controls.Primitives;
using Avalonia.Media;

namespace Client.Avalonia.Controls.Rows;

/// <summary>
/// A fact: what it is and its value. The label stands on the left and the value on the right, or, when
/// <see cref="IsStacked"/>, the value stands over its label beside an icon and can be selected.
/// </summary>
public sealed class InfoRow : TemplatedControl
{
    public static readonly StyledProperty<string?> LabelProperty =
        AvaloniaProperty.Register<InfoRow, string?>(nameof(Label));

    public static readonly StyledProperty<string?> ValueProperty =
        AvaloniaProperty.Register<InfoRow, string?>(nameof(Value));

    public static readonly StyledProperty<IImage?> IconProperty =
        AvaloniaProperty.Register<InfoRow, IImage?>(nameof(Icon));

    public static readonly StyledProperty<bool> IsStackedProperty =
        AvaloniaProperty.Register<InfoRow, bool>(nameof(IsStacked));

    public string? Label
    {
        get => GetValue(LabelProperty);
        set => SetValue(LabelProperty, value);
    }

    public string? Value
    {
        get => GetValue(ValueProperty);
        set => SetValue(ValueProperty, value);
    }

    /// <summary>Before the value, or before both lines of a stacked row.</summary>
    public IImage? Icon
    {
        get => GetValue(IconProperty);
        set => SetValue(IconProperty, value);
    }

    public bool IsStacked
    {
        get => GetValue(IsStackedProperty);
        set => SetValue(IsStackedProperty, value);
    }
}
