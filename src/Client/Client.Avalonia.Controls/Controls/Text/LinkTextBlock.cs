using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Media;
using Avalonia.Styling;

namespace Client.Avalonia.Controls.Text;

/// <summary>
/// A translated sentence with links inside it, written as "[the words](name)". The name is not an address: the view
/// knows where it leads, so a translation cannot change that.
/// </summary>
public sealed partial class LinkTextBlock : TextBlock
{
    public static readonly StyledProperty<string?> SourceProperty =
        AvaloniaProperty.Register<LinkTextBlock, string?>(nameof(Source));

    public static readonly StyledProperty<ControlTheme?> LinkThemeProperty =
        AvaloniaProperty.Register<LinkTextBlock, ControlTheme?>(nameof(LinkTheme));

    public string? Source
    {
        get => GetValue(SourceProperty);
        set => SetValue(SourceProperty, value);
    }

    /// <summary>The theme of the buttons the links are.</summary>
    public ControlTheme? LinkTheme
    {
        get => GetValue(LinkThemeProperty);
        set => SetValue(LinkThemeProperty, value);
    }

    /// <summary>A link was pressed; the argument is its name.</summary>
    public event Action<string>? LinkClicked;

    protected override Type StyleKeyOverride => typeof(TextBlock);

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == SourceProperty || change.Property == LinkThemeProperty)
            Render();
    }

    private void Render()
    {
        Inlines ??= new InlineCollection();
        Inlines.Clear();
        var text = Source ?? "";
        var position = 0;
        foreach (Match match in LinkPattern().Matches(text))
        {
            if (match.Index > position)
                Inlines.Add(new Run(text[position..match.Index]));
            Inlines.Add(CreateLink(match.Groups[1].Value, match.Groups[2].Value));
            position = match.Index + match.Length;
        }

        if (position < text.Length)
            Inlines.Add(new Run(text[position..]));
    }

    private InlineUIContainer CreateLink(string label, string name)
    {
        var button = new Button { Content = label };
        if (LinkTheme is { } theme)
            button.Theme = theme;
        button.Click += (_, _) => LinkClicked?.Invoke(name);
        return new InlineUIContainer(button) { BaselineAlignment = BaselineAlignment.Baseline };
    }

    [GeneratedRegex(@"\[([^\]]+)\]\(([^)]+)\)")]
    private static partial Regex LinkPattern();
}
