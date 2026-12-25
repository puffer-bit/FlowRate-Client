using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace Client.Avalonia.Controls.Buttons;

/// <summary>One of a few options side by side: an icon, what the option is and a short description of it.</summary>
public sealed class ChoiceCard : Button
{
    public static readonly StyledProperty<IImage?> IconProperty =
        AvaloniaProperty.Register<ChoiceCard, IImage?>(nameof(Icon));

    public static readonly StyledProperty<string?> TitleProperty =
        AvaloniaProperty.Register<ChoiceCard, string?>(nameof(Title));

    public static readonly StyledProperty<string?> DescriptionProperty =
        AvaloniaProperty.Register<ChoiceCard, string?>(nameof(Description));

    public static readonly StyledProperty<bool> IsSelectedProperty =
        AvaloniaProperty.Register<ChoiceCard, bool>(nameof(IsSelected));

    public IImage? Icon { get => GetValue(IconProperty); set => SetValue(IconProperty, value); }

    /// <summary>What the option is, and the name of the button for a screen reader</summary>
    public string? Title { get => GetValue(TitleProperty); set => SetValue(TitleProperty, value); }

    public string? Description { get => GetValue(DescriptionProperty); set => SetValue(DescriptionProperty, value); }

    /// <summary>The option is the picked one: the card has an accent frame. A click does not change it by itself</summary>
    public bool IsSelected { get => GetValue(IsSelectedProperty); set => SetValue(IsSelectedProperty, value); }
}
