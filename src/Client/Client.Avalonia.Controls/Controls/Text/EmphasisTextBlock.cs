using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Media;

namespace Client.Avalonia.Controls.Text;

/// <summary>
/// A text with one part of it in bold, as a name inside a translated sentence: <see cref="Source"/> is the
/// whole text and <see cref="Emphasis"/> the part. A text without the part is shown as it is.
/// </summary>
public sealed class EmphasisTextBlock : TextBlock
{
    public static readonly StyledProperty<string?> SourceProperty =
        AvaloniaProperty.Register<EmphasisTextBlock, string?>(nameof(Source));

    public static readonly StyledProperty<string?> EmphasisProperty =
        AvaloniaProperty.Register<EmphasisTextBlock, string?>(nameof(Emphasis));

    public string? Source
    {
        get => GetValue(SourceProperty);
        set => SetValue(SourceProperty, value);
    }

    public string? Emphasis
    {
        get => GetValue(EmphasisProperty);
        set => SetValue(EmphasisProperty, value);
    }

    protected override Type StyleKeyOverride => typeof(TextBlock);

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property != SourceProperty && change.Property != EmphasisProperty)
            return;

        Inlines ??= new InlineCollection();
        Inlines.Clear();
        var text = Source ?? "";
        var at = Emphasis is { Length: > 0 } part ? text.IndexOf(part, StringComparison.Ordinal) : -1;
        if (at < 0)
        {
            Inlines.Add(new Run(text));
            return;
        }

        var end = at + Emphasis!.Length;
        Inlines.Add(new Run(text[..at]));
        Inlines.Add(new Run(text[at..end]) { FontWeight = FontWeight.Bold });
        Inlines.Add(new Run(text[end..]));
    }
}
