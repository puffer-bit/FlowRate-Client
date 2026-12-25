using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;

namespace Client.Avalonia.Controls.Chat;

/// <summary>
/// A part of a message row that is built from its template only while <see cref="Content"/> has a value.
/// Unlike a content presenter, it never takes its content as its own data context: the bindings put on it
/// keep reading the message of the row, which changes whenever the list reuses the row for another message.
/// The view is built at the first measure, so a hidden part (by a binding or by the styles of the row) builds
/// nothing; a view built once stays and follows the content while hidden, so a recycled row does not build it again.
/// </summary>
public sealed class MessagePart : Decorator
{
    public static readonly StyledProperty<object?> ContentProperty =
        AvaloniaProperty.Register<MessagePart, object?>(nameof(Content));

    public static readonly StyledProperty<IDataTemplate?> ContentTemplateProperty =
        AvaloniaProperty.Register<MessagePart, IDataTemplate?>(nameof(ContentTemplate));

    public object? Content
    {
        get => GetValue(ContentProperty);
        set => SetValue(ContentProperty, value);
    }

    public IDataTemplate? ContentTemplate
    {
        get => GetValue(ContentTemplateProperty);
        set => SetValue(ContentTemplateProperty, value);
    }

    // The template the current child was built from; the child is kept while the template stays
    private IDataTemplate? _builtWith;

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);

        if (change.Property == ContentProperty || change.Property == ContentTemplateProperty)
            UpdateChild();
    }

    private void UpdateChild()
    {
        var content = Content;
        var template = ContentTemplate;

        if (content == null || template == null || (Child != null && _builtWith != template))
        {
            Child = null;
            _builtWith = null;
        }

        // The view built for another message of the same kind shows this one
        if (Child != null)
            Child.DataContext = content;
        else if (content != null && template != null)
            InvalidateMeasure();
    }

    // Only a shown part is measured: a hidden one, whether by a binding or by the styles of the row, builds nothing
    protected override Size MeasureOverride(Size availableSize)
    {
        if (Child == null && Content is { } content && ContentTemplate is { } template)
        {
            // The data context goes on before the view joins the row: otherwise it would inherit the message
            // of the row for a moment, and the bindings of a part made for another type would fail on it
            var child = template.Build(content);
            if (child != null)
                child.DataContext = content;
            Child = child;
            _builtWith = template;
        }

        return base.MeasureOverride(availableSize);
    }
}
