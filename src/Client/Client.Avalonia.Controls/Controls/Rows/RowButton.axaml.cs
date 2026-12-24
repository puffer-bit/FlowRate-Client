using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace Client.Avalonia.Controls.Rows;

/// <summary>
/// A row of a card that does something when it is clicked: an icon on a tinted circle, what the row is, and on
/// the right what a click does or an arrow. The title has the color of <see cref="Avalonia.Controls.Primitives.TemplatedControl.Foreground"/>.
/// </summary>
public sealed class RowButton : Button
{
    public static readonly StyledProperty<IImage?> IconProperty =
        AvaloniaProperty.Register<RowButton, IImage?>(nameof(Icon));

    public static readonly StyledProperty<IBrush?> TintProperty =
        AvaloniaProperty.Register<RowButton, IBrush?>(nameof(Tint));

    public static readonly StyledProperty<string?> TitleProperty =
        AvaloniaProperty.Register<RowButton, string?>(nameof(Title));

    public static readonly StyledProperty<string?> HintProperty =
        AvaloniaProperty.Register<RowButton, string?>(nameof(Hint));

    public static readonly StyledProperty<string?> ActionProperty =
        AvaloniaProperty.Register<RowButton, string?>(nameof(Action));

    public static readonly StyledProperty<bool> ShowArrowProperty =
        AvaloniaProperty.Register<RowButton, bool>(nameof(ShowArrow));

    public static readonly StyledProperty<bool> IsDangerProperty =
        AvaloniaProperty.Register<RowButton, bool>(nameof(IsDanger));

    public static readonly StyledProperty<bool> ShowHoverProperty =
        AvaloniaProperty.Register<RowButton, bool>(nameof(ShowHover), true);

    public IImage? Icon { get => GetValue(IconProperty); set => SetValue(IconProperty, value); }

    /// <summary>The color of the circle under the icon, drawn faintly; the accent when it is not set</summary>
    public IBrush? Tint { get => GetValue(TintProperty); set => SetValue(TintProperty, value); }

    public string? Title { get => GetValue(TitleProperty); set => SetValue(TitleProperty, value); }

    /// <summary>A line under the title, e.g. the state of what the row changes</summary>
    public string? Hint { get => GetValue(HintProperty); set => SetValue(HintProperty, value); }

    /// <summary>What a click does, in a word on the right</summary>
    public string? Action { get => GetValue(ActionProperty); set => SetValue(ActionProperty, value); }

    /// <summary>An arrow on the right: the row opens something</summary>
    public bool ShowArrow { get => GetValue(ShowArrowProperty); set => SetValue(ShowArrowProperty, value); }

    /// <summary>The row deletes or ends something: its title and circle are red</summary>
    public bool IsDanger { get => GetValue(IsDangerProperty); set => SetValue(IsDangerProperty, value); }

    /// <summary>Lit under the pointer; off on a phone, where a finger that scrolls would light the rows it starts on</summary>
    public bool ShowHover { get => GetValue(ShowHoverProperty); set => SetValue(ShowHoverProperty, value); }
}
