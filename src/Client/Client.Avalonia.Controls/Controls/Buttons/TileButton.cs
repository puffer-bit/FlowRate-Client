using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace Client.Avalonia.Controls.Buttons;

/// <summary>A button with an icon over a word, one of a few in a row that share its width.</summary>
public sealed class TileButton : Button
{
    public static readonly StyledProperty<IImage?> IconProperty =
        AvaloniaProperty.Register<TileButton, IImage?>(nameof(Icon));

    public static readonly StyledProperty<string?> TextProperty =
        AvaloniaProperty.Register<TileButton, string?>(nameof(Text));

    public IImage? Icon { get => GetValue(IconProperty); set => SetValue(IconProperty, value); }

    /// <summary>The word under the icon, and the name of the button for a screen reader</summary>
    public string? Text { get => GetValue(TextProperty); set => SetValue(TextProperty, value); }
}
