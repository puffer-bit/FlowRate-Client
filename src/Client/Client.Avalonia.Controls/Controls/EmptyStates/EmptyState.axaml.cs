using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Controls.Metadata;
using Avalonia.Controls.Primitives;
using Avalonia.Media;

namespace Client.Avalonia.Controls.EmptyStates;

/// <summary>
/// What a place shows while it has no content of its own: a large icon, or a ring while it is on its way
/// (<see cref="IsBusy"/>), a title and a line of text under it, centered in the room it is given. The content
/// is what can be done about it, a button under the text. The first "+" of the text is drawn as <see cref="TextIcon"/>
/// when one is given: the button that fills the place is shown where the sentence names it, in any language.
/// </summary>
[TemplatePart("PART_Text", typeof(TextBlock))]
public sealed class EmptyState : ContentControl
{
    private const char IconPlace = '+';
    private const double TextIconSize = 18;

    private TextBlock? _text;

    public static readonly StyledProperty<IImage?> IconProperty =
        AvaloniaProperty.Register<EmptyState, IImage?>(nameof(Icon));

    public static readonly StyledProperty<string?> TitleProperty =
        AvaloniaProperty.Register<EmptyState, string?>(nameof(Title));

    public static readonly StyledProperty<string?> TextProperty =
        AvaloniaProperty.Register<EmptyState, string?>(nameof(Text));

    public static readonly StyledProperty<IImage?> TextIconProperty =
        AvaloniaProperty.Register<EmptyState, IImage?>(nameof(TextIcon));

    public static readonly StyledProperty<bool> IsBusyProperty =
        AvaloniaProperty.Register<EmptyState, bool>(nameof(IsBusy));

    public IImage? Icon
    {
        get => GetValue(IconProperty);
        set => SetValue(IconProperty, value);
    }

    public string? Title
    {
        get => GetValue(TitleProperty);
        set => SetValue(TitleProperty, value);
    }

    public string? Text
    {
        get => GetValue(TextProperty);
        set => SetValue(TextProperty, value);
    }

    /// <summary>Shows a ring: the content is being loaded or the connection restored.</summary>
    public bool IsBusy
    {
        get => GetValue(IsBusyProperty);
        set => SetValue(IsBusyProperty, value);
    }

    /// <summary>Takes the place of the first "+" of <see cref="Text"/>.</summary>
    public IImage? TextIcon
    {
        get => GetValue(TextIconProperty);
        set => SetValue(TextIconProperty, value);
    }

    protected override void OnApplyTemplate(TemplateAppliedEventArgs e)
    {
        base.OnApplyTemplate(e);
        _text = e.NameScope.Find<TextBlock>("PART_Text");
        UpdateText();
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == TextProperty || change.Property == TextIconProperty)
            UpdateText();
    }

    private void UpdateText()
    {
        if (_text == null)
            return;

        var text = Text ?? string.Empty;
        _text.IsVisible = text.Length != 0;
        var place = TextIcon == null ? -1 : text.IndexOf(IconPlace);
        if (place < 0)
        {
            _text.Inlines = null;
            _text.Text = text;
            return;
        }

        var inlines = new InlineCollection();
        if (place > 0)
            inlines.Add(new Run(text[..place]));
        inlines.Add(new InlineUIContainer(new Image
        {
            Source = TextIcon,
            Width = TextIconSize,
            Height = TextIconSize,
            Margin = new Thickness(1, 0),
            // On the line of the text, not above it
            RenderTransform = new TranslateTransform(0, 4)
        }));
        if (place + 1 < text.Length)
            inlines.Add(new Run(text[(place + 1)..]));
        _text.Text = null;
        _text.Inlines = inlines;
    }
}
