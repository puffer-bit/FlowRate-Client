using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;

namespace Client.Avalonia.Controls.Menus;

/// <summary>
/// The content of a flyout built from a template when the flyout first opens. The content written inside a
/// Flyout is built with the control that owns it, so every row of a list carried its whole menu, built and
/// bound, although only one menu is ever open. The content takes the data context of the control the flyout
/// opens at, set again on every opening.
/// The rule: a menu inside the template of a list's row is lazy; a menu there is one of on a screen is a plain Flyout.
/// </summary>
public static class LazyFlyout
{
    public static readonly AttachedProperty<IDataTemplate?> ContentTemplateProperty =
        AvaloniaProperty.RegisterAttached<Flyout, IDataTemplate?>("ContentTemplate", typeof(LazyFlyout));

    static LazyFlyout()
    {
        ContentTemplateProperty.Changed.AddClassHandler<Flyout>((flyout, e) =>
        {
            flyout.Opening -= OnOpening;
            if (e.NewValue != null)
                flyout.Opening += OnOpening;
        });
    }

    public static IDataTemplate? GetContentTemplate(Flyout flyout) => flyout.GetValue(ContentTemplateProperty);
    public static void SetContentTemplate(Flyout flyout, IDataTemplate? value) => flyout.SetValue(ContentTemplateProperty, value);

    private static void OnOpening(object? sender, EventArgs e)
    {
        if (sender is not Flyout flyout || GetContentTemplate(flyout) is not { } template)
            return;

        var data = flyout.Target?.DataContext;
        if (flyout.Content is Control built)
        {
            built.DataContext = data;
            return;
        }

        var content = template.Build(data);
        if (content == null)
            return;
        content.DataContext = data;
        flyout.Content = content;
    }
}
